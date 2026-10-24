using System.Collections.Generic;
using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;

namespace CrashRepair
{
    public abstract partial class RepairSystemBase
    {
        private struct PowerLink
        {
            public Entity m_Edge;
            public Entity m_Node;
            public Entity m_Middle;
            public ElectricityConnectionData m_Data;
        }

        private ElectricityFlowSystem m_ElectricityFlowSystem;
        private EntityQuery m_PowerEdgeQuery;

        private void CreatePowerGridQuery()
        {
            m_ElectricityFlowSystem = World.GetOrCreateSystemManaged<ElectricityFlowSystem>();
            m_PowerEdgeQuery = GetEntityQuery(
                ComponentType.ReadOnly<Game.Net.ElectricityConnection>(),
                ComponentType.ReadOnly<ElectricityNodeConnection>(),
                ComponentType.ReadOnly<Edge>(),
                ComponentType.ReadOnly<ConnectedNode>(),
                ComponentType.Exclude<Temp>(),
                ComponentType.Exclude<Deleted>());
        }

        /// <summary>
        /// A power line (or a building's power connection) attached to the middle of a
        /// powered edge (ConnectedNode) needs a flow edge from its node to the edge's
        /// middle flow node. Vanilla creates it when the edge, one of the node's own
        /// edges or the owning building is created (ElectricityEdgeGraphSystem,
        /// ElectricityBuildingGraphSystem); an attachment that appears on an
        /// Updated-only path stays unlinked, and the load-time
        /// Serialization.ElectricityGraphSystem only logs "ElectricityFlowEdge for
        /// connected node X not found!". Power does not pass through that attachment.
        /// The missing links are created exactly as ElectricityEdgeGraphSystem creates
        /// them. Edges and nodes in <paramref name="skip"/> (removed by this repair)
        /// are left out. Returns the status sentence, or empty.
        /// </summary>
        private string RepairPowerLinks(bool fix, HashSet<Entity> skip)
        {
            // Collected first: creating flow entities is a structural change that
            // invalidates the ConnectedNode buffers being read. A node can be listed
            // twice on one edge.
            var links = new List<PowerLink>();
            var seen = new HashSet<(Entity, Entity)>();
            using (var edges = m_PowerEdgeQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity edge in edges)
                {
                    if (skip.Contains(edge))
                        continue;
                    DynamicBuffer<ConnectedNode> nodes = EntityManager.GetBuffer<ConnectedNode>(edge, true);
                    if (nodes.Length == 0)
                        continue;
                    Entity middle = EntityManager.GetComponentData<ElectricityNodeConnection>(edge).m_ElectricityNode;
                    foreach (ConnectedNode connected in nodes)
                    {
                        // The link test first: almost every link exists.
                        Entity node = connected.m_Node;
                        if (EntityManager.TryGetComponent(node, out ElectricityNodeConnection nodeConnection)
                            && HasFlowEdge(nodeConnection.m_ElectricityNode, middle))
                            continue;
                        if (skip.Contains(node)
                            || !EntityManager.TryGetComponent(node, out PrefabRef prefabRef)
                            || !EntityManager.TryGetComponent(prefabRef.m_Prefab, out ElectricityConnectionData data))
                            continue;
                        if (seen.Add((edge, node)))
                            links.Add(new PowerLink { m_Edge = edge, m_Node = node, m_Middle = middle, m_Data = data });
                    }
                }
            }
            if (links.Count == 0)
                return string.Empty;

            int restored = 0, broken = 0;
            foreach (PowerLink link in links)
            {
                Entity middle = link.m_Middle;
                // Re-read: an earlier link may just have given this node its flow node.
                EntityManager.TryGetComponent(link.m_Node, out ElectricityNodeConnection nodeConnection);
                Entity flowNode = nodeConnection.m_ElectricityNode;
                string where = $"node {link.m_Node.Index} ({PrefabOf(link.m_Node)}) on segment {link.m_Edge.Index} ({PrefabOf(link.m_Edge)})";
                if (!IsFlowNode(middle) || (flowNode != Entity.Null && !IsFlowNode(flowNode)))
                {
                    broken++;
                    Detail($"Power link for {where}: flow graph entity missing, left alone");
                    continue;
                }
                if (!fix)
                {
                    Detail($"Power link for {where}: missing");
                    continue;
                }
                // Creating the node's flow node normally links this edge too (the
                // node's ConnectedEdge lists the edges it sits on); re-checked.
                if (flowNode == Entity.Null)
                    flowNode = CreateFlowNode(link.m_Node, link.m_Data);
                EnsureFlowEdge(flowNode, middle, link.m_Data);
                restored++;
                Detail($"Power link for {where}: restored");
            }

