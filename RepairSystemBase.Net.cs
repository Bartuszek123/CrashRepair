using System.Collections.Generic;
using System.Linq;
using Colossal.Entities;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;
using Kind = CrashRepair.PrefabVerdicts.Kind;

namespace CrashRepair
{
    public abstract partial class RepairSystemBase
    {
        // Node archetype tags ApplyNetSystem syncs when a node changes prefab
        // (ApplyNetSystem.cs:394-414 in the 1.7 decompile). LocalConnect is not in the archetype
        // and has its own rule (EntityChecks.SyncLocalConnect).
        private static readonly ComponentType[] kNodeTags =
        {
            ComponentType.ReadWrite<Road>(),
            ComponentType.ReadWrite<TramTrack>(),
            ComponentType.ReadWrite<TrainTrack>(),
            ComponentType.ReadWrite<Waterway>(),
            ComponentType.ReadWrite<LandValue>(),
            ComponentType.ReadWrite<Game.Net.Pollution>(),
            ComponentType.ReadWrite<Marker>(),
            ComponentType.ReadWrite<TrafficLights>(),
            ComponentType.ReadWrite<Orphan>(),
            ComponentType.ReadWrite<Native>(),
            ComponentType.ReadWrite<Standalone>(),
            ComponentType.ReadWrite<Game.Tools.EditorContainer>(),
        };

        /// <summary>
        /// What the power pass must skip: everything this run deletes, and the broken
        /// net it leaves in place. The junctions a road repair switched to a live road
        /// type are no longer broken and get their links restored.
        /// </summary>
        private HashSet<Entity> NetGone(RunState run)
        {
            var gone = new HashSet<Entity>(run.m_DeleteSet);
            gone.UnionWith(run.m_BrokenNet.Where(m_Verdicts.IsBroken));
            return gone;
        }

        /// <summary>The broken net of a scan, or of a repair with the option off: logged and left alone. Returns the status line, or empty.</summary>
        private string ReportNet(RunState run)
        {
            int count = run.netCount;
            if (count == 0)
                return string.Empty;
            // The road types of the broken segments and junctions. Containers are left
            // out: their prefab is the container type, and their decal is reported with
            // the broken objects.
            List<Entity> roadTypes = run.m_BrokenNet
                .Where(e => !EntityManager.HasComponent<Game.Tools.EditorContainer>(e))
                .Select(e => EntityManager.GetComponentData<PrefabRef>(e).m_Prefab)
                .Distinct().ToList();
            Mod.log.Warn(roadTypes.Count == 0
                ? $"Road network: {count} decal containers or their junctions with a broken decal, left alone (a repair with Remove broken objects and roads on handles them)"
                : $"Road network: {count} segments or junctions of {roadTypes.Count} missing or wrong road types, left alone (a repair with Remove broken objects and roads on handles them): {string.Join(" | ", roadTypes.Select(DescribePrefab))}");
            return StatusLabel.Severe(roadTypes.Count == 0
                ? $"{count} of them are fence or marking lines (or their end points) whose fence or marking is missing or mixed up."
                : $"{count} of them are road segments or junctions of {roadTypes.Count} missing or mixed-up road types.");
        }

