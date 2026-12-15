using System.Collections.Generic;
using Colossal.Entities;
using Game.Net;
using Game.Prefabs;
using Unity.Entities;

namespace CrashRepair
{
    /// <summary>
    /// Per-run cache of what is known about prefab entities: their verdict
    /// (<see cref="Get"/>), the kinds of instance data they carry (<see cref="KindsOf"/>)
    /// and their report name (<see cref="Describe"/>); also decides whether an instance
    /// is broken (<see cref="IsBroken(Entity, Entity, Kind, out Entity)"/>). A save references few unique prefabs across
    /// many instances, so every check in the run asks this cache instead of re-querying.
    /// </summary>
    internal sealed class PrefabVerdicts
    {
        public enum Verdict : byte
        {
            Healthy,
            /// <summary>Gone, or an obsolete placeholder (<see cref="MissingPrefabDetector"/>).</summary>
            Missing,
            /// <summary>
            /// A live building asset saved without a zone (SpawnableBuilding.m_ZoneType
            /// left empty; the game logs "Trying to add null prefab in X/SpawnableBuilding").
            /// Its SpawnableBuildingData.m_ZonePrefab stays Entity.Null, and BuildingUpkeepSystem
            /// and about ten other simulation jobs read ZoneData from it unchecked: a
            /// NullReferenceException without Burst, a native crash with it, as soon as
            /// a placed copy is processed. Zoning never spawns such an asset (it has no
            /// spawn group), so placed copies come from plop tools or an older version
            /// of the asset. Also set when the zone prefab exists but has no ZoneData (its
            /// zone mod is not enabled). Signature buildings are classified the same way;
            /// the repair only reports them.
            /// </summary>
            Zoneless
        }

        /// <summary>
        /// What an instance is, as far as the prefab data its systems read goes. A prefab
        /// carries the data of one or more kinds (<see cref="KindsOf"/>); a placed instance
        /// is one kind, plus <see cref="Geometry"/> for a road piece with geometry,
        /// <see cref="UtilityLane"/> for a utility lane and <see cref="Container"/> for an
        /// editor container, and needs every one of its kinds from its prefab except Container.
        /// </summary>
        [System.Flags]
        public enum Kind : byte
        {
            None = 0,
            Lane = 1,
            Net = 2,
            Area = 4,
            Object = 8,
            Container = 16,
            /// <summary>
            /// NetGeometryData. Only NetGeometryPrefab gives instances EdgeGeometry or
            /// NodeGeometry, and GeometrySystem and LaneSystem read NetGeometryData for them
            /// unchecked; a plain NetPrefab has NetData without it.
            /// </summary>
            Geometry = 32,
            /// <summary>
            /// UtilityLaneData. The UtilityLane prefab component adds it and gives instances
            /// Game.Net.UtilityLane (UtilityLane.cs:46, :51); SecondaryObjectSystem reads it
            /// unchecked for the utility sub-lanes of a rebuilt road (about lines 1600, 1930, 2955).
            /// </summary>
            UtilityLane = 64
        }

        private readonly EntityManager m_EntityManager;
        private readonly PrefabSystem m_PrefabSystem;
        private readonly Dictionary<Entity, Verdict> m_Cache = new Dictionary<Entity, Verdict>();
        private readonly Dictionary<Entity, Kind> m_Kinds = new Dictionary<Entity, Kind>();
        private readonly Dictionary<Entity, string> m_Names = new Dictionary<Entity, string>();

        public PrefabVerdicts(EntityManager entityManager, PrefabSystem prefabSystem)
        {
            m_EntityManager = entityManager;
            m_PrefabSystem = prefabSystem;
        }

        /// <summary>Starts a new run: prefabs can change between runs (packs load, placeholders go).</summary>
        public void Clear()
        {
            m_Cache.Clear();
            m_Kinds.Clear();
            m_Names.Clear();
        }

