using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Colossal.Entities;
using Colossal.Serialization.Entities;
using Game.Areas;
using Game.Buildings;
using Game.City;
using Game.Common;
using Game.Companies;
using Game.Net;
using Game.Objects;
using Game.Policies;
using Game.Prefabs;
using Game.Routes;
using Game.Simulation;
using Game.Tools;
using Game.Triggers;
using Unity.Collections;
using Unity.Entities;

namespace CrashRepair
{
    /// <summary>
    /// References to missing prefabs that live outside PrefabRef. The game follows
    /// these when it saves (PrimaryPrefabReferencesSystem), so any of them keeps the
    /// removed asset pack listed as required content and the load menu keeps asking
    /// to subscribe to it. Scans always; each kind is fixed when its repair option is
    /// on, where possible the way the game itself cleans the same data. This class
    /// owns the catalogue of reference kinds, and the prefab-to-prefab link walk that
    /// tells which placeholders are held by data nobody here knows about.
    /// </summary>
    internal sealed class SecondaryReferences
    {
        public struct Row
        {
            public string m_Kind;
            public Entity m_Holder;
            public Entity m_Prefab;
            public string m_Action;
            public Outcome m_Outcome;
        }

        private const string kNotFixable = "missing";
        private const string kFound = "found";

        // Kind names: the row label in the status and CSV, and the name a failed scan reports under.
        private const string kMapRequirement = "map requirement";
        private const string kTransportUsage = "station statistic";
        private const string kWeatherEffect = "weather effect";
        private const string kTransitVehicle = "transit line vehicle";
        private const string kStreetTrees = "street trees";
        private const string kCompanyBrand = "company brand";
        private const string kLevelUp = "building level-up";
        private const string kPolicy = "policy";
        private const string kServiceBudget = "service budget";
        private const string kChirp = "chirp";

        private readonly EntityManager m_EntityManager;
        private readonly SystemBase m_System;
        private readonly PrefabSystem m_PrefabSystem;
        private readonly CityConfigurationSystem m_CityConfiguration;
        private readonly ZoneBuiltRequirementSystem m_ZoneBuiltRequirement;
        private readonly ClimateSystem m_Climate;
        private readonly PlanetarySystem m_Planetary;
        private readonly TransportUsageTrackSystem m_TransportUsage;
        private readonly EntityArchetype m_RentEventArchetype;
        private readonly EntityQuery m_VehicleModelQuery;
        private readonly EntityQuery m_CompanyQuery;
        private readonly EntityQuery m_UnderConstructionQuery;
        private readonly EntityQuery m_PolicyQuery;
        private readonly EntityQuery m_DistrictRoadQuery;
        private readonly EntityQuery m_ServiceBudgetQuery;
        private readonly EntityQuery m_ChirpQuery;
        private readonly EntityQuery m_SubReplacementQuery;
        private readonly EntityQuery m_PlaceholderQuery;
        // Shared with the PrefabRef scan; the owner clears it per run.
        private readonly PrefabVerdicts m_Verdicts;

        /// <summary>Every reference found, in scan order.</summary>
        public readonly List<Row> rows = new List<Row>();

        /// <summary>
        /// Some found references are left that can crash the game: missing street trees
        /// are spawned again as broken objects every time their road is rebuilt, and a
        /// pending level-up turns its building into a broken one.
        /// </summary>
        public bool pendingCrashRisk => rows.Any(r => r.m_Outcome == Outcome.Pending && (r.m_Kind == kStreetTrees || r.m_Kind == kLevelUp));
        /// <summary>Kinds whose scan threw; the rest of the pass still ran.</summary>
        public readonly List<string> failedKinds = new List<string>();
        /// <summary>Holders the last run changed that need Updated (street-tree edges, policy holders).</summary>
        public readonly List<Entity> toUpdate = new List<Entity>();
        /// <summary>Lanes whose district rules the last run changed; pathfinding has to read them again (PathfindUpdated).</summary>
        public readonly List<Entity> toRefresh = new List<Entity>();
        /// <summary>Entities the last run wants deleted (chirps); the caller queues them with its own deletions.</summary>
        public readonly List<Entity> toDelete = new List<Entity>();