        /// <summary>
        /// Road network the way the bulldozer does it (ApplyNetSystem): a broken
        /// edge is deleted and its end nodes plus their remaining edges are updated;
        /// a node is deleted only once no live edge connects to it, and not when it is part
        /// of a building that stays (<see cref="IsKeptForOwner"/>). Net.ReferencesSystem
        /// cleans a deleted edge out of its nodes, but nothing cleans a deleted node
        /// out of its edges, so destroying a junction that healthy roads still use
        /// leaves dangling Edge.m_Start/m_End and crashes the game. A broken node
        /// that keeps live edges therefore takes the prefab of the connected edge
        /// with the highest node priority (the edge that would define the junction
        /// in vanilla) and is updated instead of deleted; a touched healthy node left
        /// without edges is deleted as an orphan. A broken node whose remaining edges
        /// offer no prefab with the data it needs (<see cref="BestLiveEdge"/>) can be
        /// neither deleted nor switched: it stays broken and is reported. Returns the
        /// status line, or empty.
        /// </summary>
        private string DeleteNet(RunState run)
        {
            List<Entity> brokenEdges = run.m_BrokenEdges;
            HashSet<Entity> brokenNodes = run.m_BrokenNodes;
            HashSet<Entity> deleteSet = run.m_DeleteSet;
            if (run.netCount == 0)
                return string.Empty;

            var touchedNodes = new HashSet<Entity>(brokenNodes);
            int containers = 0;
            int lost = 0;
            foreach (Entity edge in brokenEdges)
            {
                // Deleting it would crash the game (Net.ReferencesSystem); it stays broken.
                if (HasLostNode(edge) || !EntityManager.HasBuffer<ConnectedNode>(edge))
                {
                    lost++;
                    Mod.log.Error($"Broken segment {edge.Index} ({PrefabOf(edge)}) has lost a junction and cannot be deleted safely, kept");
                    continue;
                }
                QueueDelete(edge, run);
                bool container = EntityManager.HasComponent<Game.Tools.EditorContainer>(edge);
                if (container)
                    containers++;
                Edge ends = EntityManager.GetComponentData<Edge>(edge);
                touchedNodes.Add(ends.m_Start);
                touchedNodes.Add(ends.m_End);
                // Paths and driveways that met this road between its ends now end in the open.
                foreach (ConnectedNode attached in EntityManager.GetBuffer<ConnectedNode>(edge, true))
                    AddAttached(attached.m_Node, run.m_Updated);
                Detail($"{(container ? "Container" : "Segment")} {edge.Index} ({PrefabOf(edge)}) deleted, nodes {ends.m_Start.Index} and {ends.m_End.Index}");
            }
            int reconnected = ReconnectBuildings(deleteSet);

            int reassigned = 0, orphans = 0, owned = 0;
            var stuck = new List<Entity>();
            foreach (Entity node in touchedNodes)
            {
                if (deleteSet.Contains(node) || !EntityManager.IsLive(node))
                    continue;
                Entity donor = BestLiveEdge(node, deleteSet, run.m_Updated, out bool fits);
                if (donor == Entity.Null)
                {
                    if (!brokenNodes.Contains(node) && IsKeptForOwner(node, deleteSet))
                    {
                        run.m_Orphaned.Add(node);
                        run.m_Updated.Add(node);
                        owned++;
                        Detail($"Junction {node.Index} has no remaining road but is part of a building, kept");
                        continue;
                    }
                    QueueDelete(node, run);
                    orphans++;
                    Detail($"Junction {node.Index} has no remaining road, deleted");
                    continue;
                }
                if (brokenNodes.Contains(node))
                {
                    if (!fits)
                    {
                        stuck.Add(node);
                        continue;
                    }
                    Entity donorPrefab = RetypeNode(node, donor);
                    // A container junction can still hold a broken decal after the switch.
                    if (m_Verdicts.IsBroken(node))
                    {
                        stuck.Add(node);
                        continue;
                    }
                    reassigned++;
                    Detail($"Junction {node.Index} switched to {DescribePrefab(donorPrefab)} (from remaining segment {donor.Index})");
                }
                else
                    Detail($"Junction {node.Index} kept, updated (remaining segment {donor.Index})");
                run.m_Updated.Add(node);
            }
            if (stuck.Count > 0)
                Mod.log.Error($"{stuck.Count} broken junctions are still used by live roads, none of a road type the junction can take; they stay broken, and nothing is rebuilt in this run: {string.Join(", ", stuck.Select(n => $"{n.Index} ({PrefabOf(n)})"))}");

            var parts = new List<string>();
            int segments = brokenEdges.Count - containers - lost;
            if (segments > 0)
                parts.Add($"{segments} road segments removed");
            if (containers > 0)
                parts.Add($"{containers} broken fence or marking lines removed");
            if (orphans > 0)
                parts.Add($"{orphans} leftover road ends removed");
            if (owned > 0)
                parts.Add($"{owned} connection points of buildings kept");
            if (reassigned > 0)
                parts.Add($"{reassigned} junctions kept for the other roads that use them");
            if (reconnected > 0)
                parts.Add($"{reconnected} buildings on those roads will look for a new road");
            string message = "Roads: " + (parts.Count > 0 ? string.Join(", ", parts) + "." : "nothing removed.");
            if (stuck.Count > 0)
                message += $" {stuck.Count} broken junctions are still used by other roads and could not be fixed, so they stay. The roads around the removed ones keep their old look for now (see log).";
            if (lost > 0)
                message += $" {lost} broken road segments have lost a junction and cannot be removed safely, so they stay.";
            Mod.log.Warn(message);
            return stuck.Count + lost > 0 ? StatusLabel.Severe(message) : StatusLabel.Fixed(message);
        }

