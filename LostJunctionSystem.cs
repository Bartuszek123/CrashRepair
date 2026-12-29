using System.Collections.Generic;
using System.Linq;
using Colossal.Entities;
using Colossal.Mathematics;
using Colossal.Serialization.Entities;
using Game;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Serialization;
using Game.Simulation;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.Scripting;
using PathNode = Game.Pathfind.PathNode;

namespace CrashRepair
{
    /// <summary>
    /// Gives road segments whose end junction is gone a junction again, while the
    /// savegame loads. It cannot wait for a repair in the running game: the load itself
    /// reads both ends unchecked (Game.Serialization.ElectricityGraphSystem.cs:64), and so
    /// does the first frame for every segment (CompositionSelectSystem, GeometrySystem).
    /// Registered right before ConnectedEdgeSystem, which then lists the segments at the
    /// new junctions like at any other. Nothing is removed. Power and water connections
    /// the load would read although they are gone are completed too, on every segment
    /// (<see cref="FlowNetwork"/>).
    /// </summary>
    public partial class LostJunctionSystem : GameSystemBase
    {
        /// <summary>One end of a segment without a junction.</summary>
        private sealed class LostEnd
        {
            public Entity m_Segment;
            public bool m_AtEnd;
            public float3 m_Position;
            public float3 m_Tangent;
            public Entity m_Prefab;
            /// <summary>The flow nodes that stood for the lost junction, one per network, or Entity.Null.</summary>
            public Entity[] m_FlowNodes;
            /// <summary>The junction that still has a lane leading to or from this end, or Entity.Null.</summary>
            public Entity m_LaneJunction;
        }

        private LoadGameSystem m_LoadGameSystem;
        private TerrainSystem m_TerrainSystem;
        private EntityQuery m_SegmentQuery;
        private EntityQuery m_JunctionQuery;
        private EntityQuery m_JunctionLaneQuery;
        private EntityQuery m_VehicleLaneQuery;
        private EntityQuery m_LaneQuery;
        private FlowNetwork[] m_Networks;
        // Built on first need, dropped after the load.
        private readonly Dictionary<Entity, Entity> m_JunctionByPrefab = new Dictionary<Entity, Entity>();
        private readonly Dictionary<(bool geometry, bool road), Entity> m_JunctionByKind = new Dictionary<(bool, bool), Entity>();

        // The roads around the restored junctions, still to be marked Updated so the game
        // builds their lanes. That has to wait for the running game: during the load the
        // road search tree is empty and buildings would lose their road.
        private readonly HashSet<Entity> m_ToRebuild = new HashSet<Entity>();

        /// <summary>The status line about this load, or empty.</summary>
        internal string status { get; private set; } = string.Empty;

        // The new junctions whose height above ground is only estimated.
        private readonly HashSet<Entity> m_ToMeasure = new HashSet<Entity>();

        // Lanes of lost junctions that nothing ties to a restored one (painted markings).
        private readonly List<Entity> m_StrayLanes = new List<Entity>();

        internal bool hasPendingRebuild => m_ToRebuild.Count > 0;

        /// <summary>
        /// Hands over the roads that still have to be marked Updated, with every other road at
        /// the same junctions: the added road changes where those are cut off. The stray lanes
        /// are deleted now, as the rebuilt junctions paint their own.
        /// </summary>
        internal Entity[] TakeRebuild()
        {
            foreach (Entity junction in m_ToRebuild.ToArray())
            {
                if (!EntityManager.TryGetBuffer(junction, true, out DynamicBuffer<ConnectedEdge> edges))
                    continue;
                foreach (ConnectedEdge edge in edges)
                {
                    if (EntityManager.IsLive(edge.m_Edge) && !HasLostEnd(edge.m_Edge))
                        m_ToRebuild.Add(edge.m_Edge);
                }
            }
            Entity[] roads = m_ToRebuild.Where(e => EntityManager.IsLive(e)).ToArray();
            m_ToRebuild.Clear();
            MeasureElevation();
            using var strays = new NativeArray<Entity>(m_StrayLanes.Where(e => EntityManager.IsLive(e)).ToArray(), Allocator.Temp);
            EntityManager.AddComponent<Deleted>(strays);
            m_StrayLanes.Clear();
            return roads;
        }