        public SecondaryReferences(SystemBase system, PrefabSystem prefabSystem, CityConfigurationSystem cityConfiguration,
            PrefabVerdicts verdicts)
        {
            m_System = system;
            World world = system.World;
            m_EntityManager = world.EntityManager;
            m_PrefabSystem = prefabSystem;
            m_CityConfiguration = cityConfiguration;
            m_Verdicts = verdicts;
            m_ZoneBuiltRequirement = world.GetOrCreateSystemManaged<ZoneBuiltRequirementSystem>();
            m_Climate = world.GetOrCreateSystemManaged<ClimateSystem>();
            m_Planetary = world.GetOrCreateSystemManaged<PlanetarySystem>();
            m_TransportUsage = world.GetOrCreateSystemManaged<TransportUsageTrackSystem>();
            m_RentEventArchetype = m_EntityManager.CreateArchetype(
                ComponentType.ReadWrite<Event>(), ComponentType.ReadWrite<RentersUpdated>());

            m_VehicleModelQuery = Live(ComponentType.ReadOnly<VehicleModel>());
            m_CompanyQuery = Live(ComponentType.ReadOnly<CompanyData>());
            m_UnderConstructionQuery = Live(ComponentType.ReadOnly<UnderConstruction>(),
                ComponentType.ReadOnly<Building>(), ComponentType.Exclude<Destroyed>());
            m_PolicyQuery = Live(ComponentType.ReadOnly<Policy>());
            m_DistrictRoadQuery = Live(ComponentType.ReadOnly<BorderDistrict>(), ComponentType.ReadOnly<Game.Net.SubLane>());
            m_ServiceBudgetQuery = Live(ComponentType.ReadOnly<ServiceBudgetData>());
            m_ChirpQuery = Live(ComponentType.ReadOnly<Game.Triggers.Chirp>());
            m_SubReplacementQuery = Live(ComponentType.ReadOnly<SubReplacement>());
            // Placeholders are the prefabs whose PrefabData is disabled; WithDisabled
            // lets ECS skip every chunk without one instead of walking the catalogue.
            using var builder = new EntityQueryBuilder(Allocator.Temp);
            m_PlaceholderQuery = builder
                .WithAll<LoadedIndex>()
                .WithDisabled<PrefabData>()
                .Build(m_EntityManager);
        }

        private EntityQuery Live(params ComponentType[] all) =>
            m_EntityManager.CreateEntityQuery(all.Concat(new[] { ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>() }).ToArray());

        /// <summary>
        /// Runs every scan and repairs the kinds <paramref name="options"/> allow. A
        /// road's missing street trees keep spawning broken entities (a crash risk); a
        /// transit line's missing vehicle model only keeps the pack in the save's
        /// requirements (vehicle selection skips placeholders); a missing weather effect
        /// throws in ClimateSystem on every load; the map's requirement list and the
        /// per-station-type transport statistics are metadata only; brands, level-ups,
        /// policies, budgets and chirps touch live simulation data; a missing city theme
        /// or climate is only reported.
        /// The prefab verdict cache is shared with the PrefabRef scan (filled here for
        /// prefabs it did not see). <paramref name="rebuilt"/> tells the entities this
        /// run will mark Updated: their street trees are reset whatever the option
        /// says, because a rebuilt edge would spawn the missing trees again at once.
        /// Entities to mark Updated or Deleted are collected in <see cref="toUpdate"/> and
        /// <see cref="toDelete"/> for the caller, which tags them (or not: nothing is
        /// rebuilt while something broken stays). The caller must have completed all
        /// jobs: buffers are written directly.
        /// </summary>
        public void Run(RepairOptions options, System.Func<Entity, bool> rebuilt)
        {
            rows.Clear();
            failedKinds.Clear();
            toUpdate.Clear();
            toRefresh.Clear();
            toDelete.Clear();

            // One pass per kind: fixes when its option is on.
            void Pass(string kind, RepairOption option, System.Action<bool> pass) =>
                Guarded(kind, () => pass(options.Has(option)));

            Pass(kMapRequirement, RepairOption.MapRequirements, RequiredContent);
            Pass(kTransportUsage, RepairOption.TransportStatistics, TransportUsage);
            Pass(kWeatherEffect, RepairOption.WeatherEffects, WeatherEffects);
            Pass(kTransitVehicle, RepairOption.TransitVehicles, VehicleModels);
            Pass(kStreetTrees, RepairOption.StreetTrees, fix => SubReplacements(edge => fix || rebuilt(edge)));
            Pass(kCompanyBrand, RepairOption.CompanyBrands, CompanyBrands);
            Pass(kLevelUp, RepairOption.LevelUps, UnderConstructions);
            Pass(kPolicy, RepairOption.Policies, Policies);
            Pass(kServiceBudget, RepairOption.ServiceBudgets, fix => PruneBuffers<ServiceBudgetData>(
                m_ServiceBudgetQuery, (kServiceBudget, "removed"), s => s.m_Service, _ => fix));
            Pass(kChirp, RepairOption.Chirps, Chirps);
            // Report only: no safe repair (the game reverts a missing climate itself at load).
            Guarded("city theme/climate", SystemReferences);
        }

