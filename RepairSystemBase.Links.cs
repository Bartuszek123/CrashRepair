using System.Collections.Generic;
using Colossal.Entities;
using Game.Buildings;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;

namespace CrashRepair
{
    public abstract partial class RepairSystemBase
    {
        private EntityQuery m_EdgeQuery;
        private EntityQuery m_LayoutQuery;
        private EntityQuery m_ZonedBuildingQuery;

        private void CreateLinkQueries()
        {
            m_EdgeQuery = GetEntityQuery(
                ComponentType.ReadOnly<Edge>(),
                ComponentType.Exclude<Temp>(),
                ComponentType.Exclude<Game.Common.Deleted>());
            m_LayoutQuery = GetEntityQuery(
                ComponentType.ReadOnly<LayoutElement>(),
                ComponentType.Exclude<Temp>(),
                ComponentType.Exclude<Game.Common.Deleted>());
            m_ZonedBuildingQuery = GetEntityQuery(
                ComponentType.ReadOnly<BuildingCondition>(),
                ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Abandoned>(),
                ComponentType.Exclude<Game.Common.Destroyed>(),
                ComponentType.Exclude<Temp>(),
                ComponentType.Exclude<Game.Common.Deleted>());
        }

        /// <summary>
        /// Damage that is not about a missing asset, reported only. A save keeps a
        /// reference to an entity that was not saved as Entity.Null, the load accepts it
        /// silently, and the simulation then reads it unchecked:
        /// <list type="bullet">
        /// <item>a road or line without one of its end nodes (Net.ReferencesSystem, GeometrySystem);</item>
        /// <item>a train or truck with a lost member in its layout (TrainMoveSystem.cs:156, :232);</item>
        /// <item>a building that takes part in zone upkeep although its asset is no longer a zoned
        /// building (BuildingUpkeepSystem.cs:184), as when a pack's author changed the asset.</item>
        /// </list>
        /// The road case is known from one report (the game logged "Start node has no
        /// ConnectedEdge" for it, then crashed); the other two were never seen in a save.
        /// Roads are given a new junction while loading (<see cref="LostJunctionSystem"/>),
        /// so one shows up here only when that was impossible or is switched off. The other
        /// two have no repair yet: the line asks the player for the log.
        /// </summary>
        private IEnumerable<string> ReportBrokenLinks(RunState run)
        {
            int roads = 0, vehicles = 0, buildings = 0;
            using (var edges = m_EdgeQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity edge in edges)
                {
                    if (run.m_DeleteSet.Contains(edge) || !HasLostNode(edge))
                        continue;
                    roads++;
                    Edge ends = EntityManager.GetComponentData<Edge>(edge);
                    Detail($"Broken link: segment {edge.Index} ({PrefabOf(edge)}) has a lost junction (ends {EntityLabel(ends.m_Start)} and {EntityLabel(ends.m_End)})");
                }
            }
            using (var holders = m_LayoutQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity holder in holders)
                {
                    if (run.m_DeleteSet.Contains(holder) || !HasLostMember(holder))
                        continue;
                    vehicles++;
                    Detail($"Broken link: vehicle {holder.Index} ({PrefabOf(holder)}) has a lost member in its layout");
                }
            }
            using (var zoned = m_ZonedBuildingQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity building in zoned)
                {
                    Entity prefab = EntityManager.GetComponentData<PrefabRef>(building).m_Prefab;
                    // A broken building is already reported with the broken objects.
                    if (prefab == Entity.Null || EntityManager.HasComponent<SpawnableBuildingData>(prefab)
                        || run.m_DeleteSet.Contains(building) || m_Verdicts.IsBroken(building))
                        continue;
                    buildings++;
                    Detail($"Broken link: building {building.Index} ({PrefabOf(building)}) is simulated as a zoned building, but its asset is not one");
                }
            }

            Mod.log.Info($"Broken links: {roads} roads or lines without a junction, {vehicles} vehicles with a lost member, {buildings} buildings whose asset is not a zoned building anymore");
            var parts = new List<string>();
            if (roads > 0)
                parts.Add($"{roads} roads or lines with a lost junction");
            if (vehicles > 0)
                parts.Add($"{vehicles} trains or trucks with a lost part");
            if (buildings > 0)
                parts.Add($"{buildings} buildings whose asset changed its type");
            if (parts.Count > 0)
                yield return StatusLabel.Unrepairable($"{string.Join(", ", parts)}. Please send Logs/CrashRepair.log to the mod's author.");
        }

        /// <summary>
        /// Whether a node the segment refers to is gone. Net.ReferencesSystem reads the
        /// ConnectedEdge buffer of both ends and of every attached node unchecked when the
        /// segment is updated or deleted, so such a segment must not be touched.
        /// </summary>
        private bool HasLostNode(Entity edge)
        {
            Edge ends = EntityManager.GetComponentData<Edge>(edge);
            if (EntityManager.IsLostNode(ends.m_Start) || EntityManager.IsLostNode(ends.m_End))
                return true;
            if (!EntityManager.TryGetBuffer(edge, true, out DynamicBuffer<ConnectedNode> attached))
                return false;
            foreach (ConnectedNode node in attached)
            {
                if (EntityManager.IsLostNode(node.m_Node))
                    return true;
            }
            return false;
        }

        private bool HasLostMember(Entity holder)
        {
            foreach (LayoutElement element in EntityManager.GetBuffer<LayoutElement>(holder, true))
            {
                if (!EntityManager.Exists(element.m_Vehicle) || !EntityManager.HasComponent<Vehicle>(element.m_Vehicle))
                    return true;
            }
            return false;
        }
    }
}
