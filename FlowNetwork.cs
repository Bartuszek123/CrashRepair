using System.Collections.Generic;
using Colossal.Entities;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Unity.Collections;
using Unity.Entities;

namespace CrashRepair
{
    /// <summary>
    /// The electricity or water graph next to the road network, as far as
    /// <see cref="LostJunctionSystem"/> needs it. Every junction and every segment has
    /// a flow node; a segment's (its middle node) is linked by one flow edge to each of
    /// its two junctions'. Built while a savegame loads, before the game rebuilds the
    /// ConnectedFlowEdge buffers, so links are looked up here and not in those.
    /// </summary>
    internal abstract class FlowNetwork
    {
        private readonly HashSet<Entity> m_FlowNodes = new HashSet<Entity>();
        private readonly Dictionary<Entity, List<Entity>> m_LinksOf = new Dictionary<Entity, List<Entity>>();
        /// <summary>The junction or segment each flow node belongs to.</summary>
        private readonly Dictionary<Entity, Entity> m_HolderOf = new Dictionary<Entity, Entity>();
        /// <summary>What the buildings supplied by each road use; read on first need.</summary>
        private Dictionary<Entity, int> m_Consumption;

        protected FlowNetwork(EntityManager entityManager)
        {
            m_EntityManager = entityManager;
        }

        protected readonly EntityManager m_EntityManager;

        public abstract string name { get; }

        /// <summary>The flow edges with an end that is not a flow node.</summary>
        public List<Entity> dangling { get; } = new List<Entity>();

        /// <summary>The segments of this network where they, or a junction of theirs, have no flow node, or the link between the two is gone.</summary>
        public List<Entity> incomplete { get; } = new List<Entity>();

        protected abstract EntityArchetype nodeArchetype { get; }
        /// <summary>
        /// Tells this network's flow nodes from the other's: both have the ConnectedFlowEdge
        /// buffer, and the solver reads this component unchecked.
        /// </summary>
        protected abstract ComponentType flowNodeType { get; }
        protected abstract ComponentType linkType { get; }
        /// <summary>Present on every segment that carries this network.</summary>
        protected abstract ComponentType carrierType { get; }
        /// <summary>Names the flow node of a junction or segment.</summary>
        protected abstract ComponentType connectionType { get; }

        /// <summary>The flow node a junction or segment names, or Entity.Null.</summary>
        protected abstract Entity RawFlowNode(Entity holder);
        protected abstract void SetFlowNode(Entity holder, Entity flowNode);
        protected abstract (Entity start, Entity end) Ends(Entity link);
        protected abstract void SetEnds(Entity link, Entity start, Entity end);
        /// <summary>A new flow edge with the capacity <paramref name="holder"/> (a segment or attached junction) gives it.</summary>
        protected abstract Entity CreateLink(Entity start, Entity end, Entity holder);
        /// <summary>
        /// The network's source and sink. Consumers along a road hang off a link from its
        /// middle node straight to the sink, so these two say nothing about junctions.
        /// </summary>
        protected abstract Entity sourceNode { get; }
        protected abstract Entity sinkNode { get; }
        /// <summary>Whether a junction attached along a segment is part of this network.</summary>
        protected abstract bool CarriesAttached(Entity junction);
        /// <summary>Whether the load reads the flow nodes of attached junctions.</summary>
        protected abstract bool loadReadsAttached { get; }
        protected abstract ComponentType consumerType { get; }
        /// <summary>On buildings with a cable or pipe of their own.</summary>
        protected abstract ComponentType ownConnectionType { get; }
        protected abstract int Consumption(Entity building);
        protected abstract Entity CreateSinkLink(Entity middle, int capacity);

        private bool IsFlowNode(Entity entity) => m_FlowNodes.Contains(entity);

        /// <summary>
        /// Finds the damage. Runs on every load; in three undamaged real cities all of these
        /// links and segments were intact, so a healthy one is never touched.
        /// </summary>
        public void FindDamage()
        {
            using (var query = m_EntityManager.CreateEntityQuery(
                flowNodeType, ComponentType.ReadOnly<ConnectedFlowEdge>(), ComponentType.Exclude<Deleted>()))
            using (var nodes = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity node in nodes)
                    m_FlowNodes.Add(node);
            }
            var linked = new HashSet<(Entity, Entity)>();
            using (var links = Entities(linkType))
            {
                foreach (Entity link in links)
                {
                    var (start, end) = Ends(link);
                    linked.Add((start, end));
                    if (!IsFlowNode(start) || !IsFlowNode(end))
                        dangling.Add(link);
                }
            }
            using (var segments = Entities(carrierType, connectionType, ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<PrefabRef>()))
            {
                foreach (Entity segment in segments)
                {
                    if (IsIncomplete(segment, linked))
                        incomplete.Add(segment);
                }
            }
        }

