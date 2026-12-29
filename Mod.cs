using Colossal.IO.AssetDatabase;
using Colossal.Logging;
using Game;
using Game.Modding;
using Game.SceneFlow;
using Game.Serialization;

namespace CrashRepair
{
    public class Mod : IMod
    {
        public static ILog log = LogManager.GetLogger(nameof(CrashRepair)).SetShowsErrorsInUI(false);

        /// <summary>
        /// Keeps the Info lines in the log: the game applies its default level (which the player
        /// or another mod can lower) to every logger, and a log without them does not even
        /// tell whether a repair ran.
        /// </summary>
        internal static void EnsureLogLevel() => log.effectivenessLevel = Level.Info;

        public static Setting settings { get; private set; }

        /// <summary>Status lines of the most recent scan or repair, one per step with something to say, shown in the options UI.</summary>
        public static string[] lastScanLines { get; private set; } = System.Array.Empty<string>();

        /// <summary>One-line verdict over <see cref="lastScanLines"/>, shown above them.</summary>
        public static string lastScanSummary { get; private set; } = string.Empty;

        /// <summary>The page of links to the packs the last scanned city misses, or null when it misses none.</summary>
        internal static string missingPacksPage { get; set; }

        /// <summary>Publishes the result of a scan (<paramref name="scan"/>) or of a repair to the options UI.</summary>
        internal static void SetStatus(string[] lines, bool scan)
        {
            lastScanLines = lines;
            lastScanSummary = StatusLabel.Summary(lines, scan);
        }

        public void OnLoad(UpdateSystem updateSystem)
        {
            EnsureLogLevel();
            log.Info(nameof(OnLoad));

            settings = new Setting(this);
            settings.RegisterInOptionsUI();
            GameManager.instance.localizationManager.AddSource("en-US", new LocaleEN(settings));
            AssetDatabase.global.LoadSettings(nameof(CrashRepair), settings, new Setting(this));

            // UpdateAfter puts the system in the phase's back band (index + 1000000),
            // behind every vanilla UpdateAfter registration (the DeserializationBarrier
            // and all PostDeserialize wrappers), so the scan sees the fully loaded
            // world. UpdateAt would land it in the middle band, before those.
            updateSystem.UpdateAfter<LoadScanSystem>(SystemUpdatePhase.Deserialize);
            // Before the first system that reads the ends of the loaded roads.
            updateSystem.UpdateBefore<LostJunctionSystem, ConnectedEdgeSystem>(SystemUpdatePhase.Deserialize);
            // PreTool runs inside ToolSystem before PostTool (SubElementDeleteSystem)
            // and the Modification phases: the same frame path a bulldozed object takes.
            updateSystem.UpdateAt<RepairRunSystem>(SystemUpdatePhase.PreTool);
            updateSystem.UpdateAt<ScanNoticeSystem>(SystemUpdatePhase.UIUpdate);
        }

        public void OnDispose()
        {
            log.Info(nameof(OnDispose));
            settings?.UnregisterInOptionsUI();
            settings = null;
            SetStatus(System.Array.Empty<string>(), true);
            missingPacksPage = null;
        }
    }
}
