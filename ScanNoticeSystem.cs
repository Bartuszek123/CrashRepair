using System.Collections.Generic;
using Colossal.PSI.Common;
using Game;
using Game.City;
using Game.SceneFlow;
using Game.Simulation;
using Game.UI;
using Game.UI.InGame;
using Game.UI.Localization;
using Game.UI.Menu;
using UnityEngine.Scripting;

namespace CrashRepair
{
    /// <summary>
    /// Tells the player, once per load, that the scan found something that can crash
    /// the game, and offers to open the mod's options page; or that the city was opened
    /// before every asset was there, and offers the way back to the main menu. It repairs
    /// nothing: the player reads what was found and presses Repair now themselves. With
    /// Asset Migration Utility the player can also wait in the city: once the importer is
    /// done, that mod is asked to give the objects their assets back, and the city is
    /// checked again. After Repair now the player can also repair such a city anyway. Runs in the UIUpdate phase; disabled until something is scheduled.
    /// </summary>
    public partial class ScanNoticeSystem : GameSystemBase
    {
        public enum Notice
        {
            /// <summary>Something that can crash the game was found.</summary>
            CrashRisk,
            /// <summary>The city was opened before every asset was there.</summary>
            Reload,
            /// <summary>The same, and the player pressed Repair now.</summary>
            RepairAnyway,
            /// <summary>The player waited and every late asset is back.</summary>
            AssetsBack
        }

        private const string kPrefix = nameof(CrashRepair) + ".SCAN_NOTICE_";
        public const string kMessageId = kPrefix + "MESSAGE";
        public const string kOpenSettingsId = kPrefix + "OPEN_SETTINGS";
        public const string kNotNowId = kPrefix + "NOT_NOW";
        public const string kReloadMessageId = kPrefix + "RELOAD_MESSAGE";
        public const string kReloadBusyMessageId = kPrefix + "RELOAD_BUSY_MESSAGE";
        public const string kReloadWaitMessageId = kPrefix + "RELOAD_WAIT_MESSAGE";
        public const string kRepairAnywayMessageId = kPrefix + "REPAIR_ANYWAY_MESSAGE";
        public const string kRepairAnywayId = kPrefix + "REPAIR_ANYWAY";
        public const string kWaitingId = kPrefix + "WAITING";
        public const string kMainMenuId = kPrefix + "MAIN_MENU";
        public const string kWaitId = kPrefix + "WAIT";
        public const string kKeepPlayingId = kPrefix + "KEEP_PLAYING";
        public const string kAssetsBackId = kPrefix + "ASSETS_BACK";
        public const string kContinueId = kPrefix + "CONTINUE";

        // What the game's dialog answers: 0 the first button, 1 the red one, 2 and up the others.
        private const int kFirstButton = 0;
        private const int kFirstOtherButton = 2;

        private const int kDelayFrames = 1;
        // The last assets are registered when the importer is done, but the game sets them up in the next frames.
        private const int kMigrateDelayFrames = 10;
        private const int kRescanDelayFrames = 2;

        private SimulationSystem m_SimulationSystem;
        private Notice m_Notice;
        private int m_Countdown;
        private bool m_WaitForImport;
        private NotificationUISystem m_Notifications;
        private GamePanelUISystem m_Panels;
        private float m_Speed;

        /// <summary>The player chose to wait in the city and has not been told the result yet.</summary>
        public bool playerWaits { get; private set; }

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            m_SimulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_Notifications = World.GetOrCreateSystemManaged<NotificationUISystem>();
            m_Panels = World.GetOrCreateSystemManaged<GamePanelUISystem>();
            Enabled = false;
        }

        /// <summary>Shows the notice as soon as the loading screen has ended.</summary>
        public void Schedule(Notice notice)
        {
            StopWaiting();
            m_Notice = notice;
            m_Countdown = kDelayFrames;
            Enabled = true;
        }

        /// <summary>Drops a notice that was scheduled but not shown yet, and any waiting.</summary>
        public void Cancel()
        {
            StopWaiting();
            playerWaits = false;
            Enabled = false;
        }

        [Preserve]
        protected override void OnUpdate()
        {
            // SimulationSystem sets the speed itself on the first frame after loading
            // ("paused after loading" or running), so the notice waits until it has.
            if (GameManager.instance.isGameLoading || m_SimulationSystem.loadingProgress != 1f)
                return;
            if (!GameManager.instance.gameMode.IsGame())
            {
                Cancel();
                return;
            }
            if (m_WaitForImport && OtherMods.isImporting)
                return;
            if (m_Countdown-- > 0)
                return;
            Enabled = false;
            Guard.Run("Scan notice", m_WaitForImport ? (System.Action)Migrate : Show);
        }

        /// <summary>Waits for the importer; the game's notification panel shows it, as the paused city shows nothing else.</summary>
        private void StartWaiting()
        {
            playerWaits = true;
            m_WaitForImport = true;
            m_Countdown = kMigrateDelayFrames;
            Enabled = true;
            m_Notifications.AddOrUpdateNotification(kWaitingId, LocalizedString.Id(Mod.settings.GetSettingsLocaleID()),
                LocalizedString.Id(kWaitingId), progressState: ProgressState.Indeterminate);
            m_Panels.ShowPanel(new NotificationsPanel());
        }

