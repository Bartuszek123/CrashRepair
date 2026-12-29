using System.Collections.Generic;
using System.IO;
using System.Linq;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Routes;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;

namespace CrashRepair
{
    public abstract partial class RepairSystemBase
    {
        /// <summary>
        /// Tags the run: Updated on what must be rebuilt, then Deleted on the queue.
        /// While something broken stays in the save (<see cref="RunState.m_RebuildsBlocked"/>)
        /// nothing is marked Updated: the systems reacting to it (CompositionSelectSystem,
        /// GeometrySystem, LaneSystem, SecondaryObjectSystem, ...) read the prefab data of
        /// the rebuilt piece, of its neighbours and of their lanes and objects unchecked,
        /// and how far that reaches is not worth guessing. The pieces next to a deletion
        /// then keep their old geometry and lanes until the player edits them.
        /// </summary>
        private void ApplyTags(RunState run)
        {
            HashSet<Entity> updated = run.m_Updated;
            updated.RemoveWhere(e => run.m_DeleteSet.Contains(e) || EntityManager.HasComponent<Updated>(e));
            // SubElementDeleteSystem decides about the junctions of a deleted building: one that a
            // public road still uses loses its owner, but only when it is not Updated yet.
            updated.RemoveWhere(e => EntityManager.HasComponent<Node>(e)
                && EntityManager.TryGetComponent(e, out Owner owner) && run.m_DeleteSet.Contains(owner.m_Owner));
            if (run.m_RebuildsBlocked && updated.Count > 0)
            {
                Mod.log.Warn($"{updated.Count} roads, lane owners and other entities were not marked for rebuilding because something broken stays in the save; they keep their current state until edited");
                updated.Clear();
            }
            if (!run.m_Options.isScan)
                Mod.log.Info($"Cascade: {run.m_RouteChildren} route waypoints/segments, {run.m_LayoutMembers} vehicle layout members deleted with their owner; {run.m_LaneOwners} owners of deleted lanes queued for an update. Tagging {run.m_ToDelete.Length} entities Deleted and {updated.Count} Updated.");
            if (updated.Count > 0)
            {
                using var array = new NativeArray<Entity>(updated.ToArray(), Allocator.Temp);
                EntityManager.AddComponent<Updated>(array);
            }
            // As GenerateNodesSystem.cs:1433. Never without Updated: only the rebuild fills in
            // Orphan.m_Composition, which HumanMoveSystem.cs:78 reads unchecked.
            foreach (Entity node in run.m_Orphaned)
            {
                if (updated.Contains(node) && EntityManager.HasComponent<NetGeometryData>(EntityManager.GetComponentData<PrefabRef>(node).m_Prefab))
                    EntityManager.AddComponent<Orphan>(node);
            }
            if (!run.m_RebuildsBlocked)
            {
                // A lane that is rebuilt or deleted is read again anyway.
                using var lanes = new NativeArray<Entity>(m_Secondary.toRefresh.Where(l => EntityManager.IsLive(l)
                    && !run.m_DeleteSet.Contains(l) && !EntityManager.HasComponent<Updated>(l)).ToArray(), Allocator.Temp);
                EntityManager.AddComponent<PathfindUpdated>(lanes);
            }
            if (run.m_ToDelete.Length > 0)
            {
                // An Updated left from earlier in the frame would still pull a deleted node
                // into GeometrySystem (NodeGeometry + Updated, Deleted not excluded), which
                // reads NetGeometryData from its prefab unchecked.
                EntityManager.RemoveComponent<Updated>(run.m_ToDelete.AsArray());
                EntityManager.AddComponent<Deleted>(run.m_ToDelete.AsArray());
            }
        }

        /// <summary>
        /// Adds what has to be rebuilt along with the roads in <paramref name="updated"/>: both
        /// their junctions, and the roads and paths attached along them (<see cref="AddAttached"/>),
        /// the reach of a road edit in GenerateNodesSystem.AddConnectedNodes. A rebuilt road gets
        /// new lane ends, and LaneReferencesSystem ties them to the next road only at an Updated
        /// junction; without it the lanes stop there, a "dead end" that no vehicle can pass.
        /// Call it once per set: every call reaches one road further.
        /// </summary>
        protected void AddSurroundings(HashSet<Entity> updated)
        {
            foreach (Entity road in updated.ToArray())
            {
                AddJunctions(road, updated);
                if (!EntityManager.TryGetBuffer(road, true, out DynamicBuffer<ConnectedNode> attached))
                    continue;
                foreach (ConnectedNode node in attached)
                    AddAttached(node.m_Node, updated);
            }
        }

