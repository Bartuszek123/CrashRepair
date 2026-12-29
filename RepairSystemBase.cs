using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game;
using Game.Buildings;
using Game.City;
using Game.Common;
using Game.Modding;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;

namespace CrashRepair
{
    /// <summary>
    /// Shared engine of LoadScanSystem (scan on load) and RepairRunSystem (every repair).
    /// Finds the instances whose prefab is missing or of the wrong kind
    /// (<see cref="PrefabVerdicts.IsBroken(Entity, Entity, PrefabVerdicts.Kind, out Entity)"/>) and the other references to missing assets,
    /// and reports them (log, CSVs in ModsData/CrashRepair/, status lines). A repair runs
    /// in the PreTool phase and tags the broken instances Deleted, so the game cleans
    /// them up exactly like a bulldozed object: SubElementDeleteSystem cascades sub-nets,
    /// lots, routes and vehicles, the *ReferencesSystem family removes owner-side
    /// references, CleanUpSystem destroys the entities at the end of the frame; this
    /// class fills the gaps of that pipeline (route children, vehicle layouts, lane
    /// owners, roads).
    /// Files: this one runs the steps; .Scan sorts the instances and queues the
    /// objects, .Delete tags and cascades, .Net repairs roads,
    /// .PowerGrid restores power links, .Zoneless handles buildings without a zone,
    /// .Links reports lost junctions, vehicle parts and retyped buildings
    /// (each of these words its own status line), .Report writes the log, the CSVs
    /// and the remaining status lines.
    /// </summary>
    public abstract partial class RepairSystemBase : GameSystemBase
    {
        private struct PrefabGroup
        {
            public int m_Count;
            public Entity m_Sample;
        }

        private PrefabSystem m_PrefabSystem;
        private CityConfigurationSystem m_CityConfigurationSystem;
        private SecondaryReferences m_Secondary;
        private PrefabVerdicts m_Verdicts;
        private PackSources m_Packs;
        private protected LostJunctionSystem m_LostJunctions;
        private EntityQuery m_PrefabRefQuery;
        private EntityQuery m_BuildingQuery;
        private EntityQuery m_SpawnablePrefabQuery;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_PrefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            m_CityConfigurationSystem = World.GetOrCreateSystemManaged<CityConfigurationSystem>();
            m_Verdicts = new PrefabVerdicts(EntityManager, m_PrefabSystem);
            m_Packs = new PackSources(EntityManager, m_PrefabSystem, m_Verdicts);
            m_Secondary = new SecondaryReferences(this, m_PrefabSystem, m_CityConfigurationSystem, m_Verdicts);
            // Excludes mirror vanilla PrimaryPrefabReferencesSystem: composition,
            // effect-instance and live-path entities are runtime-derived state
            // whose prefab references the game repairs through other channels;
            // deleting them would damage healthy roads and effects.
            m_PrefabRefQuery = GetEntityQuery(
                ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<NetCompositionData>(),
                ComponentType.Exclude<Game.Effects.EffectInstance>(),
                ComponentType.Exclude<Game.Routes.LivePath>(),
                ComponentType.Exclude<Temp>(),
                ComponentType.Exclude<Deleted>());
            m_BuildingQuery = GetEntityQuery(
                ComponentType.ReadOnly<Building>(),
                ComponentType.Exclude<Temp>(),
                ComponentType.Exclude<Deleted>());
            // Live prefabs only: the default filter skips placeholders (PrefabData disabled).
            m_SpawnablePrefabQuery = GetEntityQuery(
                ComponentType.ReadOnly<SpawnableBuildingData>(),
                ComponentType.ReadOnly<PrefabData>());
            m_LostJunctions = World.GetOrCreateSystemManaged<LostJunctionSystem>();
            CreatePowerGridQuery();
            CreateLinkQueries();
        }

        /// <summary>
        /// Scans all prefab-referencing instances and repairs what
        /// <paramref name="options"/> allow. Returns true when <see cref="FinishRepair"/>
        /// must be called on a later frame (after the deleted entities are gone).
        /// </summary>
        protected bool RunRepair(RepairOptions options)
        {
            Mod.EnsureLogLevel();
            bool finishPending = false;
            if (!Guard.Run("Repair", () => finishPending = RunRepairUnguarded(options)))
            {
                Mod.SetStatus(new[] { StatusLabel.Error("The scan or repair failed. See Logs/CrashRepair.log.") }, options.isScan);
                return false;
            }
            return finishPending;
        }