        /// <summary>The instance kinds whose prefab data this prefab carries (NetLaneData, NetData, AreaData, ObjectData, NetGeometryData, UtilityLaneData).</summary>
        public Kind KindsOf(Entity prefab)
        {
            if (!m_Kinds.TryGetValue(prefab, out Kind kinds))
            {
                if (m_EntityManager.HasComponent<NetLaneData>(prefab))
                    kinds |= Kind.Lane;
                if (m_EntityManager.HasComponent<NetData>(prefab))
                    kinds |= Kind.Net;
                if (m_EntityManager.HasComponent<NetGeometryData>(prefab))
                    kinds |= Kind.Geometry;
                if (m_EntityManager.HasComponent<UtilityLaneData>(prefab))
                    kinds |= Kind.UtilityLane;
                if (m_EntityManager.HasComponent<AreaData>(prefab))
                    kinds |= Kind.Area;
                if (m_EntityManager.HasComponent<ObjectData>(prefab))
                    kinds |= Kind.Object;
                m_Kinds[prefab] = kinds;
            }
            return kinds;
        }

        /// <summary>
        /// The prefab's verdict, classified on first use. Entity.Null classifies as Missing
        /// here; <see cref="IsMissing"/> treats it as "no reference".
        /// </summary>
        public Verdict Get(Entity prefab)
        {
            if (!m_Cache.TryGetValue(prefab, out Verdict verdict))
            {
                verdict = Classify(prefab);
                m_Cache[prefab] = verdict;
            }
            return verdict;
        }

        /// <summary>Entity.Null is "no reference", never a missing one; callers decide what Null means.</summary>
        public bool IsMissing(Entity prefab) => prefab != Entity.Null && Get(prefab) == Verdict.Missing;

        /// <summary>Every missing prefab seen so far this run (a copy: callers may classify more while iterating).</summary>
        public List<Entity> MissingPrefabs()
        {
            var missing = new List<Entity>();
            foreach (KeyValuePair<Entity, Verdict> pair in m_Cache)
            {
                if (pair.Value == Verdict.Missing)
                    missing.Add(pair.Key);
            }
            return missing;
        }

        /// <summary>
        /// A readable id for the reports: "Type:Name" for a placeholder (the asset the
        /// instance came from), the name of a live prefab, the entity itself for
        /// anything that is not a prefab, "(empty container)" for Entity.Null.
        /// </summary>
        public string Describe(Entity prefab)
        {
            if (prefab == Entity.Null)
                return "(empty container)";
            if (!m_Names.TryGetValue(prefab, out string name))
            {
                name = DescribeUncached(prefab);
                m_Names[prefab] = name;
            }
            return name;
        }

        private string DescribeUncached(Entity prefab)
        {
            if (!MissingPrefabDetector.IsPrefabEntity(m_EntityManager, prefab))
                return prefab.ToString();
            // Only a placeholder has an obsolete id (asking for one of a live prefab throws).
            if (IsMissing(prefab))
            {
                try
                {
                    return m_PrefabSystem.GetObsoleteID(prefab).ToString();
                }
                catch (System.Exception)
                {
                    // Falls back to the name below.
                }
            }
            try
            {
                return m_PrefabSystem.GetPrefabName(prefab);
            }
            catch (System.Exception)
            {
                return prefab.ToString();
            }
        }

        /// <summary>What an instance is (lane, utility lane, road piece with or without geometry, area, object, plus container); the same for a whole chunk.</summary>
        public Kind InstanceKind(Entity entity)
        {
            Kind kind = Kind.None;
            if (m_EntityManager.HasComponent<Lane>(entity))
            {
                kind = Kind.Lane;
                if (m_EntityManager.HasComponent<Game.Net.UtilityLane>(entity))
                    kind |= Kind.UtilityLane;
            }
            else if (m_EntityManager.HasComponent<Edge>(entity) || m_EntityManager.HasComponent<Node>(entity))
            {
                kind = Kind.Net;
                if (m_EntityManager.HasComponent<EdgeGeometry>(entity) || m_EntityManager.HasComponent<NodeGeometry>(entity))
                    kind |= Kind.Geometry;
            }
            else if (m_EntityManager.HasComponent<Game.Areas.Area>(entity))
                kind = Kind.Area;
            else if (m_EntityManager.HasComponent<Game.Objects.Object>(entity))
                kind = Kind.Object;
            if (m_EntityManager.HasComponent<Game.Tools.EditorContainer>(entity))
                kind |= Kind.Container;
            return kind;
        }

