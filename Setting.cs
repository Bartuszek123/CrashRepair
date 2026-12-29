using System.Linq;
using System.Reflection;
using Colossal.IO.AssetDatabase;
using Game;
using Game.Modding;
using Game.SceneFlow;
using Game.Settings;
using Game.UI.Localization;
using Unity.Entities;

namespace CrashRepair
{
    [FileLocation("ModsSettings/" + nameof(CrashRepair) + "/" + nameof(CrashRepair))]
    [SettingsUITabOrder(kSection, kOptionsTab)]
    [SettingsUIGroupOrder(kSummaryGroup, kRepairGroup, kStatusGroup, kOptionsGroup)]
    [SettingsUIShowGroupName(kSummaryGroup, kRepairGroup, kStatusGroup, kOptionsGroup)]
    public class Setting : ModSetting
    {
        // Two tabs: the verdict, the repair button and the details on the first,
        // the per-repair toggles on their own so the first page stays short.
        public const string kSection = "Main";
        public const string kOptionsTab = "OptionsTab";
        public const string kSummaryGroup = "Summary";
        public const string kStatusGroup = "Status";
        public const string kRepairGroup = "Repair";
        public const string kOptionsGroup = "Options";
        /// <summary>Number of StatusLine slots below; the static constructor checks it.</summary>
        public const int kStatusLines = 12;

        static Setting()
        {
            int slots = typeof(Setting).GetProperties().Count(p => p.Name.StartsWith("StatusLine"));
            if (slots != kStatusLines)
                throw new System.InvalidOperationException($"Setting has {slots} StatusLine properties, kStatusLines says {kStatusLines}");
        }

        public Setting(IMod mod) : base(mod)
        {
            // The game never calls SetDefaults on a mod's setting, and LoadSettings only
            // overwrites the keys present in the file: without this, options added in a
            // later version would load as false for every existing user.
            SetDefaults();
        }

        private const string kNoScanSummary = "Nothing scanned yet. Load a city and it is scanned automatically.";
        private const string kNoScanDetails = "Nothing to show yet.";

        /// <summary>The one-line verdict at the top of the page.</summary>
        public static LocalizedString SummaryText() =>
            LocalizedString.Value(Mod.lastScanLines.Length == 0 ? kNoScanSummary : Mod.lastScanSummary);

        // The scan result is shown as one text widget per line, the way the game
        // shows its modding disclaimer: a read-only string with
        // SettingsUIMultilineText renders its (dynamic) display name as a paragraph.
        // Widgets are fixed at registration, so a fixed number of slots is kept
        // and the unused ones are hidden.
        private static LocalizedString Line(int index)
        {
            string[] lines = Mod.lastScanLines;
            if (lines.Length == 0)
                return LocalizedString.Value(index == 0 ? kNoScanDetails : string.Empty);
            // More lines than slots: the last slot keeps the closing "Details"
            // pointer; the log has every line.
            if (lines.Length > kStatusLines && index == kStatusLines - 1)
                index = lines.Length - 1;
            return LocalizedString.Value(index < lines.Length ? lines[index] : string.Empty);
        }

        private static bool HideLine(int index) => index > 0 && index >= Mod.lastScanLines.Length;

        public static LocalizedString Line0() => Line(0);
        public static LocalizedString Line1() => Line(1);
        public static LocalizedString Line2() => Line(2);
        public static LocalizedString Line3() => Line(3);
        public static LocalizedString Line4() => Line(4);
        public static LocalizedString Line5() => Line(5);
        public static LocalizedString Line6() => Line(6);
        public static LocalizedString Line7() => Line(7);
        public static LocalizedString Line8() => Line(8);
        public static LocalizedString Line9() => Line(9);
        public static LocalizedString Line10() => Line(10);
        public static LocalizedString Line11() => Line(11);

        public static bool HideLine1() => HideLine(1);
        public static bool HideLine2() => HideLine(2);
        public static bool HideLine3() => HideLine(3);
        public static bool HideLine4() => HideLine(4);
        public static bool HideLine5() => HideLine(5);
        public static bool HideLine6() => HideLine(6);
        public static bool HideLine7() => HideLine(7);
        public static bool HideLine8() => HideLine(8);
        public static bool HideLine9() => HideLine(9);
        public static bool HideLine10() => HideLine(10);
        public static bool HideLine11() => HideLine(11);