        private NativeArray<Entity> Entities(params ComponentType[] types)
        {
            using var query = m_EntityManager.CreateEntityQuery(types);
            return query.ToEntityArray(Allocator.Temp);
        }

        // The flow nodes ElectricityGraphSystem.cs:64-90 reads unchecked while loading, and the
        // links from the middle to both ends: the game makes those for a new road only, so
        // nothing past one that is gone would ever be supplied again.
        private bool IsIncomplete(Entity segment, HashSet<(Entity, Entity)> linked)
        {
            Edge ends = m_EntityManager.GetComponentData<Edge>(segment);
            Entity middle = RawFlowNode(segment), start = RawFlowNode(ends.m_Start), end = RawFlowNode(ends.m_End);
            if (!IsFlowNode(middle) || !IsFlowNode(start) || !IsFlowNode(end))
                return true;
            if (!(linked.Contains((start, middle)) || linked.Contains((middle, start)))
                || !(linked.Contains((middle, end)) || linked.Contains((end, middle))))
                return true;
            if (!loadReadsAttached || !m_EntityManager.TryGetBuffer(segment, true, out DynamicBuffer<ConnectedNode> attached))
                return false;
            foreach (ConnectedNode node in attached)
            {
                if (CarriesAttached(node.m_Node) && !IsFlowNode(RawFlowNode(node.m_Node)))
                    return true;
            }
            return false;
        }

        /// <summary>Reads the whole graph; only needed once damage was found.</summary>
        public void ReadGraph()
        {
            using (var links = Entities(linkType))
            {
                foreach (Entity link in links)
                {
                    var (start, end) = Ends(link);
                    Remember(start, link);
                    Remember(end, link);
                }
            }
            foreach (ComponentType holderType in new[] { ComponentType.ReadOnly<Node>(), ComponentType.ReadOnly<Edge>() })
            {
                using var holders = Entities(holderType, connectionType);
                foreach (Entity holder in holders)
                {
                    // A lost junction frees its flow node for the one that takes its place.
                    bool lost = m_EntityManager.HasComponent<Node>(holder) && m_EntityManager.IsLostNode(holder);
                    if (!lost && !m_EntityManager.HasComponent<Deleted>(holder))
                        m_HolderOf[RawFlowNode(holder)] = holder;
                }
            }
        }

        /// <summary>The segments whose own links lost an end, although all their flow nodes may be there.</summary>
        public IEnumerable<Entity> DanglingSegments()
        {
            foreach (Entity link in dangling)
            {
                var (start, end) = Ends(link);
                foreach (Entity flowNode in new[] { start, end })
                {
                    if (IsFlowNode(flowNode) && m_HolderOf.TryGetValue(flowNode, out Entity holder) && m_EntityManager.HasComponent<Edge>(holder))
                        yield return holder;
                }
            }
        }

        /// <summary>The live junction a flow node belongs to, or Entity.Null.</summary>
        public Entity JunctionOf(Entity flowNode) =>
            IsFlowNode(flowNode) && m_HolderOf.TryGetValue(flowNode, out Entity holder) && m_EntityManager.HasComponent<Node>(holder)
                ? holder : Entity.Null;

        /// <summary>The flow node of a junction, or Entity.Null when it has none.</summary>
        public Entity FlowNodeOf(Entity junction)
        {
            Entity flowNode = RawFlowNode(junction);
            return IsFlowNode(flowNode) ? flowNode : Entity.Null;
        }