        public enum Outcome
        {
            /// <summary>Rows this run repaired.</summary>
            Repaired,
            /// <summary>Rows found but left alone (a scan, or the kind's option is off).</summary>
            Pending,
            /// <summary>Rows nothing here can repair.</summary>
            NotFixable
        }

        /// <summary>Status text for one outcome, or for every row plus the failed kinds when <paramref name="only"/> is null, e.g. "street trees reset ×13, company brand found ×2".</summary>
        public string Summary(Outcome? only = null)
        {
            var parts = rows
                .Where(r => only == null || r.m_Outcome == only)
                .GroupBy(r => r.m_Kind + " " + r.m_Action)
                .Select(g => $"{g.Key} ×{g.Count()}")
                .ToList();
            if (only == null)
            {
                foreach (string kind in failedKinds)
                    parts.Add($"{kind}: FAILED (see log)");
            }
            return string.Join(", ", parts);
        }

        // What a policy does is saved with its holder (District.m_OptionMask, the modifier
        // buffers) and computed again only when a policy is switched, so it would outlive
        // the removed entry. The city is the exception: CityModifierUpdateSystem recomputes
        // it all the time.
        private void Policies(bool fix)
        {
            List<Entity> holders = PruneBuffers<Policy>(m_PolicyQuery, (kPolicy, "removed"), p => p.m_Policy, _ => fix);
            holders.RemoveAll(h => m_EntityManager.HasComponent<Game.City.City>(h));
            if (holders.Count == 0)
                return;
            RefreshPolicyEffects(holders);
            CollectDistrictLanes(new HashSet<Entity>(holders.Where(h => m_EntityManager.HasComponent<District>(h))));
            toUpdate.AddRange(holders);
        }

        /// <summary>
        /// Recomputes the holders' options and modifiers from the policies that remain, with the
        /// game's own code (Game.Policies.ModifiedSystem.RefreshEffects).
        /// </summary>
        private void RefreshPolicyEffects(List<Entity> holders)
        {
            var districts = new DistrictModifierInitializeSystem.DistrictModifierRefreshData(m_System);
            var buildings = new BuildingModifierInitializeSystem.BuildingModifierRefreshData(m_System);
            var routes = new RouteModifierInitializeSystem.RouteModifierRefreshData(m_System);
            foreach (Entity holder in holders)
            {
                DynamicBuffer<Policy> policies = m_EntityManager.GetBuffer<Policy>(holder);
                if (m_EntityManager.TryGetComponent(holder, out District district))
                {
                    districts.RefreshOptions(ref district.m_OptionMask, policies);
                    m_EntityManager.SetComponentData(holder, district);
                }
                if (m_EntityManager.TryGetComponent(holder, out OverlayDistrict overlay))
                {
                    districts.RefreshOptions(ref overlay.m_OptionMask, policies);
                    m_EntityManager.SetComponentData(holder, overlay);
                }
                if (m_EntityManager.TryGetBuffer(holder, false, out DynamicBuffer<DistrictModifier> districtModifiers))
                    districts.RefreshDistrictModifiers(districtModifiers, policies);
                if (m_EntityManager.TryGetComponent(holder, out Building building))
                {
                    buildings.RefreshBuildingOptions(ref building, policies);
                    m_EntityManager.SetComponentData(holder, building);
                }
                if (m_EntityManager.TryGetBuffer(holder, false, out DynamicBuffer<BuildingModifier> buildingModifiers))
                    buildings.RefreshBuildingModifiers(buildingModifiers, policies);
                if (m_EntityManager.TryGetComponent(holder, out Route route))
                {
                    routes.RefreshRouteOptions(ref route, policies);
                    m_EntityManager.SetComponentData(holder, route);
                }
                if (m_EntityManager.TryGetBuffer(holder, false, out DynamicBuffer<RouteModifier> routeModifiers))
                    routes.RefreshRouteModifiers(routeModifiers, policies);
            }
        }