        /// <summary>
        /// Whether <paramref name="entity"/> is broken; <paramref name="cause"/> is the prefab
        /// responsible (the report's group key, Entity.Null for an empty container). Broken:
        /// <list type="bullet">
        /// <item>its own prefab is missing;</item>
        /// <item>it is an editor container (Extra Assets Importer's net lane decals and the
        /// like: a container edge or node holding one contained prefab) whose contained
        /// prefab is missing or, on a road container, is not a net lane (an empty contained
        /// prefab counts on an edge, not on a node);</item>
        /// <item>its own prefab is live but of the wrong kind (a lane whose prefab has no
        /// NetLaneData, a utility lane without UtilityLaneData, a road piece without NetData,
        /// a road piece with geometry without NetGeometryData, an area without AreaData, an object without ObjectData).</item>
        /// </list>
        /// The wrong kind was seen in a save whose fence net lanes pointed at ExtraLib's UI
        /// category "Fence NetLanes", next to props pointing at road types and decals at
        /// surfaces: a substitution by name that ignores the type (the pattern Asset
        /// Migration Utility logs), though how that save got them is not confirmed. The
        /// systems that rebuild such an instance read the data they expect unchecked
        /// (LaneSystem and Traffic's TrafficLaneSystem read NetLaneData of a container's
        /// prefab), so release builds read garbage: with Burst a native crash as soon as
        /// anything next to it is edited, without Burst an exception that leaves
        /// ModificationBarrier4 replaying the failed command buffer every frame.
        /// </summary>
        public bool IsBroken(Entity entity, Entity prefab, Kind kind, out Entity cause)
        {
            cause = prefab;
            if (IsMissing(prefab))
                return true;
            if ((kind & Kind.Container) != 0
                && m_EntityManager.TryGetComponent(entity, out Game.Tools.EditorContainer container))
            {
                Entity contained = container.m_Prefab;
                // LaneSystem and TrafficLaneSystem build a road container edge's lane from
                // the contained prefab unchecked, so it must be a net lane; an empty one is
                // read too (a node's contained prefab is not read when it is empty).
                bool notLane = (kind & Kind.Net) != 0
                    && (contained == Entity.Null
                        ? m_EntityManager.HasComponent<Edge>(entity)
                        : (KindsOf(contained) & Kind.Lane) == 0);
                if (notLane || IsMissing(contained))
                {
                    cause = contained;
                    return true;
                }
            }
            Kind own = kind & ~Kind.Container;
            return prefab != Entity.Null && own != Kind.None && (KindsOf(prefab) & own) != own;
        }

        /// <summary><see cref="IsBroken(Entity, Entity, Kind, out Entity)"/> for a single entity: reads its PrefabRef and kind; false without a PrefabRef.</summary>
        public bool IsBroken(Entity entity) =>
            m_EntityManager.TryGetComponent(entity, out PrefabRef prefabRef)
            && IsBroken(entity, prefabRef.m_Prefab, InstanceKind(entity), out _);

        private Verdict Classify(Entity prefab)
        {
            if (MissingPrefabDetector.IsMissing(m_EntityManager, m_PrefabSystem, prefab))
                return Verdict.Missing;
            if (m_EntityManager.TryGetComponent(prefab, out SpawnableBuildingData spawnable)
                && (spawnable.m_ZonePrefab == Entity.Null || !m_EntityManager.HasComponent<ZoneData>(spawnable.m_ZonePrefab)))
                return Verdict.Zoneless;
            return Verdict.Healthy;
        }
    }
}