        [SettingsUISection(kSection, kSummaryGroup)]
        [SettingsUIMultilineText]
        [SettingsUIDisplayName(typeof(Setting), nameof(SummaryText))]
        public string Summary => string.Empty;

        [SettingsUISection(kSection, kStatusGroup)]
        [SettingsUIMultilineText]
        [SettingsUIDisplayName(typeof(Setting), nameof(Line0))]
        public string StatusLine0 => string.Empty;

        [SettingsUISection(kSection, kStatusGroup)]
        [SettingsUIMultilineText]
        [SettingsUIDisplayName(typeof(Setting), nameof(Line1))]
        [SettingsUIHideByCondition(typeof(Setting), nameof(HideLine1))]
        public string StatusLine1 => string.Empty;

        [SettingsUISection(kSection, kStatusGroup)]
        [SettingsUIMultilineText]
        [SettingsUIDisplayName(typeof(Setting), nameof(Line2))]
        [SettingsUIHideByCondition(typeof(Setting), nameof(HideLine2))]
        public string StatusLine2 => string.Empty;

        [SettingsUISection(kSection, kStatusGroup)]
        [SettingsUIMultilineText]
        [SettingsUIDisplayName(typeof(Setting), nameof(Line3))]
        [SettingsUIHideByCondition(typeof(Setting), nameof(HideLine3))]
        public string StatusLine3 => string.Empty;

        [SettingsUISection(kSection, kStatusGroup)]
        [SettingsUIMultilineText]
        [SettingsUIDisplayName(typeof(Setting), nameof(Line4))]
        [SettingsUIHideByCondition(typeof(Setting), nameof(HideLine4))]
        public string StatusLine4 => string.Empty;

        [SettingsUISection(kSection, kStatusGroup)]
        [SettingsUIMultilineText]
        [SettingsUIDisplayName(typeof(Setting), nameof(Line5))]
        [SettingsUIHideByCondition(typeof(Setting), nameof(HideLine5))]
        public string StatusLine5 => string.Empty;

        [SettingsUISection(kSection, kStatusGroup)]
        [SettingsUIMultilineText]
        [SettingsUIDisplayName(typeof(Setting), nameof(Line6))]
        [SettingsUIHideByCondition(typeof(Setting), nameof(HideLine6))]
        public string StatusLine6 => string.Empty;

        [SettingsUISection(kSection, kStatusGroup)]
        [SettingsUIMultilineText]
        [SettingsUIDisplayName(typeof(Setting), nameof(Line7))]
        [SettingsUIHideByCondition(typeof(Setting), nameof(HideLine7))]
        public string StatusLine7 => string.Empty;

        [SettingsUISection(kSection, kStatusGroup)]
        [SettingsUIMultilineText]
        [SettingsUIDisplayName(typeof(Setting), nameof(Line8))]
        [SettingsUIHideByCondition(typeof(Setting), nameof(HideLine8))]
        public string StatusLine8 => string.Empty;

        [SettingsUISection(kSection, kStatusGroup)]
        [SettingsUIMultilineText]
        [SettingsUIDisplayName(typeof(Setting), nameof(Line9))]
        [SettingsUIHideByCondition(typeof(Setting), nameof(HideLine9))]
        public string StatusLine9 => string.Empty;

        [SettingsUISection(kSection, kStatusGroup)]
        [SettingsUIMultilineText]
        [SettingsUIDisplayName(typeof(Setting), nameof(Line10))]
        [SettingsUIHideByCondition(typeof(Setting), nameof(HideLine10))]
        public string StatusLine10 => string.Empty;

        [SettingsUISection(kSection, kStatusGroup)]
        [SettingsUIMultilineText]
        [SettingsUIDisplayName(typeof(Setting), nameof(Line11))]
        [SettingsUIHideByCondition(typeof(Setting), nameof(HideLine11))]
        public string StatusLine11 => string.Empty;