        /// <summary>
        /// The flow node that stood for the lost end of <paramref name="segment"/>, when it
        /// survived: a neighbour of the segment's middle node that is not the other junction's,
        /// nor that of a junction attached along the segment, nor another segment's, nor the
        /// network's source or sink. With both ends unknown the direction of the link tells
        /// them apart (vanilla links start to middle to end).
        /// </summary>
        public Entity SurvivingEnd(Entity segment, bool atEnd)
        {
            Entity middle = RawFlowNode(segment);
            if (!IsFlowNode(middle) || !m_LinksOf.TryGetValue(middle, out List<Entity> links))
                return Entity.Null;
            Edge ends = m_EntityManager.GetComponentData<Edge>(segment);
            Entity other = FlowNodeOf(atEnd ? ends.m_Start : ends.m_End);
            var attachedNodes = new HashSet<Entity>();
            if (m_EntityManager.TryGetBuffer(segment, true, out DynamicBuffer<ConnectedNode> attached))
            {
                foreach (ConnectedNode node in attached)
                    attachedNodes.Add(RawFlowNode(node.m_Node));
            }
            Entity found = Entity.Null;
            foreach (Entity link in links)
            {
                var (start, end) = Ends(link);
                Entity neighbour = start == middle ? end : start;
                if (!IsFlowNode(neighbour) || neighbour == other || neighbour == sourceNode || neighbour == sinkNode || attachedNodes.Contains(neighbour)
                    || (m_HolderOf.TryGetValue(neighbour, out Entity holder) && m_EntityManager.HasComponent<Edge>(holder)))
                    continue;
                if (other == Entity.Null && (start == middle) != atEnd)
                    continue;
                // More than one candidate proves nothing.
                if (found != Entity.Null && found != neighbour)
                    return Entity.Null;
                found = neighbour;
            }
            return found;
        }

        /// <summary>
        /// Makes sure the segment, both its junctions, the junctions attached along it and
        /// the links between them exist. Both junctions must be alive.
        /// </summary>
        public void Connect(Entity segment)
        {
            if (!m_EntityManager.HasComponent(segment, carrierType) || !m_EntityManager.HasComponent(segment, connectionType))
                return;
            Edge ends = m_EntityManager.GetComponentData<Edge>(segment);
            Entity survivingStart = SurvivingEnd(segment, false), survivingEnd = SurvivingEnd(segment, true);
            bool newMiddle = !IsFlowNode(RawFlowNode(segment));
            Entity middle = EnsureFlowNode(segment, Entity.Null);
            Entity start = EnsureFlowNode(ends.m_Start, survivingStart);
            Entity end = EnsureFlowNode(ends.m_End, survivingEnd);
            EnsureLink(start, middle, middle, segment);
            EnsureLink(middle, end, middle, segment);
            if (newMiddle)
                LinkConsumers(segment, middle);

            if (!m_EntityManager.TryGetBuffer(segment, true, out DynamicBuffer<ConnectedNode> buffer))
                return;
            // Copied: creating a flow node or edge invalidates the buffer.
            using var attached = buffer.ToNativeArray(Allocator.Temp);
            foreach (ConnectedNode node in attached)
            {
                if (CarriesAttached(node.m_Node))
                    EnsureLink(EnsureFlowNode(node.m_Node, Entity.Null), middle, middle, node.m_Node);
            }
        }

        /// <summary>
        /// Buildings without a cable or pipe of their own are supplied by one link from the
        /// road's middle node to the sink. The game makes it again only when a building changes
        /// its road (ElectricityRoadConnectionGraphSystem), so a new middle node needs one.
        /// </summary>
        private void LinkConsumers(Entity segment, Entity middle)
        {
            if (m_Consumption == null)
            {
                m_Consumption = new Dictionary<Entity, int>();
                using var query = m_EntityManager.CreateEntityQuery(
                    ComponentType.ReadOnly<Building>(), consumerType, ComponentType.Exclude(ownConnectionType.TypeIndex), ComponentType.Exclude<Deleted>());
                using var buildings = query.ToEntityArray(Allocator.Temp);
                foreach (Entity building in buildings)
                {
                    Entity road = m_EntityManager.GetComponentData<Building>(building).m_RoadEdge;
                    m_Consumption.TryGetValue(road, out int sum);
                    m_Consumption[road] = sum + Consumption(building);
                }
            }
            if (m_Consumption.TryGetValue(segment, out int capacity) && IsFlowNode(sinkNode))
                Remember(middle, CreateSinkLink(middle, capacity));
        }

        private Entity EnsureFlowNode(Entity holder, Entity surviving)
        {
            Entity flowNode = RawFlowNode(holder);
            if (IsFlowNode(flowNode))
                return flowNode;
            flowNode = surviving != Entity.Null && !m_HolderOf.ContainsKey(surviving) ? surviving : CreateFlowNode();
            SetFlowNode(holder, flowNode);
            m_HolderOf[flowNode] = holder;
            return flowNode;
        }

        private Entity CreateFlowNode()
        {
            Entity flowNode = m_EntityManager.CreateEntity(nodeArchetype);
            m_FlowNodes.Add(flowNode);
            return flowNode;
        }