        /// <summary>
        /// Collects the lanes that follow the traffic, speed and parking rules of these districts,
        /// as LanePoliciesSystem does when a policy is switched. The parking rules of a single
        /// building or a leisure district are read again the next time the city loads. A lane
        /// whose asset lacks the data is left out: LaneDataSystem and ParkingLaneDataSystem read
        /// it unchecked.
        /// </summary>
        private void CollectDistrictLanes(HashSet<Entity> districts)
        {
            if (districts.Count == 0)
                return;
            using var roads = m_DistrictRoadQuery.ToEntityArray(Allocator.Temp);
            foreach (Entity road in roads)
            {
                BorderDistrict border = m_EntityManager.GetComponentData<BorderDistrict>(road);
                if (!districts.Contains(border.m_Left) && !districts.Contains(border.m_Right))
                    continue;
                foreach (Game.Net.SubLane lane in m_EntityManager.GetBuffer<Game.Net.SubLane>(road, true))
                {
                    Entity entity = lane.m_SubLane;
                    bool car = m_EntityManager.HasComponent<Game.Net.CarLane>(entity), parking = m_EntityManager.HasComponent<Game.Net.ParkingLane>(entity),
                        walking = m_EntityManager.HasComponent<Game.Net.PedestrianLane>(entity);
                    if ((!car && !parking && !walking) || !m_EntityManager.TryGetComponent(entity, out PrefabRef prefab) || IsMissing(prefab.m_Prefab))
                        continue;
                    if ((!car || m_EntityManager.HasComponent<CarLaneData>(prefab.m_Prefab))
                        && (!parking || m_EntityManager.HasComponent<ParkingLaneData>(prefab.m_Prefab)))
                        toRefresh.Add(entity);
                }
            }
        }

        /// <summary>
        /// Placeholders that neither the PrefabRef scan nor this one reached. A
        /// placeholder reaches the next save only if something references it, so these are
        /// held by data this mod does not know (another mod's components, or an
        /// unhandled vanilla field). Content prefabs ("Mod:&lt;id&gt;") are reached
        /// through the placeholders that require them, never directly.
        /// </summary>
        public List<Entity> Unhandled()
        {
            // Everything reachable through LinkedPrefabs from a placeholder we know
            // about is accounted for.
            List<Entity> pending = m_Verdicts.MissingPrefabs();
            var known = new HashSet<Entity>(pending);
            while (pending.Count > 0)
            {
                Entity prefab = pending[pending.Count - 1];
                pending.RemoveAt(pending.Count - 1);
                foreach (Entity linked in LinkedPrefabs(prefab))
                {
                    if (linked != Entity.Null && known.Add(linked))
                        pending.Add(linked);
                }
            }

            return Placeholders().Where(p => !known.Contains(p)).ToList();
        }

        /// <summary>Every placeholder the game made for an asset it could not find while loading this city.</summary>
        public List<Entity> Placeholders()
        {
            using var candidates = m_PlaceholderQuery.ToEntityArray(Allocator.Temp);
            return candidates.ToArray().Where(IsMissing).ToList();
        }