        /// <summary>
        /// GenerateNodesSystem.CanDelete: a junction owned by a building or object that stays,
        /// such as the point where a power line meets a plant, outlives the last road there,
        /// unless that road belonged to the same owner.
        /// </summary>
        private bool IsKeptForOwner(Entity node, HashSet<Entity> deleteSet)
        {
            if (!EntityManager.TryGetComponent(node, out Owner owner) || deleteSet.Contains(owner.m_Owner) || !EntityManager.IsLive(owner.m_Owner))
                return false;
            if (EntityManager.TryGetBuffer(node, true, out DynamicBuffer<ConnectedEdge> edges))
            {
                foreach (ConnectedEdge connected in edges)
                {
                    Entity edge = connected.m_Edge;
                    if (deleteSet.Contains(edge) && EntityManager.TryGetComponent(edge, out Edge ends) && (ends.m_Start == node || ends.m_End == node)
                        && EntityManager.TryGetComponent(edge, out Owner edgeOwner) && edgeOwner.m_Owner == owner.m_Owner)
                        return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Gives the node the donor's prefab and syncs its archetype tags (<see cref="kNodeTags"/>)
        /// with the donor prefab's NetData.m_NodeArchetype, as ApplyNetSystem does when a
        /// node changes prefab; component data such as Road.m_Flags is not copied. The
        /// tags are serialized, so a stale set would survive every reload.
        /// A container node also takes the donor container's contained prefab. Returns the
        /// donor's prefab, now the node's.
        /// </summary>
        private Entity RetypeNode(Entity node, Entity donor)
        {
            Entity prefab = EntityManager.GetComponentData<PrefabRef>(donor).m_Prefab;
            EntityManager.SetComponentData(node, new PrefabRef(prefab));
            if (EntityManager.TryGetComponent(prefab, out NetData netData))
            {
                using var archetypeTypes = netData.m_NodeArchetype.GetComponentTypes(Allocator.Temp);
                foreach (ComponentType tag in kNodeTags)
                {
                    bool wanted = archetypeTypes.Contains(tag);
                    bool present = EntityManager.HasComponent(node, tag);
                    if (wanted && !present)
                        EntityManager.AddComponent(node, tag);
                    else if (!wanted && present)
                        EntityManager.RemoveComponent(node, tag);
                }
            }
            EntityManager.SyncLocalConnect(node, prefab);
            // After the tag sync, which may have just added the container component
            // (empty, so its contained prefab must come from the donor).
            if (EntityManager.HasComponent<Game.Tools.EditorContainer>(node)
                && EntityManager.TryGetComponent(donor, out Game.Tools.EditorContainer donorContainer))
                EntityManager.SetComponentData(node, donorContainer);
            return prefab;
        }

        /// <summary>
        /// RoadConnectionSystem finds a new road for the buildings of a deleted edge
        /// through the edge's ConnectedBuilding buffer only. A building that points at
        /// the edge (Building.m_RoadEdge) but is missing from that buffer would keep a
        /// dangling reference, so it is
        /// registered before the edge is tagged. Returns how many buildings depend on
        /// the deleted edges.
        /// </summary>
        private int ReconnectBuildings(HashSet<Entity> deleteSet)
        {
            int count = 0;
            using var buildings = m_BuildingQuery.ToEntityArray(Allocator.Temp);
            using var data = m_BuildingQuery.ToComponentDataArray<Building>(Allocator.Temp);
            for (int i = 0; i < buildings.Length; i++)
            {
                Entity edge = data[i].m_RoadEdge;
                if (edge == Entity.Null || !deleteSet.Contains(edge))
                    continue;
                count++;
                // RoadConnectionSystem's deleted-edge query requires the buffer itself.
                if (!EntityManager.TryGetBuffer(edge, false, out DynamicBuffer<ConnectedBuilding> connected))
                    connected = EntityManager.AddBuffer<ConnectedBuilding>(edge);
                bool listed = false;
                foreach (ConnectedBuilding entry in connected)
                    listed |= entry.m_Building == buildings[i];
                if (!listed)
                    connected.Add(new ConnectedBuilding(buildings[i]));
                Detail($"Building {buildings[i].Index} ({PrefabOf(buildings[i])}) fronts deleted segment {edge.Index}{(listed ? string.Empty : ", registered with it")}; the game will look for a new road");
            }
            return count;
        }

        /// <summary>
        /// The live edge ending at <paramref name="node"/> whose prefab has the highest
        /// NetData.m_NodePriority (GenerateNodesSystem.FindNodePrefab: edges that merely
        /// pass through the node as a middle connection do not count), or Entity.Null
        /// when none remains. An edge whose prefab carries every kind of data the node
        /// needs (NetGeometryData for a node with geometry) wins over one that does not;
        /// <paramref name="fits"/> tells whether the winner does, so a node is never
        /// retyped to the wrong kind of prefab. Every live edge at the node is added to
        /// <paramref name="updated"/>, also one that passes through: it owns the lanes that
        /// lead from it to the roads ending here.
        /// </summary>
        private Entity BestLiveEdge(Entity node, HashSet<Entity> deleteSet, HashSet<Entity> updated, out bool fits)
        {
            Entity best = Entity.Null;
            bool bestFits = false;
            fits = false;
            float bestPriority = float.NegativeInfinity;
            if (!EntityManager.TryGetBuffer(node, true, out DynamicBuffer<ConnectedEdge> edges))
                return best;
            Kind needs = m_Verdicts.InstanceKind(node) & ~Kind.Container;
            foreach (ConnectedEdge connected in edges)
            {
                Entity edge = connected.m_Edge;
                if (deleteSet.Contains(edge) || !EntityManager.IsLive(edge)
                    || !EntityManager.TryGetComponent(edge, out Edge ends))
                    continue;
                updated.Add(edge);
                if (ends.m_Start != node && ends.m_End != node)
                    continue;
                float priority = float.NegativeInfinity;
                bool edgeFits = false;
                if (EntityManager.TryGetComponent(edge, out PrefabRef prefabRef))
                {
                    if (EntityManager.TryGetComponent(prefabRef.m_Prefab, out NetData netData))
                        priority = netData.m_NodePriority;
                    edgeFits = !m_Verdicts.IsMissing(prefabRef.m_Prefab) && (m_Verdicts.KindsOf(prefabRef.m_Prefab) & needs) == needs;
                }
                if (best == Entity.Null || (edgeFits && !bestFits) || (edgeFits == bestFits && priority > bestPriority))
                {
                    best = edge;
                    bestFits = edgeFits;
                    bestPriority = priority;
                }
            }
            fits = bestFits;
            return best;
        }
    }
}