        /// <summary>Links two flow nodes, one of them <paramref name="middle"/>. A link that lost its end is attached again before a new one is made.</summary>
        private void EnsureLink(Entity start, Entity end, Entity middle, Entity holder)
        {
            Entity other = start == middle ? end : start;
            Entity loose = Entity.Null;
            if (m_LinksOf.TryGetValue(middle, out List<Entity> links))
            {
                foreach (Entity link in links)
                {
                    var (a, b) = Ends(link);
                    if ((a == middle && b == other) || (a == other && b == middle))
                        return;
                    // Only a loose link that points the same way: the other one may belong
                    // to the segment's other end.
                    if ((a == middle) == (start == middle) && !IsFlowNode(a == middle ? b : a))
                        loose = link;
                }
            }
            if (loose != Entity.Null)
                SetEnds(loose, start, end);
            else
                Remember(middle, CreateLink(start, end, holder));
        }

        /// <summary>
        /// Gives every flow edge that still lacks an end a flow node of its own. The game
        /// reads both ends unchecked while loading (ConnectedFlowEdgeSystem). The edge
        /// itself stays, because buildings can refer to it; with a separate node at its end
        /// it carries nothing. Returns how many there were.
        /// </summary>
        public int CloseLooseLinks()
        {
            int closed = 0;
            foreach (Entity link in dangling)
            {
                var (start, end) = Ends(link);
                bool startOk = IsFlowNode(start), endOk = IsFlowNode(end);
                if (startOk && endOk)
                    continue;
                closed++;
                SetEnds(link, startOk ? start : CreateFlowNode(), endOk ? end : CreateFlowNode());
            }
            return closed;
        }

        private void Remember(Entity flowNode, Entity link)
        {
            if (!m_LinksOf.TryGetValue(flowNode, out List<Entity> links))
                m_LinksOf[flowNode] = links = new List<Entity>();
            links.Add(link);
        }

        protected void SetOrAdd<T>(Entity entity, T data) where T : unmanaged, IComponentData
        {
            if (m_EntityManager.HasComponent<T>(entity))
                m_EntityManager.SetComponentData(entity, data);
            else
                m_EntityManager.AddComponentData(entity, data);
        }