        private void AddJunctions(Entity road, HashSet<Entity> updated)
        {
            if (!EntityManager.TryGetComponent(road, out Edge ends))
                return;
            if (EntityManager.IsLive(ends.m_Start))
                updated.Add(ends.m_Start);
            if (EntityManager.IsLive(ends.m_End))
                updated.Add(ends.m_End);
        }

        /// <summary>
        /// Adds a junction attached along a road (a side path or driveway that meets it between
        /// its two ends), the roads that end there and their other junctions.
        /// </summary>
        private void AddAttached(Entity junction, HashSet<Entity> updated)
        {
            if (!EntityManager.IsLive(junction) || !EntityManager.TryGetBuffer(junction, true, out DynamicBuffer<ConnectedEdge> edges))
                return;
            updated.Add(junction);
            foreach (ConnectedEdge connected in edges)
            {
                Entity edge = connected.m_Edge;
                if (!EntityManager.IsLive(edge) || !EntityManager.TryGetComponent(edge, out Edge ends)
                    || (ends.m_Start != junction && ends.m_End != junction)
                    || EntityManager.IsLostNode(ends.m_Start) || EntityManager.IsLostNode(ends.m_End))
                    continue;
                updated.Add(edge);
                AddJunctions(edge, updated);
            }
        }

        /// <summary>Whether this run will mark <paramref name="entity"/> Updated: it is queued for it, not deleted, and rebuilds are not blocked.</summary>
        private bool WillRebuild(Entity entity, RunState run) =>
            !run.m_RebuildsBlocked && run.m_Updated.Contains(entity) && !run.m_DeleteSet.Contains(entity);

        /// <summary>
        /// Queues an entity for Deleted together with its route children and vehicle
        /// layout; a deleted lane's owner is marked for Updated.
        /// </summary>
        private void QueueDelete(Entity entity, RunState run)
        {
            if (!run.m_DeleteSet.Add(entity))
                return;
            run.m_ToDelete.Add(entity);
            CascadeRouteChildren(entity, run);
            CascadeVehicleLayout(entity, run);
            // LaneReferencesSystem drops a deleted lane from its owner's SubLane buffer,
            // but lanes are only regenerated for Updated owners.
            if (EntityManager.HasComponent<Lane>(entity)
                && EntityManager.TryGetComponent(entity, out Owner owner) && EntityManager.IsLive(owner.m_Owner)
                && run.m_Updated.Add(owner.m_Owner))
                run.m_LaneOwners++;
        }

        /// <summary>
        /// VehicleUtils.DeleteVehicle deletes every member of a vehicle layout (tractor
        /// plus trailers) together; Game.Vehicles.ReferencesSystem alone would leave the
        /// trailers of a deleted tractor standing without a controller. Resolves the
        /// controller first, so a trailer takes its whole layout with it.
        /// </summary>
        private void CascadeVehicleLayout(Entity vehicle, RunState run)
        {
            Entity controller = vehicle;
            if (EntityManager.TryGetComponent(vehicle, out Controller c) && c.m_Controller != Entity.Null)
                controller = c.m_Controller;
            if (!EntityManager.TryGetBuffer(controller, true, out DynamicBuffer<LayoutElement> layout))
                return;
            foreach (LayoutElement element in layout)
            {
                if (QueueChild(element.m_Vehicle, run))
                    run.m_LayoutMembers++;
            }
            if (QueueChild(controller, run))
                run.m_LayoutMembers++;
            Detail($"Vehicle {vehicle.Index} belongs to a {layout.Length}-part layout (controller {controller.Index}), deleted together");
        }

        /// <summary>
        /// Queues a route's waypoints and segments with it. Vanilla's reactive cleanup
        /// leaves them: SubElementDeleteSystem cascades SubArea/SubNet/SubRoute/OwnedVehicle,
        /// and only ApplyRoutesSystem deletes route children, explicitly.
        /// </summary>
        private void CascadeRouteChildren(Entity route, RunState run)
        {
            int children = 0;
            if (EntityManager.TryGetBuffer(route, true, out DynamicBuffer<RouteWaypoint> waypoints))
            {
                foreach (RouteWaypoint waypoint in waypoints)
                {
                    if (QueueChild(waypoint.m_Waypoint, run))
                        children++;
                }
            }
            if (EntityManager.TryGetBuffer(route, true, out DynamicBuffer<RouteSegment> segments))
            {
                foreach (RouteSegment segment in segments)
                {
                    if (QueueChild(segment.m_Segment, run))
                        children++;
                }
            }
            if (children > 0)
            {
                run.m_RouteChildren += children;
                Detail($"Route {route.Index}: {children} waypoints/segments deleted with it");
            }
        }

        private bool QueueChild(Entity child, RunState run)
        {
            if (!EntityManager.IsLive(child) || !run.m_DeleteSet.Add(child))
                return false;
            run.m_ToDelete.Add(child);
            return true;
        }
    }
}