        /// <summary>
        /// Sets the height above ground of the new junctions the way CourseSplitSystem.cs:3549
        /// does for a drawn road. The terrain cannot be sampled while loading, and a wrong
        /// height would rebuild the road as a bridge or tunnel.
        /// </summary>
        private void MeasureElevation()
        {
            TerrainHeightData terrain = m_TerrainSystem.GetHeightData();
            foreach (Entity junction in m_ToMeasure)
            {
                if (!terrain.isCreated || !EntityManager.IsLive(junction)
                    || !EntityManager.TryGetComponent(EntityManager.GetComponentData<PrefabRef>(junction).m_Prefab, out NetGeometryData geometry))
                    continue;
                Node node = EntityManager.GetComponentData<Node>(junction);
                float3 side = math.mul(node.m_Rotation, new float3(geometry.m_DefaultWidth * 0.5f, 0f, 0f));
                float2 elevation = node.m_Position.y - new float2(
                    TerrainUtils.SampleHeight(ref terrain, node.m_Position - side), TerrainUtils.SampleHeight(ref terrain, node.m_Position + side));
                elevation = math.select(float2.zero, elevation, math.abs(elevation) >= geometry.m_ElevationLimit);
                if (math.any(elevation != 0f))
                    EntityManager.AddComponentData(junction, new Elevation(elevation));
                else
                    EntityManager.RemoveComponent<Elevation>(junction);
            }
            m_ToMeasure.Clear();
        }

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            m_LoadGameSystem = World.GetOrCreateSystemManaged<LoadGameSystem>();
            m_TerrainSystem = World.GetOrCreateSystemManaged<TerrainSystem>();
            m_SegmentQuery = GetEntityQuery(
                ComponentType.ReadOnly<Edge>(),
                ComponentType.ReadOnly<Curve>(),
                ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Deleted>());
            m_JunctionQuery = GetEntityQuery(
                ComponentType.ReadOnly<Node>(),
                ComponentType.ReadOnly<ConnectedEdge>(),
                ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Deleted>());
            m_JunctionLaneQuery = GetEntityQuery(
                ComponentType.ReadOnly<Lane>(),
                ComponentType.ReadWrite<Owner>(),
                ComponentType.Exclude<EdgeLane>(),
                ComponentType.Exclude<Deleted>());
            m_LaneQuery = GetEntityQuery(
                ComponentType.ReadOnly<Lane>(),
                ComponentType.ReadOnly<Owner>(),
                ComponentType.Exclude<Deleted>());
            m_VehicleLaneQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Lane>(), ComponentType.ReadOnly<Owner>() },
                Any = new[] { ComponentType.ReadOnly<Game.Net.CarLane>(), ComponentType.ReadOnly<Game.Net.TrackLane>() },
                None = new[] { ComponentType.ReadOnly<EdgeLane>(), ComponentType.ReadOnly<Deleted>() }
            });
        }

        [Preserve]
        protected override void OnUpdate()
        {
            status = string.Empty;
            m_ToRebuild.Clear();
            m_ToMeasure.Clear();
            m_StrayLanes.Clear();
            if (m_LoadGameSystem.context.purpose != Purpose.LoadGame || Mod.settings == null || !Mod.settings.RestoreJunctions)
                return;
            Mod.EnsureLogLevel();
            if (!Guard.Run("Restoring lost junctions", Restore))
                status = StatusLabel.Error("Roads that lost a junction could not be repaired. See Logs/CrashRepair.log.");
            m_Networks = null;
            m_JunctionByPrefab.Clear();
            m_JunctionByKind.Clear();
        }

        private void Restore()
        {
            EntityManager.CompleteAllTrackedJobs();
            m_Networks = new FlowNetwork[] { new ElectricityNetwork(World), new WaterNetwork(World) };
            List<LostEnd> lost = FindLostEnds();
            foreach (FlowNetwork network in m_Networks)
                network.FindDamage();
            if (lost.Count == 0 && m_Networks.All(n => n.dangling.Count == 0 && n.incomplete.Count == 0))
                return;

            Mod.log.Warn($"Damaged road network: {lost.Count} segment ends without a junction, "
                + string.Join(", ", m_Networks.Select(n => $"{n.dangling.Count} {n.name} links without an end, {n.incomplete.Count} segments with an incomplete {n.name} connection")));
            foreach (FlowNetwork network in m_Networks)
                network.ReadGraph();
            foreach (LostEnd end in lost)
                end.m_FlowNodes = m_Networks.Select(n => n.SurvivingEnd(end.m_Segment, end.m_AtEnd)).ToArray();

            // A second try can succeed: a road type that is missing copies its junction from
            // the segment's other end, which may have been restored in between.
            var junctions = new HashSet<Entity>();
            List<List<LostEnd>> open = GroupEnds(lost);
            int before;
            do
            {
                before = open.Count;
                open.RemoveAll(group => GiveJunction(group, junctions));
            }
            while (open.Count > 0 && open.Count < before);
            foreach (List<LostEnd> group in open)
                Mod.log.Error($"No junction could be made for {Describe(group)}: the road type is missing and the city has no junction like it to copy");

            // The junction each segment end that lost one leads to now.
            var junctionAt = new Dictionary<(int segment, bool atEnd), Entity>();
            foreach (LostEnd end in lost)
            {
                Entity junction = JunctionAt(end.m_Segment, end.m_AtEnd);
                if (!EntityManager.IsLostNode(junction))
                    junctionAt[(end.m_Segment.Index, end.m_AtEnd)] = junction;
            }
            AdoptLanes(junctionAt);
            var restored = new HashSet<Entity>(lost.Select(e => e.m_Segment).Where(s => !HasLostEnd(s)));
            // Not among the restored for the player: these roads were whole themselves.
            var passing = new HashSet<Entity>(AttachJunctions(junctionAt).Where(s => !HasLostEnd(s)));
            foreach (Entity segment in restored.Union(passing))
            {
                Edge ends = EntityManager.GetComponentData<Edge>(segment);
                m_ToRebuild.UnionWith(new[] { segment, ends.m_Start, ends.m_End });
            }

            int completed = 0, closed = 0;
            foreach (FlowNetwork network in m_Networks)
            {
                foreach (Entity segment in network.incomplete.Union(network.DanglingSegments()).Union(restored).Union(passing).Where(s => !HasLostEnd(s)).ToList())
                {
                    network.Connect(segment);
                    if (!restored.Contains(segment) && !passing.Contains(segment))
                        completed++;
                }
                closed += network.CloseLooseLinks();
            }

            int failed = open.Sum(g => g.Count);
            Mod.log.Warn($"Lost junctions: {restored.Count} segments repaired with {junctions.Count} junctions, {failed} segment ends could not be repaired, {completed} other power or water connections completed, {closed} loose links closed");
            status = Status(restored.Count, failed, completed + closed);
        }

        private static string Status(int segments, int failed, int links)
        {
            var parts = new List<string>();
            if (failed > 0)
                parts.Add($"{failed} road ends have lost their junction and the road type is missing.");
            if (segments > 0)
                parts.Add($"{segments} roads or lines had lost a junction and got one again while the city loaded. Check them on the map (positions in Logs/CrashRepair.log), a road may need to be connected again. Custom lane, priority and traffic light settings of those junctions are lost.");
            if (links > 0)
                parts.Add($"{links} damaged power or water connections were repaired or closed off while the city loaded.");
            string text = string.Join(" ", parts);
            return failed == 0 ? StatusLabel.Fixed(text) : StatusLabel.Unrepairable(text);
        }

        private List<LostEnd> FindLostEnds()
        {
            var lost = new List<LostEnd>();
            using var segments = m_SegmentQuery.ToEntityArray(Allocator.Temp);
            using var edges = m_SegmentQuery.ToComponentDataArray<Edge>(Allocator.Temp);
            BufferLookup<ConnectedEdge> junctions = GetBufferLookup<ConnectedEdge>(true);
            for (int i = 0; i < segments.Length; i++)
            {
                bool startLost = !junctions.HasBuffer(edges[i].m_Start), endLost = !junctions.HasBuffer(edges[i].m_End);
                if (!startLost && !endLost)
                    continue;
                Bezier4x3 curve = EntityManager.GetComponentData<Curve>(segments[i]).m_Bezier;
                Entity prefab = EntityManager.GetComponentData<PrefabRef>(segments[i]).m_Prefab;
                if (startLost)
                    lost.Add(new LostEnd { m_Segment = segments[i], m_Position = curve.a, m_Tangent = MathUtils.StartTangent(curve), m_Prefab = prefab });
                if (endLost)
                    lost.Add(new LostEnd { m_Segment = segments[i], m_AtEnd = true, m_Position = curve.d, m_Tangent = MathUtils.EndTangent(curve), m_Prefab = prefab });
            }
            return lost;
        }

        private bool HasLostEnd(Entity segment)
        {
            Edge ends = EntityManager.GetComponentData<Edge>(segment);
            return EntityManager.IsLostNode(ends.m_Start) || EntityManager.IsLostNode(ends.m_End);
        }

        private Entity JunctionAt(Entity segment, bool atEnd)
        {
            Edge ends = EntityManager.GetComponentData<Edge>(segment);
            return atEnd ? ends.m_End : ends.m_Start;
        }

        private Entity OtherJunction(LostEnd end) => JunctionAt(end.m_Segment, !end.m_AtEnd);

        /// <summary>
        /// Sorts the ends into the junctions they shared, on proof only: a lane that led across
        /// the junction, or a surviving flow node. The position is no proof, as mods such as
        /// Move It and Node Controller move road ends away from their junction. An end without
        /// proof gets a junction of its own. The two ends of one segment never share one.
        /// </summary>
        private List<List<LostEnd>> GroupEnds(List<LostEnd> lost)
        {
            var groupOf = lost.ToDictionary(e => e, e => new List<LostEnd> { e });
            void Join(LostEnd a, LostEnd b)
            {
                List<LostEnd> group = groupOf[a], other = groupOf[b];
                if (group == other || !other.TrueForAll(e => Fits(group, e)))
                    return;
                group.AddRange(other);
                foreach (LostEnd end in other)
                    groupOf[end] = group;
            }

            foreach (var (from, to) in LaneConnections(lost))
                Join(from, to);
            foreach (var sameNode in lost.SelectMany(e => e.m_FlowNodes.Where(n => n != Entity.Null).Select(n => (node: n, end: e))).GroupBy(x => x.node, x => x.end))
            {
                LostEnd first = sameNode.First();
                foreach (LostEnd end in sameNode.Skip(1))
                    Join(first, end);
            }
            return groupOf.Values.Distinct().ToList();
        }

        /// <summary>
        /// The pairs of ends a lane led between. A lane names the segments it starts and ends
        /// at, and which end of them, in its path nodes; those are saved with the lane. Only car
        /// and track lanes count: a footpath can also lead from a road to a path that ends beside
        /// its junction. Notes the junction too when the lane still belongs to a living one.
        /// </summary>
        private List<(LostEnd from, LostEnd to)> LaneConnections(List<LostEnd> lost)
        {
            var pairs = new List<(LostEnd, LostEnd)>();
            if (lost.Count == 0)
                return pairs;
            var ends = lost.ToDictionary(e => (e.m_Segment.Index, e.m_AtEnd));
            LostEnd Find(PathNode node) => TryGetSegmentEnd(node, out var key) && ends.TryGetValue(key, out LostEnd end) ? end : null;
            using var lanes = m_VehicleLaneQuery.ToComponentDataArray<Lane>(Allocator.Temp);
            using var owners = m_VehicleLaneQuery.ToComponentDataArray<Owner>(Allocator.Temp);
            for (int i = 0; i < lanes.Length; i++)
            {
                LostEnd from = Find(lanes[i].m_StartNode), to = Find(lanes[i].m_EndNode);
                if (from != null && to != null && from != to)
                    pairs.Add((from, to));
                if ((from != null || to != null) && !EntityManager.IsLostNode(owners[i].m_Owner))
                {
                    if (from != null)
                        from.m_LaneJunction = owners[i].m_Owner;
                    if (to != null)
                        to.m_LaneJunction = owners[i].m_Owner;
                }
            }
            return pairs;
        }

        /// <summary>
        /// The segment end a path node stands for. LaneSystem.cs:2599 numbers the start 0 and
        /// the end 4; a position along the curve means the middle of the segment, which says
        /// nothing about its ends.
        /// </summary>
        private static bool TryGetSegmentEnd(PathNode node, out (int segment, bool atEnd) end)
        {
            int part = node.GetLaneIndex() >> 8;
            end = (node.GetOwnerIndex(), part == 4);
            return (part == 0 || part == 4) && node.GetCurvePos() == 0f;
        }

        private static bool Fits(List<LostEnd> group, LostEnd end) =>
            group.TrueForAll(e => e.m_Segment != end.m_Segment
                && !Contradicts(e.m_FlowNodes, end.m_FlowNodes));

        /// <summary>One junction has one flow node per network, so two different ones mean two junctions.</summary>
        private static bool Contradicts(Entity[] a, Entity[] b)
        {
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != Entity.Null && b[i] != Entity.Null && a[i] != b[i])
                    return true;
            }
            return false;
        }

        /// <summary>Joins the ends to the junction they belong to, or to a new one. False when neither is possible.</summary>
        private bool GiveJunction(List<LostEnd> group, HashSet<Entity> junctions)
        {
            Entity junction = FindJunction(group);
            bool found = junction != Entity.Null;
            if (!found)
                junction = CreateJunction(group);
            if (junction == Entity.Null)
                return false;
            Mod.log.Warn($"{(found ? "Existing" : "New")} junction {junction.Index} at {group[0].m_Position} for {Describe(group)}");
            junctions.Add(junction);
            foreach (LostEnd end in group)
            {
                Edge ends = EntityManager.GetComponentData<Edge>(end.m_Segment);
                if (end.m_AtEnd)
                    ends.m_End = junction;
                else
                    ends.m_Start = junction;
                EntityManager.SetComponentData(end.m_Segment, ends);
            }
            return true;
        }

        /// <summary>A junction that still exists and that the group belongs to, or Entity.Null.</summary>
        private Entity FindJunction(List<LostEnd> group)
        {
            var taken = new HashSet<Entity>(group.Select(OtherJunction));
            // GeometrySystem reads the geometry of both junctions of such a road unchecked.
            bool geometry = group.Exists(e => EntityManager.HasComponent<EdgeGeometry>(e.m_Segment));
            bool Usable(Entity junction) => !EntityManager.IsLostNode(junction) && !taken.Contains(junction)
                && (!geometry || EntityManager.HasComponent<NodeGeometry>(junction));
            foreach (LostEnd end in group)
            {
                foreach (Entity junction in m_Networks.Select((n, i) => n.JunctionOf(end.m_FlowNodes[i])).Prepend(end.m_LaneJunction))
                {
                    if (Usable(junction))
                        return junction;
                }
            }
            return Entity.Null;
        }

        /// <summary>
        /// A new junction the way GenerateNodesSystem makes one, placed where the segments
        /// end, or Entity.Null when there is no model for it.
        /// </summary>
        private Entity CreateJunction(List<LostEnd> group)
        {
            if (!FindModel(group, out EntityArchetype archetype, out Entity prefab))
                return Entity.Null;
            LostEnd main = group.Find(e => e.m_Prefab == prefab) ?? group[0];

            Entity junction = EntityManager.CreateEntity(archetype);
            // Not a junction the player just placed, and nothing copied from another one.
            EntityManager.RemoveComponent(junction, new ComponentTypeSet(new[]
            {
                ComponentType.ReadWrite<Created>(), ComponentType.ReadWrite<Updated>(),
                ComponentType.ReadWrite<Owner>(), ComponentType.ReadWrite<Elevation>(),
                ComponentType.ReadWrite<Game.Net.OutsideConnection>(), ComponentType.ReadWrite<Native>(),
                ComponentType.ReadWrite<Game.Buildings.ServiceUpgrade>(), ComponentType.ReadWrite<Orphan>(), ComponentType.ReadWrite<LocalConnect>(),
                ComponentType.ReadWrite<ElectricityNodeConnection>(), ComponentType.ReadWrite<WaterPipeNodeConnection>(),
                ComponentType.ReadWrite<ElectricityValveConnection>(), ComponentType.ReadWrite<WaterPipeValveConnection>()
            }));
            float3 position = float3.zero;
            foreach (LostEnd end in group)
                position += end.m_Position / group.Count;
            EntityManager.SetComponentData(junction, new Node { m_Position = position, m_Rotation = NetUtils.GetNodeRotation(main.m_Tangent) });
            EntityManager.SetComponentData(junction, new PrefabRef(prefab));
            EntityManager.SyncLocalConnect(junction, prefab);
            // UpdateGroupSystem spreads new entities over the 16 simulation groups, but only
            // Created ones; without this every restored junction would be in the first.
            if (EntityManager.HasComponent<UpdateFrame>(junction) && EntityManager.HasComponent<UpdateFrame>(main.m_Segment))
                EntityManager.SetSharedComponent(junction, EntityManager.GetSharedComponent<UpdateFrame>(main.m_Segment));
            if (EntityManager.HasComponent<PseudoRandomSeed>(junction))
                EntityManager.SetComponentData(junction, new PseudoRandomSeed((ushort)main.m_Segment.Index));
            if (EntityManager.HasComponent<Game.Tools.EditorContainer>(junction) && EntityManager.TryGetComponent(main.m_Segment, out Game.Tools.EditorContainer container))
                EntityManager.SetComponentData(junction, container);
            float2 elevation = group.Select(ElevationAt).OrderBy(e => math.cmax(math.abs(e))).First();
            if (math.any(math.abs(elevation) > 0.1f))
                EntityManager.AddComponentData(junction, new Elevation(elevation));
            // A building's own road or path: its junctions belong to the building too.
            if (EntityManager.TryGetComponent(main.m_Segment, out Owner owner) && EntityManager.IsLive(owner.m_Owner))
                EntityManager.AddComponentData(junction, owner);
            else
                m_ToMeasure.Add(junction);
            if (group.TrueForAll(e => EntityManager.HasComponent<Native>(e.m_Segment)))
                EntityManager.AddComponent<Native>(junction);
            // The same test as GenerateNodesSystem.cs:1396.
            UnityEngine.Bounds map = m_TerrainSystem.GetTerrainBounds();
            if (math.any(math.abs(position.xz - ((float3)map.center).xz) > ((float3)map.extents).xz - 0.1f))
                EntityManager.AddComponent<Game.Net.OutsideConnection>(junction);
            return junction;
        }

        /// <summary>
        /// An estimate of the height above ground at the lost end, until it can be measured in
        /// the running game (<see cref="MeasureElevation"/>). A segment stores the one at its
        /// middle, so the slope is carried on from the other junction. The lowest of the group is used: a
        /// value too high would turn a street next to a ramp into a bridge.
        /// </summary>
        private float2 ElevationAt(LostEnd end)
        {
            if (!EntityManager.TryGetComponent(end.m_Segment, out Elevation middle))
                return float2.zero;
            Entity other = OtherJunction(end);
            if (EntityManager.IsLostNode(other))
                return middle.m_Elevation;
            EntityManager.TryGetComponent(other, out Elevation far);
            return 2f * middle.m_Elevation - far.m_Elevation;
        }

        /// <summary>
        /// The archetype for a new junction and the road type it goes with: the group's road
        /// type with the highest node priority, like the game picks it. A missing road type
        /// has no archetype (it is not saved), so then the junction at a segment's other end,
        /// any of the same road type, or at last any healthy one like it is the model: a road
        /// left without a junction can crash the load. For roads with geometry the model must
        /// have it too: GeometrySystem reads it from both ends unchecked.
        /// </summary>
        private bool FindModel(List<LostEnd> group, out EntityArchetype archetype, out Entity prefab)
        {
            bool geometry = group.Exists(e => EntityManager.HasComponent<EdgeGeometry>(e.m_Segment));
            archetype = default;
            prefab = Entity.Null;
            float best = float.NegativeInfinity;
            foreach (LostEnd end in group)
            {
                if (!EntityManager.TryGetComponent(end.m_Prefab, out NetData data) || !data.m_NodeArchetype.Valid
                    || (geometry && !EntityManager.HasComponent<NetGeometryData>(end.m_Prefab))
                    || (prefab != Entity.Null && data.m_NodePriority <= best))
                    continue;
                best = data.m_NodePriority;
                archetype = data.m_NodeArchetype;
                prefab = end.m_Prefab;
            }
            if (prefab != Entity.Null)
                return true;

            bool road = group.Exists(e => EntityManager.HasComponent<Road>(e.m_Segment));
            foreach (Entity model in group.Select(OtherJunction)
                .Concat(group.Select(e => ModelFor(m_JunctionByPrefab, e.m_Prefab)))
                .Concat(new[] { ModelFor(m_JunctionByKind, (geometry, road)) }))
            {
                if (EntityManager.IsLostNode(model) || (geometry && !HasGeometry(model)))
                    continue;
                prefab = EntityManager.GetComponentData<PrefabRef>(model).m_Prefab;
                // The clean archetype when the model's road type is there: the model itself can
                // carry more, such as a building's power valve.
                archetype = EntityManager.TryGetComponent(prefab, out NetData data) && data.m_NodeArchetype.Valid
                    ? data.m_NodeArchetype : EntityManager.GetChunk(model).Archetype;
                return true;
            }
            return false;
        }

        /// <summary>GeometrySystem reads both from a junction of a road with geometry.</summary>
        private bool HasGeometry(Entity junction) =>
            EntityManager.HasComponent<NodeGeometry>(junction)
            && EntityManager.HasComponent<NetGeometryData>(EntityManager.GetComponentData<PrefabRef>(junction).m_Prefab);

        private Entity ModelFor<T>(Dictionary<T, Entity> models, T key)
        {
            if (m_JunctionByPrefab.Count == 0)
            {
                using var junctions = m_JunctionQuery.ToEntityArray(Allocator.Temp);
                foreach (Entity junction in junctions)
                {
                    Entity prefab = EntityManager.GetComponentData<PrefabRef>(junction).m_Prefab;
                    // One with geometry serves every kind of road.
                    if (!m_JunctionByPrefab.ContainsKey(prefab) || HasGeometry(junction))
                        m_JunctionByPrefab[prefab] = junction;
                    if (EntityManager.TryGetComponent(prefab, out NetData data) && data.m_NodeArchetype.Valid)
                        m_JunctionByKind[(HasGeometry(junction), EntityManager.HasComponent<Road>(junction))] = junction;
                }
            }
            return models.TryGetValue(key, out Entity model) ? model : Entity.Null;
        }

        /// <summary>
        /// Gives the lanes that led across a lost junction to the restored one at the segment
        /// end they name. Cars keep driving on them, and CarNavigationSystem.cs:1206 reads the
        /// SubLane buffer of a lane's owner unchecked. When the junction is rebuilt, LaneSystem
        /// finds them in that buffer and replaces them, as after any road edit. Runs before
        /// SubLaneSystem, which fills the buffer. A lane that names no such end (painted
        /// markings; every car lane names one) has no owner left that could ever remove it,
        /// so it is deleted when the junctions are rebuilt.
        /// </summary>
        private void AdoptLanes(Dictionary<(int, bool), Entity> junctionAt)
        {
            if (junctionAt.Count == 0)
                return;
            Entity Named(PathNode node) =>
                TryGetSegmentEnd(node, out var key) && junctionAt.TryGetValue(key, out Entity j) && EntityManager.HasBuffer<Game.Net.SubLane>(j) ? j : Entity.Null;

            int adopted = 0;
            using var lanes = m_JunctionLaneQuery.ToEntityArray(Allocator.Temp);
            using var paths = m_JunctionLaneQuery.ToComponentDataArray<Lane>(Allocator.Temp);
            using var owners = m_JunctionLaneQuery.ToComponentDataArray<Owner>(Allocator.Temp);
            BufferLookup<Game.Net.SubLane> subLanes = GetBufferLookup<Game.Net.SubLane>(true);
            for (int i = 0; i < lanes.Length; i++)
            {
                if (subLanes.HasBuffer(owners[i].m_Owner))
                    continue;
                Entity junction = Named(paths[i].m_StartNode);
                if (junction == Entity.Null)
                    junction = Named(paths[i].m_EndNode);
                if (junction == Entity.Null)
                {
                    m_StrayLanes.Add(lanes[i]);
                    continue;
                }
                adopted++;
                EntityManager.SetComponentData(lanes[i], new Owner(junction));
            }
            Mod.log.Info($"{adopted} lanes of lost junctions given to the restored ones, {m_StrayLanes.Count} without a junction (markings) will be painted anew");
        }

        /// <summary>
        /// Attaches a restored junction again to the road it sat along (a side path or driveway
        /// that meets a road between its ends). The road's ConnectedNode entry still has the
        /// position, but names a junction that is gone, and ConnectedEdgeSystem is about to drop
        /// it. The proof is a lane owned by the road that leads to the side road's end: LaneSystem
        /// makes those for attached junctions only. When a road lost several and it is not clear
        /// which is which, none is attached. Returns the roads that got theirs back.
        /// </summary>
        private List<Entity> AttachJunctions(Dictionary<(int, bool), Entity> junctionAt)
        {
            var attached = new List<Entity>();
            var lostAlong = new Dictionary<Entity, int>();
            using var segments = m_SegmentQuery.ToEntityArray(Allocator.Temp);
            foreach (Entity segment in segments)
            {
                if (!EntityManager.TryGetBuffer(segment, true, out DynamicBuffer<ConnectedNode> nodes))
                    continue;
                int count = 0;
                foreach (ConnectedNode node in nodes)
                    count += EntityManager.IsLostNode(node.m_Node) ? 1 : 0;
                if (count > 0)
                    lostAlong[segment] = count;
            }
            if (lostAlong.Count == 0)
                return attached;

            var proven = lostAlong.Keys.ToDictionary(s => s, s => new HashSet<Entity>());
            using (var paths = m_LaneQuery.ToComponentDataArray<Lane>(Allocator.Temp))
            using (var owners = m_LaneQuery.ToComponentDataArray<Owner>(Allocator.Temp))
            {
                for (int i = 0; i < paths.Length; i++)
                {
                    Entity road = owners[i].m_Owner;
                    if (!proven.TryGetValue(road, out HashSet<Entity> junctions))
                        continue;
                    foreach (PathNode node in new[] { paths[i].m_StartNode, paths[i].m_EndNode })
                    {
                        if (TryGetSegmentEnd(node, out var key) && key.segment != road.Index && junctionAt.TryGetValue(key, out Entity junction))
                            junctions.Add(junction);
                    }
                }
            }
            foreach (var (road, count) in lostAlong.Select(p => (p.Key, p.Value)))
            {
                Edge ends = EntityManager.GetComponentData<Edge>(road);
                HashSet<Entity> junctions = proven[road];
                junctions.Remove(ends.m_Start);
                junctions.Remove(ends.m_End);
                if (count != 1 || junctions.Count != 1)
                {
                    Mod.log.Warn($"Segment {road.Index} lost {count} side connections along it, {junctions.Count} restored junctions could be theirs: not attached, connect them again in the game");
                    continue;
                }
                Entity junction = junctions.First();
                // GenerateEdgesSystem.cs:215 reads it from the road type of every junction with the tag.
                if (!EntityManager.HasComponent<LocalConnectData>(EntityManager.GetComponentData<PrefabRef>(junction).m_Prefab))
                {
                    Mod.log.Warn($"Junction {junction.Index} cannot be attached along segment {road.Index}: its road type does not attach to roads");
                    continue;
                }
                DynamicBuffer<ConnectedNode> nodes = EntityManager.GetBuffer<ConnectedNode>(road);
                for (int i = 0; i < nodes.Length; i++)
                {
                    if (EntityManager.IsLostNode(nodes[i].m_Node))
                        nodes[i] = new ConnectedNode(junction, nodes[i].m_CurvePosition);
                }
                // Also for road types that have it on some junctions only (ExplicitNodes).
                EntityManager.AddComponent<LocalConnect>(junction);
                attached.Add(road);
                Mod.log.Warn($"Junction {junction.Index} attached again along segment {road.Index}");
            }
            return attached;
        }

        private static string Describe(List<LostEnd> group) =>
            string.Join(", ", group.Select(e => $"the {(e.m_AtEnd ? "end" : "start")} of segment {e.m_Segment.Index}"));
    }
}