        /// <summary>
        /// The serialized prefab-to-prefab links a placeholder keeps and the game follows
        /// on save (SecondaryPrefabReferencesSystem): a building's zone, a service object's
        /// service, the pathfind prefab of a lane or a line, and the content prefab of the mod.
        /// </summary>
        private IEnumerable<Entity> LinkedPrefabs(Entity prefab)
        {
            if (m_EntityManager.TryGetComponent(prefab, out ModPrerequisiteData mod))
                yield return mod.m_ContentPrerequisite;
            if (m_EntityManager.TryGetComponent(prefab, out ContentPrerequisiteData content))
                yield return content.m_ContentPrerequisite;
            if (m_EntityManager.TryGetComponent(prefab, out SpawnableBuildingData spawnable))
                yield return spawnable.m_ZonePrefab;
            if (m_EntityManager.TryGetComponent(prefab, out PlaceholderBuildingData placeholder))
                yield return placeholder.m_ZonePrefab;
            if (m_EntityManager.TryGetComponent(prefab, out ServiceObjectData service))
                yield return service.m_Service;
            if (m_EntityManager.TryGetComponent(prefab, out NetLaneData lane))
                yield return lane.m_PathfindPrefab;
            if (m_EntityManager.TryGetComponent(prefab, out TransportLineData line))
                yield return line.m_PathfindPrefab;
        }

        private void Guarded(string kind, System.Action scan)
        {
            if (!Guard.Run($"Secondary reference scan '{kind}'", scan))
                failedKinds.Add(kind);
        }

        private bool IsMissing(Entity prefab) => m_Verdicts.IsMissing(prefab);

        /// <summary>Records a reference: repaired with <paramref name="fixedAction"/> when <paramref name="fix"/>, else pending.</summary>
        private void Add(string kind, Entity holder, Entity prefab, bool fix, string fixedAction)
        {
            rows.Add(new Row
            {
                m_Kind = kind, m_Holder = holder, m_Prefab = prefab,
                m_Action = fix ? fixedAction : kFound,
                m_Outcome = fix ? Outcome.Repaired : Outcome.Pending
            });
        }

        private void AddNotFixable(string kind, Entity prefab)
        {
            rows.Add(new Row { m_Kind = kind, m_Prefab = prefab, m_Action = kNotFixable, m_Outcome = Outcome.NotFixable });
        }

        /// <summary>
        /// Reports every buffer element whose prefab is missing and removes it from the
        /// holders for which <paramref name="fixHolder"/> is true. <paramref name="label"/>
        /// is the row kind and the action word used when fixing; <paramref name="prefabOf"/>
        /// reads the prefab of an element. Returns the holders that lost an element.
        /// </summary>
        private List<Entity> PruneBuffers<T>(EntityQuery holders, (string kind, string fixWord) label,
            System.Func<T, Entity> prefabOf, System.Func<Entity, bool> fixHolder, System.Func<Entity, Entity, bool> isBroken = null) where T : unmanaged, IBufferElementData
        {
            isBroken ??= (_, prefab) => IsMissing(prefab);
            var changed = new List<Entity>();
            using var entities = holders.ToEntityArray(Allocator.Temp);
            foreach (Entity holder in entities)
            {
                DynamicBuffer<T> buffer = m_EntityManager.GetBuffer<T>(holder);
                bool fix = fixHolder(holder);
                bool any = false;
                for (int i = buffer.Length - 1; i >= 0; i--)
                {
                    Entity prefab = prefabOf(buffer[i]);
                    if (!isBroken(holder, prefab))
                        continue;
                    Add(label.kind, holder, prefab, fix, label.fixWord);
                    if (!fix)
                        continue;
                    buffer.RemoveAt(i);
                    any = true;
                }
                if (any)
                    changed.Add(holder);
            }
            return changed;
        }

        // The map's "Requirements" list from the editor is saved with the city and
        // re-marked as referenced on every save; nothing in the game ever prunes it.
        private void RequiredContent(bool fix)
        {
            ref NativeList<Entity> list = ref m_CityConfiguration.requiredContent;
            for (int i = list.Length - 1; i >= 0; i--)
            {
                if (!IsMissing(list[i]))
                    continue;
                Add(kMapRequirement, Entity.Null, list[i], fix, "removed");
                if (fix)
                    list.RemoveAt(i);
            }
        }