        /// <summary>Second step of a repair: work that must see the deleted entities gone.</summary>
        protected void FinishRepair()
        {
            Guard.Run("Repair follow-up", () =>
            {
                m_Secondary.RebuildZoneStatistics();
                Mod.log.Info("Zone statistics rebuilt (cancelled level-ups no longer counted)");
            });
        }

        /// <summary>Everything one run collects and queues; the steps share it.</summary>
        private sealed class RunState
        {
            public RunState(RepairOptions options)
            {
                m_Options = options;
            }

            public readonly RepairOptions m_Options;
            public readonly Dictionary<Entity, PrefabGroup> m_Broken = new Dictionary<Entity, PrefabGroup>();
            public readonly Dictionary<Entity, PrefabGroup> m_Zoneless = new Dictionary<Entity, PrefabGroup>();
            public readonly HashSet<Entity> m_DeleteSet = new HashSet<Entity>();
            public readonly List<Entity> m_BrokenEdges = new List<Entity>();
            public readonly HashSet<Entity> m_BrokenNodes = new HashSet<Entity>();
            public readonly HashSet<Entity> m_Updated = new HashSet<Entity>();
            /// <summary>Kept junctions that lose their last road; they become orphans if they are rebuilt.</summary>
            public readonly List<Entity> m_Orphaned = new List<Entity>();
            public NativeList<Entity> m_ToDelete;
            /// <summary>The city has to be loaded again first (<see cref="OpenedTooEarly"/>).</summary>
            public bool m_Reload;
            public int m_Scanned;
            public int m_Occupied;
            public int m_ZonelessSignatures;
            /// <summary>Broken objects and zoneless buildings with sub-nets, kept because deleting them would wake roads next to something broken that stays.</summary>
            public int m_KeptObjects, m_ZonelessKept;
            /// <summary>The zoneless buildings the options allow to delete.</summary>
            public readonly List<Entity> m_ZonelessToDelete = new List<Entity>();
            public int m_RouteChildren, m_LayoutMembers, m_LaneOwners;

            /// <summary>The broken edges and nodes together.</summary>
            public readonly HashSet<Entity> m_BrokenNet = new HashSet<Entity>();

            /// <summary>The broken instances that are not roads (lanes, objects, areas, ...).</summary>
            public readonly HashSet<Entity> m_BrokenObjects = new HashSet<Entity>();

            /// <summary>
            /// Something broken stays in the save (the option is off, or a junction found no
            /// usable road type), so this run marks nothing Updated: a rebuild reads the
            /// prefab data of its neighbours, their lanes and objects unchecked. Set once
            /// the road pass is done.
            /// </summary>
            public bool m_RebuildsBlocked;

            public int netCount => m_BrokenNet.Count;
        }

        /// <summary>One guarded part of a run: a name for the log and its status lines.</summary>
        private struct Step
        {
            public string m_Name;
            public System.Func<IEnumerable<string>> m_Run;

            public Step(string name, System.Func<IEnumerable<string>> run)
            {
                m_Name = name;
                m_Run = run;
            }
        }

        private bool RunRepairUnguarded(RepairOptions options)
        {
            m_DetailLines = 0;
            // Everything a log report needs to be read on its own.
            Mod.log.Info($"Run started: {options}, frame={UnityEngine.Time.frameCount}, mod {typeof(Mod).Assembly.GetName().Version}, game {Version.current.fullVersion}, city \"{m_CityConfigurationSystem.cityName}\"");
            Setting settings = Mod.settings;
            if (settings != null)
                Mod.log.Info($"Settings: automatic repair {(settings.AutoRepairOnLoad ? "on" : "off")}, warning message {(settings.ShowScanNotice ? "on" : "off")}, road ends while loading {(settings.RestoreJunctions ? "on" : "off")}, enabled repairs: {settings.ToOptions()}");

            // Buffers and components are written directly from the main thread;
            // the in-game run happens mid-frame among simulation jobs.
            EntityManager.CompleteAllTrackedJobs();
            m_Verdicts.Clear();
            string reload = options.isForced ? string.Empty : OpenedTooEarly();
            if (reload.Length > 0)
                options = RepairOptions.Scan;

            var run = new RunState(options) { m_ToDelete = new NativeList<Entity>(Allocator.Temp), m_Reload = reload.Length > 0 };
            try
            {
                CollectBroken(run);
                // Not guarded: objects and roads queue deletions into shared state, and a
                // half-done pass must abort the run before anything is tagged.
                string netLine = RepairBroken(run);
                var status = new List<string>();
                foreach (Step step in Steps(run))
                    status.AddRange(RunStep(step));
                // Worded last, shown first: what stays broken is only final once every
                // step has queued its deletions.
                status.InsertRange(0, new[] { reload }.Concat(ReportObjects(run)).Concat(new[] { netLine }));
                status.Add("More details: " + kReportFolderLabel + "/ and Logs/CrashRepair.log.");
                Mod.SetStatus(status.Where(s => !string.IsNullOrEmpty(s)).ToArray(), options.isScan);
                Mod.log.Info($"Status: {Mod.lastScanSummary}");
                foreach (string line in Mod.lastScanLines)
                    Mod.log.Info($"Status: {line}");

                ApplyTags(run);
                return m_Secondary.zoneStatisticsDirty;
            }
            finally
            {
                run.m_ToDelete.Dispose();
            }
        }

