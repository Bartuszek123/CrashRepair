using System.Collections.Generic;
using System.Linq;
using Colossal.Entities;
using Game.Buildings;
using Game.Net;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;
using Kind = CrashRepair.PrefabVerdicts.Kind;

namespace CrashRepair
{
    public abstract partial class RepairSystemBase
    {
        /// <summary>Sorts every prefab-referencing instance into the run's groups; nothing is queued yet.</summary>
        private void CollectBroken(RunState run)
        {
            EntityTypeHandle entityType = GetEntityTypeHandle();
            ComponentTypeHandle<PrefabRef> prefabRefType = GetComponentTypeHandle<PrefabRef>(true);
            using var chunks = m_PrefabRefQuery.ToArchetypeChunkArray(Allocator.Temp);
            foreach (ArchetypeChunk chunk in chunks)
            {
                if (chunk.Count == 0)
                    continue;
                NativeArray<Entity> entities = chunk.GetNativeArray(entityType);
                NativeArray<PrefabRef> prefabRefs = chunk.GetNativeArray(ref prefabRefType);
                run.m_Scanned += entities.Length;
                // One archetype per chunk: what its instances are is asked once.
                Kind kind = m_Verdicts.InstanceKind(entities[0]);
                // Outside containers the verdict depends only on the prefab, and a chunk
                // holds long runs of one prefab: the last healthy one skips the lookups.
                bool container = (kind & Kind.Container) != 0;
                Entity lastHealthy = Entity.Null;
                for (int i = 0; i < entities.Length; i++)
                {
                    Entity entity = entities[i];
                    Entity prefab = prefabRefs[i].m_Prefab;
                    // A null PrefabRef is legitimate (RequiredComponentSystem gives old
                    // citizens one) and vanilla FixPrefabRefJob skips it too; a container
                    // is still checked, its contained prefab is read regardless.
                    if (prefab == Entity.Null ? !container : prefab == lastHealthy)
                        continue;
                    if (prefab != Entity.Null && m_Verdicts.Get(prefab) == PrefabVerdicts.Verdict.Zoneless && EntityManager.HasComponent<Building>(entity))
                        NoteZoneless(entity, prefab, run);
                    else if (m_Verdicts.IsBroken(entity, prefab, kind, out Entity cause))
                        NoteBroken(entity, cause, kind, run);
                    else if (!container)
                        lastHealthy = prefab;
                }
            }
        }

        /// <summary>
        /// The road pass, then the objects: with Remove broken objects and roads on,
        /// everything broken is queued for deletion (<see cref="DeleteNet"/> for the
        /// roads); with it off nothing broken is. Zoneless buildings follow their own
        /// option. Occupied buildings are counted among the ones deleted, or among all
        /// of them when nothing is deleted. Returns the road status line.
        /// </summary>
        private string RepairBroken(RunState run)
        {
            bool remove = run.m_Options.Has(RepairOption.BrokenObjects);
            // Roads first: a junction that finds no usable road type stays broken, and
            // that decides what may still be deleted and rebuilt.
            string netLine = remove ? DeleteNet(run) : ReportNet(run);
            run.m_RebuildsBlocked = remove ? run.m_BrokenNet.Any(e => IsStaying(e, run)) : run.m_Broken.Count > 0;
            // Roads whose junction was restored while loading still need their lanes built.
            if (!run.m_Options.isScan && !run.m_RebuildsBlocked)
                run.m_Updated.UnionWith(m_LostJunctions.TakeRebuild());
            foreach (Entity entity in run.m_BrokenObjects)
            {
                if (remove && WouldWakeNet(entity, run))
                {
                    run.m_KeptObjects++;
                    Detail($"Broken object {entity.Index} ({PrefabOf(entity)}) has sub-nets, kept");
                    continue;
                }
                if (EntityManager.TryGetBuffer(entity, true, out DynamicBuffer<Renter> renters) && renters.Length > 0)
                    run.m_Occupied++;
                if (remove)
                    QueueDelete(entity, run);
            }
            foreach (Entity building in run.m_ZonelessToDelete)
            {
                if (WouldWakeNet(building, run))
                {
                    run.m_ZonelessKept++;
                    Detail($"Building without a zone {building.Index} ({PrefabOf(building)}) has sub-nets, kept");
                    continue;
                }
                QueueDelete(building, run);
            }
            if (run.m_KeptObjects + run.m_ZonelessKept > 0)
                Mod.log.Warn($"{run.m_KeptObjects} broken objects and {run.m_ZonelessKept} buildings without a zone have their own roads or paths and were kept: deleting them would rebuild roads next to something broken that stays");
            AddSurroundings(run.m_Updated);
            return netLine;
        }

        /// <summary>
        /// While something broken stays, an object with sub-nets is not deleted:
        /// SubElementDeleteSystem marks the edges at its sub-net nodes, and their end
        /// nodes, Updated without looking at their prefab (SubElementDeleteSystem.cs
        /// 92-135, 169-191), and that rebuild could read what stays.
        /// </summary>
        private bool WouldWakeNet(Entity entity, RunState run) =>
            run.m_RebuildsBlocked
            && EntityManager.TryGetBuffer(entity, true, out DynamicBuffer<Game.Net.SubNet> subNets) && subNets.Length > 0;

        /// <summary>Broken, and neither queued for deletion nor already deleted: it stays in the save.</summary>
        private bool IsStaying(Entity entity, RunState run) =>
            !run.m_DeleteSet.Contains(entity) && EntityManager.IsLive(entity) && m_Verdicts.IsBroken(entity);

        /// <summary>How many broken objects and road pieces this run leaves in the save; final once every step has queued its deletions.</summary>
        private int StayingBroken(RunState run) =>
            run.m_BrokenNet.Concat(run.m_BrokenObjects).Count(e => IsStaying(e, run));

        /// <summary>Groups a building without a zone and notes the ones the options allow to delete.</summary>
        private void NoteZoneless(Entity building, Entity prefab, RunState run)
        {
            AddToGroup(run.m_Zoneless, prefab, building);
            // Signature buildings are unique landmarks: reported, never
            // bulldozed automatically; the player decides.
            if (EntityManager.HasComponent<SignatureBuildingData>(prefab))
                run.m_ZonelessSignatures++;
            else if (run.m_Options.Has(RepairOption.ZonelessBuildings))
                run.m_ZonelessToDelete.Add(building);
        }

        /// <summary>Groups a broken instance by its cause and files it as an object or a piece of road.</summary>
        private void NoteBroken(Entity entity, Entity cause, Kind kind, RunState run)
        {
            AddToGroup(run.m_Broken, cause, entity);
            if ((kind & Kind.Net) == 0)
            {
                run.m_BrokenObjects.Add(entity);
                return;
            }
            run.m_BrokenNet.Add(entity);
            if (EntityManager.HasComponent<Edge>(entity))
                run.m_BrokenEdges.Add(entity);
            else
                run.m_BrokenNodes.Add(entity);
        }

        private static void AddToGroup(Dictionary<Entity, PrefabGroup> groups, Entity prefab, Entity instance)
        {
            groups.TryGetValue(prefab, out PrefabGroup group);
            if (group.m_Count == 0)
                group.m_Sample = instance;
            group.m_Count++;
            groups[prefab] = group;
        }
    }
}