        // Mirrors SelectVehiclesSection.DeselectVehicleModel: Entity.Null means
        // "no specific model", an element with both fields null is dropped.
        private void VehicleModels(bool fix)
        {
            using var holders = m_VehicleModelQuery.ToEntityArray(Allocator.Temp);
            foreach (Entity holder in holders)
            {
                DynamicBuffer<VehicleModel> buffer = m_EntityManager.GetBuffer<VehicleModel>(holder);
                for (int i = buffer.Length - 1; i >= 0; i--)
                {
                    VehicleModel model = buffer[i];
                    // Bitwise on purpose: both fields must be checked and reported.
                    bool changed = ClearIfMissing(holder, ref model.m_PrimaryPrefab, fix)
                        | ClearIfMissing(holder, ref model.m_SecondaryPrefab, fix);
                    if (!changed || !fix)
                        continue;
                    if (model.m_PrimaryPrefab == Entity.Null && model.m_SecondaryPrefab == Entity.Null)
                        buffer.RemoveAtSwapBack(i);
                    else
                        buffer[i] = model;
                }
            }
        }

        private bool ClearIfMissing(Entity holder, ref Entity field, bool fix)
        {
            if (!IsMissing(field))
                return false;
            Add(kTransitVehicle, holder, field, fix, "set to random");
            field = Entity.Null;
            return true;
        }

        // A null brand makes NameSystem print "brand is null!", so re-pick one the way
        // CompanyInitializeSystem does: at random from the company prefab's brand list.
        // Signage colours refresh through the same RentersUpdated event the game uses.
        // Without a live brand to pick, the brand is cleared.
        private void CompanyBrands(bool fix)
        {
            using var companies = m_CompanyQuery.ToEntityArray(Allocator.Temp);
            foreach (Entity company in companies)
            {
                CompanyData data = m_EntityManager.GetComponentData<CompanyData>(company);
                if (!IsMissing(data.m_Brand))
                    continue;
                if (!fix)
                {
                    Add(kCompanyBrand, company, data.m_Brand, false, null);
                    continue;
                }
                Entity oldBrand = data.m_Brand;
                data.m_Brand = PickBrand(company, ref data);
                Add(kCompanyBrand, company, oldBrand, true, data.m_Brand != Entity.Null ? "replaced" : "removed");
                m_EntityManager.SetComponentData(company, data);
                if (m_EntityManager.TryGetComponent(company, out PropertyRenter renter) && m_EntityManager.IsLive(renter.m_Property))
                {
                    Entity e = m_EntityManager.CreateEntity(m_RentEventArchetype);
                    m_EntityManager.SetComponentData(e, new RentersUpdated(renter.m_Property));
                }
            }
        }

        private Entity PickBrand(Entity company, ref CompanyData data)
        {
            if (!m_EntityManager.TryGetComponent(company, out PrefabRef prefabRef)
                || !m_EntityManager.HasBuffer<CompanyBrandElement>(prefabRef.m_Prefab))
                return Entity.Null;
            var candidates = new List<Entity>();
            foreach (CompanyBrandElement element in m_EntityManager.GetBuffer<CompanyBrandElement>(prefabRef.m_Prefab, true))
            {
                if (m_EntityManager.IsLive(element.m_Brand) && !IsMissing(element.m_Brand))
                    candidates.Add(element.m_Brand);
            }
            return candidates.Count == 0 ? Entity.Null : candidates[data.m_RandomSeed.NextInt(candidates.Count)];
        }