        [SettingsUIButton]
        [SettingsUIConfirmation]
        [SettingsUISection(kSection, kRepairGroup)]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(IsNotInGame))]
        public bool RepairNow
        {
            set
            {
                World.DefaultGameObjectInjectionWorld
                    .GetOrCreateSystemManaged<RepairRunSystem>()
                    .ScheduleFromButton(ToOptions());
            }
        }

        /// <summary>Opens the page of links in the browser: status lines are plain text and cannot hold one.</summary>
        [SettingsUIButton]
        [SettingsUISection(kSection, kRepairGroup)]
        [SettingsUIHideByCondition(typeof(Setting), nameof(HasNoMissingPacks))]
        public bool ShowMissingPacks
        {
            set
            {
                if (!HasNoMissingPacks())
                    UnityEngine.Application.OpenURL(new System.Uri(Mod.missingPacksPage).AbsoluteUri);
            }
        }

        public static bool HasNoMissingPacks() => Mod.missingPacksPage == null;

        [SettingsUISection(kSection, kRepairGroup)]
        public bool AutoRepairOnLoad { get; set; }

        [SettingsUISection(kSection, kRepairGroup)]
        [SettingsUIDisableByCondition(typeof(Setting), nameof(AutoRepairOnLoad))]
        public bool ShowScanNotice { get; set; }

        /// <summary>Not one of the repair options: it runs while the city loads, also with the automatic repair off.</summary>
        [SettingsUISection(kSection, kRepairGroup)]
        public bool RestoreJunctions { get; set; }

        /// <summary>The first tab's id in the options UI, which prefixes tabs with the page id.</summary>
        internal string repairTabId => id + "." + kSection;

        // The "What to repair" group: what a repair (Repair now or the automatic one)
        // may change. A scan always reports everything, whatever is checked here.
        // EnableAll checks every option.
        [SettingsUIButton]
        [SettingsUISection(kOptionsTab, kOptionsGroup)]
        public bool EnableAll
        {
            set
            {
                SetOptions(true);
                ApplyAndSave();
            }
        }

        [SettingsUISection(kOptionsTab, kOptionsGroup)]
        public bool BrokenObjects { get; set; }

        [SettingsUISection(kOptionsTab, kOptionsGroup)]
        public bool ZonelessBuildings { get; set; }

        [SettingsUISection(kOptionsTab, kOptionsGroup)]
        public bool PowerLinks { get; set; }

        [SettingsUISection(kOptionsTab, kOptionsGroup)]
        public bool TransitVehicles { get; set; }

        [SettingsUISection(kOptionsTab, kOptionsGroup)]
        public bool StreetTrees { get; set; }

        [SettingsUISection(kOptionsTab, kOptionsGroup)]
        public bool MapRequirements { get; set; }

        [SettingsUISection(kOptionsTab, kOptionsGroup)]
        public bool TransportStatistics { get; set; }

        [SettingsUISection(kOptionsTab, kOptionsGroup)]
        public bool WeatherEffects { get; set; }

        [SettingsUISection(kOptionsTab, kOptionsGroup)]
        public bool CompanyBrands { get; set; }

        [SettingsUISection(kOptionsTab, kOptionsGroup)]
        public bool LevelUps { get; set; }

        [SettingsUISection(kOptionsTab, kOptionsGroup)]
        public bool Policies { get; set; }

        [SettingsUISection(kOptionsTab, kOptionsGroup)]
        public bool ServiceBudgets { get; set; }

        [SettingsUISection(kOptionsTab, kOptionsGroup)]
        public bool Chirps { get; set; }

        [SettingsUISection(kOptionsTab, kOptionsGroup)]
        public bool ModList { get; set; }

        /// <summary>
        /// Each <see cref="RepairOption"/> with the toggle of the same name.
        /// Built once; a toggle missing for an option fails here, at load, rather
        /// than leaving that option silently off.
        /// </summary>
        private static readonly (RepairOption option, PropertyInfo toggle)[] kToggles = System.Enum
            .GetValues(typeof(RepairOption)).Cast<RepairOption>()
            .Where(o => o != RepairOption.None)
            .Select(o => (o, typeof(Setting).GetProperty(o.ToString())
                ?? throw new System.MissingMemberException(nameof(Setting), o.ToString())))
            .ToArray();

        private void SetOptions(bool value)
        {
            foreach (var (_, toggle) in kToggles)
                toggle.SetValue(this, value);
        }

        /// <summary>Snapshot of the options for one repair run.</summary>
        public RepairOptions ToOptions()
        {
            RepairOption enabled = RepairOption.None;
            foreach (var (option, toggle) in kToggles)
            {
                if ((bool)toggle.GetValue(this))
                    enabled |= option;
            }
            return new RepairOptions(enabled);
        }

        public bool IsNotInGame() => !GameManager.instance.gameMode.IsGame();

        public override void SetDefaults()
        {
            AutoRepairOnLoad = false;
            ShowScanNotice = true;
            RestoreJunctions = true;
            SetOptions(true);
        }
    }
}