        private void StopWaiting()
        {
            m_WaitForImport = false;
            if (!m_Notifications.NotificationExists(kWaitingId))
                return;
            m_Notifications.RemoveNotification(kWaitingId);
            m_Panels.ClosePanel(typeof(NotificationsPanel).FullName);
        }

        /// <summary>The importer is done: lets Asset Migration Utility do its work, then checks the city again.</summary>
        private void Migrate()
        {
            Mod.log.Info($"Extra Assets Importer is done; Asset Migration Utility asked to restore the objects: {OtherMods.Migrate()}");
            World.GetOrCreateSystemManaged<RepairRunSystem>().Schedule(
                Mod.settings.AutoRepairOnLoad ? Mod.settings.ToOptions() : RepairOptions.Scan, kRescanDelayFrames);
        }

        private void Show()
        {
            // After waiting the city is usually still paused by the first notice; then the speed from
            // before is the one to restore, otherwise the one the player has chosen since.
            if (!playerWaits || m_SimulationSystem.selectedSpeed > 0f)
                m_Speed = m_SimulationSystem.selectedSpeed;
            playerWaits = false;
            LocalizedString title = LocalizedString.Id(Mod.settings.GetSettingsLocaleID());
            AppBindings bindings = GameManager.instance.userInterface.appBindings;
            switch (m_Notice)
            {
                case Notice.Reload:
                case Notice.RepairAnyway:
                    bool repair = m_Notice == Notice.RepairAnyway;
                    bool importing = OtherMods.isImporting;
                    bool canWait = importing && OtherMods.canMigrate;
                    var others = new List<string>();
                    if (canWait)
                        others.Add(kWaitId);
                    if (repair)
                        others.Add(kRepairAnywayId);
                    string message = repair ? kRepairAnywayMessageId
                        : canWait ? kReloadWaitMessageId : importing ? kReloadBusyMessageId : kReloadMessageId;
                    bindings.ShowConfirmationDialog(new ConfirmationDialog(title, LocalizedString.Id(message),
                            LocalizedString.Id(kMainMenuId), LocalizedString.Id(kKeepPlayingId),
                            others.ConvertAll(id => LocalizedString.Id(id)).ToArray()),
                        button => Guard.Run("Scan notice answer", () => OnReloadAnswer(
                            button == kFirstButton ? kMainMenuId
                            : button >= kFirstOtherButton && button - kFirstOtherButton < others.Count ? others[button - kFirstOtherButton]
                            : kKeepPlayingId)));
                    break;
                case Notice.AssetsBack:
                    bindings.ShowMessageDialog(new MessageDialog(title, LocalizedString.Id(kAssetsBackId), LocalizedString.Id(kContinueId)),
                        _ => m_SimulationSystem.selectedSpeed = m_Speed);
                    break;
                default:
                    bindings.ShowConfirmationDialog(new DismissibleConfirmationDialog(title,
                            LocalizedString.Id(kMessageId), LocalizedString.Id(kOpenSettingsId), LocalizedString.Id(kNotNowId)),
                        (button, dontShowAgain) => Guard.Run("Scan notice answer", () => OnAnswer(button, dontShowAgain)));
                    break;
            }
            // The city may start running right after loading; hold it while the player reads.
            // After the dialog, so a failure to show it never leaves the city paused.
            m_SimulationSystem.selectedSpeed = 0f;
            Mod.log.Info($"Scan notice shown: {m_Notice}");
        }

        private void OnAnswer(int button, bool dontShowAgain)
        {
            Setting settings = Mod.settings;
            if (dontShowAgain)
            {
                settings.ShowScanNotice = false;
                settings.ApplyAndSave();
            }
            // Opening the options leaves the city paused: it is about to be repaired.
            if (button == kFirstButton)
                World.GetOrCreateSystemManaged<OptionsUISystem>().OpenPage(settings.id, settings.repairTabId, isAdvanced: false);
            else
                m_SimulationSystem.selectedSpeed = m_Speed;
        }

        private void OnReloadAnswer(string answer)
        {
            Mod.log.Info($"Scan notice answered: {answer}");
            switch (answer)
            {
                case kMainMenuId:
                    // As MenuUISystem.ExitToMainMenu.
                    CityConfigurationSystem city = World.GetOrCreateSystemManaged<CityConfigurationSystem>();
                    city.overrideLoadedOptions = false;
                    city.overrideThemeName = null;
                    _ = GameManager.instance.MainMenu();
                    break;
                case kWaitId:
                    // The city stays paused meanwhile.
                    StartWaiting();
                    break;
                case kRepairAnywayId:
                    // Leaves the city paused, so the result can be looked at and saved first.
                    World.GetOrCreateSystemManaged<RepairRunSystem>().Schedule(Mod.settings.ToOptions().Forced(), 0);
                    break;
                default:
                    m_SimulationSystem.selectedSpeed = m_Speed;
                    break;
            }
        }
    }
}