        // A level-up into a building prefab that is missing, has no zone or is not an object
        // at all: BuildingConstructionSystem makes it the building's prefab without a check,
        // so a repaired city would get a new broken building. A live target equal to the
        // current prefab is an initial construction, judged by the instance scan. m_NewPrefab must never be set to
        // Entity.Null (that means "initial construction"); the component is removed
        // instead and the zone level statistics are rebuilt later (see
        // RebuildZoneStatistics). Enqueuing the inverse ZoneBuiltLevelUpdate would be
        // wrong for a level-up loaded from the save: its increment was never applied
        // in this session, so the rollback would subtract twice.
        private void UnderConstructions(bool fix)
        {
            using var buildings = m_UnderConstructionQuery.ToEntityArray(Allocator.Temp);
            foreach (Entity building in buildings)
            {
                UnderConstruction construction = m_EntityManager.GetComponentData<UnderConstruction>(building);
                Entity target = construction.m_NewPrefab;
                if (target == Entity.Null || !IsBrokenLevelUp(building, target))
                    continue;
                Add(kLevelUp, building, target, fix, "cancelled");
                if (!fix)
                    continue;
                m_EntityManager.RemoveComponent<UnderConstruction>(building);
                zoneStatisticsDirty = true;
            }
        }

        private bool IsBrokenLevelUp(Entity building, Entity target)
        {
            if (IsMissing(target))
                return true;
            if (m_EntityManager.TryGetComponent(building, out PrefabRef current) && current.m_Prefab == target)
                return false;
            return m_Verdicts.Get(target) == PrefabVerdicts.Verdict.Zoneless
                || IsNotAnObject(building, target);
        }

        /// <summary>A missing asset, or one of the wrong kind; Entity.Null is neither.</summary>
        private bool IsNotAnObject(Entity holder, Entity prefab) =>
            m_Verdicts.IsBroken(holder, prefab, PrefabVerdicts.Kind.Object, out _);

        /// <summary>True after a level-up was cancelled; <see cref="RebuildZoneStatistics"/> clears it.</summary>
        public bool zoneStatisticsDirty { get; private set; }

        /// <summary>
        /// Asks ZoneBuiltRequirementSystem for the same full pass over all buildings
        /// it does on load (PreDeserialize only completes its own writer, clears the
        /// table and sets the reload flag). Must run on a frame after the repair's
        /// Deleted entities are destroyed: the pass subtracts entities still tagged
        /// Deleted, so running it in the repair frame would undercount.
        /// </summary>
        public void RebuildZoneStatistics()
        {
            if (!zoneStatisticsDirty)
                return;
            m_ZoneBuiltRequirement.PreDeserialize(default(Context));
            zoneStatisticsDirty = false;
        }

        // Deleted chirps are handled by ChirpLinkSystem's own query.
        private void Chirps(bool fix)
        {
            using var chirps = m_ChirpQuery.ToEntityArray(Allocator.Temp);
            foreach (Entity chirp in chirps)
            {
                Entity broken = BrokenChirpReference(chirp);
                if (broken == Entity.Null)
                    continue;
                Add(kChirp, chirp, broken, fix, "removed");
                if (fix)
                    toDelete.Add(chirp);
            }
        }

        // Only references that are prefabs count (a citizen sender is not one), like
        // FixChirpJob.
        private Entity BrokenChirpReference(Entity chirp)
        {
            Entity sender = m_EntityManager.GetComponentData<Game.Triggers.Chirp>(chirp).m_Sender;
            if (MissingPrefabDetector.IsPrefabEntity(m_EntityManager, sender) && IsMissing(sender))
                return sender;
            if (m_EntityManager.TryGetBuffer(chirp, true, out DynamicBuffer<ChirpEntity> links))
            {
                foreach (ChirpEntity link in links)
                {
                    if (MissingPrefabDetector.IsPrefabEntity(m_EntityManager, link.m_Entity) && IsMissing(link.m_Entity))
                        return link.m_Entity;
                }
            }
            return Entity.Null;
        }

        // Trees painted on a road (the only SubReplacement type). With the prefab gone,
        // SecondaryObjectSystem keeps re-spawning broken trees on every edge update.
        // Removing the entry restores the road's default trees; Updated on the edge
        // makes them regrow at once, exactly what the tree tool does (without it they
        // regrow the next time the road is rebuilt).
        private void SubReplacements(System.Func<Entity, bool> fixEdge)
        {
            toUpdate.AddRange(PruneBuffers<SubReplacement>(
                m_SubReplacementQuery, (kStreetTrees, "reset"), r => r.m_Prefab, fixEdge, IsNotAnObject));
        }