        protected bool TryGetPrefabData<T>(Entity holder, out T data) where T : unmanaged, IComponentData
        {
            data = default;
            return m_EntityManager.TryGetComponent(holder, out PrefabRef prefabRef)
                && m_EntityManager.TryGetComponent(prefabRef.m_Prefab, out data);
        }
    }

    internal sealed class ElectricityNetwork : FlowNetwork
    {
        private readonly ElectricityFlowSystem m_System;

        public ElectricityNetwork(World world) : base(world.EntityManager)
        {
            m_System = world.GetOrCreateSystemManaged<ElectricityFlowSystem>();
        }

        public override string name => "power";
        protected override EntityArchetype nodeArchetype => m_System.nodeArchetype;
        protected override ComponentType flowNodeType => ComponentType.ReadOnly<ElectricityFlowNode>();
        protected override ComponentType linkType => ComponentType.ReadOnly<ElectricityFlowEdge>();
        protected override ComponentType carrierType => ComponentType.ReadOnly<Game.Net.ElectricityConnection>();
        protected override ComponentType connectionType => ComponentType.ReadOnly<ElectricityNodeConnection>();

        protected override Entity sourceNode => m_System.sourceNode;
        protected override Entity sinkNode => m_System.sinkNode;
        protected override bool CarriesAttached(Entity junction) => TryGetPrefabData(junction, out ElectricityConnectionData _);
        protected override bool loadReadsAttached => true;
        protected override ComponentType consumerType => ComponentType.ReadOnly<ElectricityConsumer>();
        protected override ComponentType ownConnectionType => ComponentType.ReadOnly<ElectricityBuildingConnection>();
        protected override int Consumption(Entity building) => m_EntityManager.GetComponentData<ElectricityConsumer>(building).m_WantedConsumption;
        protected override Entity CreateSinkLink(Entity middle, int capacity) =>
            ElectricityGraphUtils.CreateFlowEdge(m_EntityManager, m_System.edgeArchetype, middle, sinkNode, FlowDirection.Forward, capacity);

        protected override Entity RawFlowNode(Entity holder) =>
            m_EntityManager.TryGetComponent(holder, out ElectricityNodeConnection connection) ? connection.m_ElectricityNode : Entity.Null;

        protected override void SetFlowNode(Entity holder, Entity flowNode) =>
            SetOrAdd(holder, new ElectricityNodeConnection { m_ElectricityNode = flowNode });

        protected override (Entity start, Entity end) Ends(Entity link)
        {
            var data = m_EntityManager.GetComponentData<ElectricityFlowEdge>(link);
            return (data.m_Start, data.m_End);
        }

        protected override void SetEnds(Entity link, Entity start, Entity end)
        {
            var data = m_EntityManager.GetComponentData<ElectricityFlowEdge>(link);
            data.m_Start = start;
            data.m_End = end;
            m_EntityManager.SetComponentData(link, data);
        }

        protected override Entity CreateLink(Entity start, Entity end, Entity holder)
        {
            // The defaults the game falls back to for a missing road type (ElectricityGraphSystem.cs:68).
            if (!TryGetPrefabData(holder, out ElectricityConnectionData data))
                data = new ElectricityConnectionData { m_Capacity = 400000, m_Direction = FlowDirection.Both };
            return ElectricityGraphUtils.CreateFlowEdge(m_EntityManager, m_System.edgeArchetype, start, end, data.m_Direction, data.m_Capacity);
        }
    }

    internal sealed class WaterNetwork : FlowNetwork
    {
        private readonly WaterPipeFlowSystem m_System;

        public WaterNetwork(World world) : base(world.EntityManager)
        {
            m_System = world.GetOrCreateSystemManaged<WaterPipeFlowSystem>();
        }

        public override string name => "water";
        protected override EntityArchetype nodeArchetype => m_System.nodeArchetype;
        protected override ComponentType flowNodeType => ComponentType.ReadOnly<WaterPipeNode>();
        protected override ComponentType linkType => ComponentType.ReadOnly<WaterPipeEdge>();
        protected override ComponentType carrierType => ComponentType.ReadOnly<Game.Net.WaterPipeConnection>();
        protected override ComponentType connectionType => ComponentType.ReadOnly<WaterPipeNodeConnection>();

        protected override Entity sourceNode => m_System.sourceNode;
        protected override Entity sinkNode => m_System.sinkNode;
        protected override bool CarriesAttached(Entity junction) => TryGetPrefabData(junction, out WaterPipeConnectionData _);
        // The load has no water counterpart of ElectricityGraphSystem.
        protected override bool loadReadsAttached => false;
        protected override ComponentType consumerType => ComponentType.ReadOnly<WaterConsumer>();
        protected override ComponentType ownConnectionType => ComponentType.ReadOnly<WaterPipeBuildingConnection>();
        protected override int Consumption(Entity building) => m_EntityManager.GetComponentData<WaterConsumer>(building).m_WantedConsumption;
        protected override Entity CreateSinkLink(Entity middle, int capacity) =>
            WaterPipeGraphUtils.CreateFlowEdge(m_EntityManager, m_System.edgeArchetype, middle, sinkNode, capacity, capacity);

        protected override Entity RawFlowNode(Entity holder) =>
            m_EntityManager.TryGetComponent(holder, out WaterPipeNodeConnection connection) ? connection.m_WaterPipeNode : Entity.Null;

        protected override void SetFlowNode(Entity holder, Entity flowNode) =>
            SetOrAdd(holder, new WaterPipeNodeConnection { m_WaterPipeNode = flowNode });

        protected override (Entity start, Entity end) Ends(Entity link)
        {
            var data = m_EntityManager.GetComponentData<WaterPipeEdge>(link);
            return (data.m_Start, data.m_End);
        }

        protected override void SetEnds(Entity link, Entity start, Entity end)
        {
            var data = m_EntityManager.GetComponentData<WaterPipeEdge>(link);
            data.m_Start = start;
            data.m_End = end;
            m_EntityManager.SetComponentData(link, data);
        }

        protected override Entity CreateLink(Entity start, Entity end, Entity holder)
        {
            // Saved on a segment itself, so it is there even when the road type is missing.
            if (m_EntityManager.TryGetComponent(holder, out Game.Net.WaterPipeConnection segment))
                return WaterPipeGraphUtils.CreateFlowEdge(m_EntityManager, m_System.edgeArchetype, start, end, segment.m_FreshCapacity, segment.m_SewageCapacity);
            TryGetPrefabData(holder, out WaterPipeConnectionData data);
            return WaterPipeGraphUtils.CreateFlowEdge(m_EntityManager, m_System.edgeArchetype, start, end, data.m_FreshCapacity, data.m_SewageCapacity);
        }
    }
}