            int found = links.Count - broken;
            string message = fix
                ? $"Power grid: restored {restored} missing {Plural(restored, "connection")} where a power line attaches to the middle of another line or road."
                : $"Power grid: {found} {Plural(found, "connection")} missing where a power line attaches to the middle of another line or road (Repair now restores them).";
            if (broken > 0)
                message += $" {broken} more cannot be restored (incomplete power graph).";
            Mod.log.Warn(message);
            return message;
        }

        private static string Plural(int count, string noun) => count == 1 ? noun : noun + "s";

        /// <summary>
        /// ElectricityEdgeGraphSystem.GetOrCreateNetNodeConnection plus the links it
        /// then makes: to the middle flow node of every powered edge in the node's
        /// ConnectedEdge buffer, with the edge's capacity where the node is one of its
        /// ends (EnsureNodeEdgeConnections) and the node's own where it sits in the
        /// edge's middle (CreateEdgeMiddleNodeConnections).
        /// </summary>
        private Entity CreateFlowNode(Entity node, ElectricityConnectionData nodeData)
        {
            Entity flowNode = EntityManager.CreateEntity(m_ElectricityFlowSystem.nodeArchetype);
            EntityManager.AddComponentData(node, new ElectricityNodeConnection { m_ElectricityNode = flowNode });
            if (!EntityManager.TryGetBuffer(node, true, out DynamicBuffer<ConnectedEdge> connectedEdges))
                return flowNode;
            // Collected first, CreateFlowEdge is a structural change.
            var targets = new List<(Entity middle, ElectricityConnectionData data)>();
            foreach (ConnectedEdge connected in connectedEdges)
            {
                Entity edge = connected.m_Edge;
                if (!EntityManager.TryGetComponent(edge, out ElectricityNodeConnection edgeConnection)
                    || !IsFlowNode(edgeConnection.m_ElectricityNode)
                    || !EntityManager.TryGetComponent(edge, out Edge ends))
                    continue;
                ElectricityConnectionData data = nodeData;
                bool endOfEdge = ends.m_Start == node || ends.m_End == node;
                if (endOfEdge && !EdgeConnectionData(edge, out data))
                    continue;
                targets.Add((edgeConnection.m_ElectricityNode, data));
            }
            foreach (var (middle, data) in targets)
                EnsureFlowEdge(flowNode, middle, data);
            return flowNode;
        }

        private bool EdgeConnectionData(Entity edge, out ElectricityConnectionData data)
        {
            data = default;
            return EntityManager.TryGetComponent(edge, out PrefabRef prefabRef)
                && EntityManager.TryGetComponent(prefabRef.m_Prefab, out data);
        }

        private void EnsureFlowEdge(Entity a, Entity b, ElectricityConnectionData data)
        {
            if (!HasFlowEdge(a, b))
                ElectricityGraphUtils.CreateFlowEdge(EntityManager, m_ElectricityFlowSystem.edgeArchetype,
                    a, b, data.m_Direction, data.m_Capacity);
        }

        private bool IsFlowNode(Entity entity) =>
            entity != Entity.Null && EntityManager.Exists(entity)
            && EntityManager.HasBuffer<ConnectedFlowEdge>(entity)
            && !EntityManager.HasComponent<Deleted>(entity);

        /// <summary>ElectricityGraphUtils.HasAnyFlowEdge on the main thread (either direction).</summary>
        private bool HasFlowEdge(Entity a, Entity b)
        {
            if (!EntityManager.TryGetBuffer(a, true, out DynamicBuffer<ConnectedFlowEdge> connections))
                return false;
            foreach (ConnectedFlowEdge connection in connections)
            {
                if (EntityManager.TryGetComponent(connection.m_Edge, out ElectricityFlowEdge flowEdge)
                    && ((flowEdge.m_Start == a && flowEdge.m_End == b) || (flowEdge.m_Start == b && flowEdge.m_End == a)))
                    return true;
            }
            return false;
        }
    }
}