        // TransportUsageTrackSystem sums cargo and passengers per building prefab
        // (train, ship and air stations) in a serialized map that nothing ever prunes,
        // and PatchReferences marks every key as a live reference on each save. That
        // alone keeps a removed station pack in the save's requirements. Requirement
        // data is rebuilt from live prefabs each session and an absent key reads as
        // zero progress, so no live unlock is affected by dropping the entry.
        private void TransportUsage(bool fix)
        {
            NativeHashMap<Entity, TransportUsageData> usage =
                m_TransportUsage.GetBuildingPrefabTransportUsageData(out _);
            using var keys = usage.GetKeyArray(Allocator.Temp);
            foreach (Entity key in keys)
            {
                if (!IsMissing(key))
                    continue;
                Add(kTransportUsage, Entity.Null, key, fix, "removed");
                if (fix)
                    usage.Remove(key);
            }
        }

        // The game reverts a missing climate, terrain or water settings prefab to the
        // default at load, but its weather check (AreEffectsInvalid) only catches
        // Entity.Null: a weather effect whose prefab is gone stays in ClimateSystem's
        // current/next lists, throws in ApplyWeatherEffects at load and, until the
        // simulation happens to replace the weather, is marked into every save. The
        // lists are private; the boxed NativeList copies share the native buffer, so
        // clearing them in place works.
        private void WeatherEffects(bool fix)
        {
            if (kCurrentEffectsField == null || kNextEffectsField == null)
                throw new System.MissingFieldException("ClimateSystem weather effect lists not found");
            var current = (NativeList<Entity>)kCurrentEffectsField.GetValue(m_Climate);
            var next = (NativeList<Entity>)kNextEffectsField.GetValue(m_Climate);
            // Bitwise on purpose: both lists must be scanned and reported.
            bool broken = ReportMissingEffects(current, fix) | ReportMissingEffects(next, fix);
            if (!fix || !broken)
                return;
            // Mirror the vanilla recovery for a Null entry: drop both lists and
            // re-roll the weather (the currentClimate setter runs UpdateWeather
            // when both lists are empty).
            current.Clear();
            next.Clear();
            Entity climate = m_Climate.currentClimate;
            if (climate == Entity.Null || IsMissing(climate))
                return;
            m_Climate.currentClimate = climate;
            // The vanilla load-time recovery also syncs the sun geometry after the
            // weather; the broken save threw before reaching those lines, so repeat
            // them here for the current session.
            var climatePrefab = m_PrefabSystem.GetPrefab<Game.Prefabs.Climate.ClimatePrefab>(climate);
            m_Planetary.latitude = climatePrefab.m_Latitude;
            m_Planetary.longitude = climatePrefab.m_Longitude;
            m_Planetary.sunLimit = climatePrefab.sunLimitRadians;
        }

        private static readonly FieldInfo kCurrentEffectsField =
            typeof(ClimateSystem).GetField("m_CurrentWeatherEffects", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo kNextEffectsField =
            typeof(ClimateSystem).GetField("m_NextWeatherEffects", BindingFlags.Instance | BindingFlags.NonPublic);

        private bool ReportMissingEffects(NativeList<Entity> effects, bool fix)
        {
            bool broken = false;
            for (int i = 0; i < effects.Length; i++)
            {
                if (!IsMissing(effects[i]))
                    continue;
                Add(kWeatherEffect, Entity.Null, effects[i], fix, "reset");
                broken = true;
            }
            return broken;
        }

        private void SystemReferences()
        {
            if (IsMissing(m_CityConfiguration.defaultTheme))
                AddNotFixable("city theme", m_CityConfiguration.defaultTheme);
            else if (IsMissing(m_CityConfiguration.loadedDefaultTheme))
                AddNotFixable("city theme", m_CityConfiguration.loadedDefaultTheme);
            if (IsMissing(m_Climate.currentClimate))
                AddNotFixable("climate", m_Climate.currentClimate);
        }
    }
}