        /// <summary>
        /// The parts of a run after the objects and roads (<see cref="RepairBroken"/>),
        /// in status-line order. Order matters: the power pass skips what the road pass
        /// deleted or left broken, and the unhandled report needs the secondary scan's
        /// verdicts. Every step stands alone, so its failure becomes a status line and
        /// the run goes on.
        /// </summary>
        private IEnumerable<Step> Steps(RunState run)
        {
            RepairOptions options = run.m_Options;
            yield return new Step("Buildings without a zone", () => new[] { ReportZoneless(run) });
            yield return new Step("Power grid", () => new[] { RepairPowerLinks(run) });
            yield return new Step("Other leftovers", () =>
            {
                // Street trees are reset on the edges this run will really rebuild.
                m_Secondary.Run(options, e => WillRebuild(e, run));
                // Only what is new: the rest already has its surroundings.
                var added = new HashSet<Entity>(m_Secondary.toUpdate.Where(e => !run.m_Updated.Contains(e)));
                AddSurroundings(added);
                run.m_Updated.UnionWith(added);
                foreach (Entity entity in m_Secondary.toDelete)
                    QueueDelete(entity, run);
                return ReportSecondary(run);
            });
            // Kept through every later run in this city: the player has to check those places.
            yield return new Step("Lost junctions", () => new[] { m_LostJunctions.status });
            yield return new Step("Broken links", () => ReportBrokenLinks(run));
            yield return new Step("Mod list", () => new[] { CleanModList(run) });
            if (options.isScan)
            {
                // Only valid right after loading: placeholders whose instances a
                // previous in-game repair deleted linger until the next load.
                yield return new Step("Leftovers this mod cannot repair", () => new[] { ReportUnhandled() });
                yield return new Step("Missing packs", () => ReportPacks(run));
            }
        }

        private static IEnumerable<string> RunStep(Step step)
        {
            List<string> lines = null;
            return Guard.Run(step.m_Name + " step", () => lines = step.m_Run().ToList())
                ? lines
                : new List<string> { StatusLabel.Error($"{step.m_Name}: this check failed. See Logs/CrashRepair.log.") };
        }

        /// <summary>
        /// Finds entries of the save's mod list that no loaded mod matches and
        /// removes them when repairing. Returns a status sentence, or empty.
        /// </summary>
        private string CleanModList(RunState run)
        {
            bool remove = run.m_Options.Has(RepairOption.ModList);
            // An empty list can only mean the mod manager is not fully up (this
            // mod itself is always in it): never prune against that.
            string[] enabled = ModManager.GetModsEnabled();
            if (enabled == null || enabled.Length == 0)
                return string.Empty;

            var stale = m_CityConfigurationSystem.usedMods.Except(enabled).ToArray();
            if (stale.Length == 0)
                return string.Empty;

            // Entries are assembly full names (with version), so every mod update
            // leaves an outdated entry behind; most of these are old versions of
            // mods that are still installed, not missing mods.
            Mod.log.Warn($"Save's mod list has {stale.Length} stale entries ({(remove ? "removed" : "kept")}): {string.Join(" | ", stale)}");
            if (remove)
                m_CityConfigurationSystem.usedMods.ExceptWith(stale);
            return remove
                ? StatusLabel.Fixed($"{stale.Length} old entries removed from the save's mod list.")
                : StatusLabel.Info($"{stale.Length} old entries in the save's mod list. These are harmless.");
        }
    }
}
