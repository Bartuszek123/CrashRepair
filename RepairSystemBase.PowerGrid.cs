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
        /// Game.Serialization.ElectricityGraphSystem only logs "ElectricityFlowEdge for
        /// connected node X not found!". Power does not pass through that attachment.
        /// The missing links are created exactly as ElectricityEdgeGraphSystem creates
        /// them. Edges and nodes this run removes or leaves broken (<see cref="NetGone"/>)
        /// are left out. Returns the status sentence, or empty.
        /// </summary>
        private string RepairPowerLinks(RunState run)
        {
            bool fix = run.m_Options.Has(RepairOption.PowerLinks);
            List<PowerLink> links = CollectPowerLinks(NetGone(run));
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
                // node's ConnectedEdge lists the edges it sits on); EnsureFlowEdge
                // skips a link that already exists.
                if (flowNode == Entity.Null)
                    flowNode = CreateFlowNode(link.m_Node, link.m_Data);
                EnsureFlowEdge(flowNode, middle, link.m_Data);
                restored++;
                Detail($"Power link for {where}: restored");
            }

            int found = links.Count - broken;
            string message = fix
                ? $"{restored} missing power {Plural(restored, "connection")} restored where a power line is attached to the middle of another line or road."
                : $"{found} power {Plural(found, "connection")} missing where a power line is attached to the middle of another line or road. These can be restored.";
            if (broken > 0)
                message += $" {broken} {(found + restored > 0 ? "more " : string.Empty)}cannot be restored, the power grid data there is incomplete.";
            Mod.log.Warn(message);
            // Fixed only when links were restored and none is left missing.
            return fix && restored > 0 && broken == 0 ? StatusLabel.Fixed(message) : StatusLabel.Warning(message);
        }

        /// <summary>
        /// The missing links, collected before any is created: creating flow entities
        /// is a structural change that invalidates the ConnectedNode buffers being
        /// read. Runs on every load over every powered edge, so it reads by chunk and
        /// skips the edges without attachments (nearly all) before anything else.
        /// </summary>
        private List<PowerLink> CollectPowerLinks(HashSet<Entity> skip)
        {
            var links = new List<PowerLink>();
            // A node can be listed twice on one edge.
            var seen = new HashSet<(Entity, Entity)>();
            EntityTypeHandle entityType = GetEntityTypeHandle();
            BufferTypeHandle<ConnectedNode> connectedNodeType = GetBufferTypeHandle<ConnectedNode>(true);
            ComponentTypeHandle<ElectricityNodeConnection> connectionType = GetComponentTypeHandle<ElectricityNodeConnection>(true);
            using var chunks = m_PowerEdgeQuery.ToArchetypeChunkArray(Allocator.Temp);
            foreach (ArchetypeChunk chunk in chunks)
            {
                BufferAccessor<ConnectedNode> nodeBuffers = chunk.GetBufferAccessor(ref connectedNodeType);
                NativeArray<Entity> edges = chunk.GetNativeArray(entityType);
                NativeArray<ElectricityNodeConnection> connections = chunk.GetNativeArray(ref connectionType);
                for (int i = 0; i < edges.Length; i++)
                {
                    DynamicBuffer<ConnectedNode> nodes = nodeBuffers[i];
                    if (nodes.Length == 0 || skip.Contains(edges[i]))
                        continue;
                    Entity middle = connections[i].m_ElectricityNode;
                    foreach (ConnectedNode connected in nodes)
                    {
                        // The link test first: almost every link exists.
                        Entity node = connected.m_Node;
                        if (EntityManager.TryGetComponent(node, out ElectricityNodeConnection nodeConnection)
                            && HasFlowEdge(nodeConnection.m_ElectricityNode, middle))
                            continue;
                        if (skip.Contains(node) || !ConnectionData(node, out ElectricityConnectionData data))
                            continue;
                        if (seen.Add((edges[i], node)))
                            links.Add(new PowerLink { m_Edge = edges[i], m_Node = node, m_Middle = middle, m_Data = data });
                    }
                }
            }
            return links;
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
                if (endOfEdge && !ConnectionData(edge, out data))
                    continue;
                targets.Add((edgeConnection.m_ElectricityNode, data));
            }
            foreach (var (middle, data) in targets)
                EnsureFlowEdge(flowNode, middle, data);
            return flowNode;
        }

        /// <summary>The ElectricityConnectionData of the prefab of an edge or node.</summary>
        private bool ConnectionData(Entity holder, out ElectricityConnectionData data)
        {
            data = default;
            return EntityManager.TryGetComponent(holder, out PrefabRef prefabRef)
                && EntityManager.TryGetComponent(prefabRef.m_Prefab, out data);
        }

        private void EnsureFlowEdge(Entity a, Entity b, ElectricityConnectionData data)
        {
            if (!HasFlowEdge(a, b))
                ElectricityGraphUtils.CreateFlowEdge(EntityManager, m_ElectricityFlowSystem.edgeArchetype,
                    a, b, data.m_Direction, data.m_Capacity);
        }

        private bool IsFlowNode(Entity entity) =>
            EntityManager.IsLive(entity) && EntityManager.HasComponent<ElectricityFlowNode>(entity) && EntityManager.HasBuffer<ConnectedFlowEdge>(entity);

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
