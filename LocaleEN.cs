using System.Collections.Generic;
using Colossal;

namespace CrashRepair
{
    public class LocaleEN : IDictionarySource
    {
        private readonly Setting m_Setting;

        public LocaleEN(Setting setting)
        {
            m_Setting = setting;
        }

        // What an option means for the player, worded once and reused.
        private const string kCanCrash = "If left, these can crash the game.";
        private const string kKeepsWarning = "If left, these will keep the \"missing content\" warning in the load menu.";
        private const string kHarmless = "This is harmless tidying.";

        public IEnumerable<KeyValuePair<string, string>> ReadEntries(
            IList<IDictionaryEntryError> errors, Dictionary<string, int> indexCounts)
        {
            var entries = new Dictionary<string, string>
            {
                { m_Setting.GetSettingsLocaleID(), "Crash Repair" },
                { m_Setting.GetOptionTabLocaleID(Setting.kSection), "Repair" },
                { m_Setting.GetOptionTabLocaleID(Setting.kOptionsTab), "Repair options" },
                { m_Setting.GetOptionGroupLocaleID(Setting.kSummaryGroup), "Status" },
                { m_Setting.GetOptionGroupLocaleID(Setting.kStatusGroup), "Details" },
                { m_Setting.GetOptionGroupLocaleID(Setting.kRepairGroup), "Savegame repair" },
                { m_Setting.GetOptionGroupLocaleID(Setting.kOptionsGroup), "Repair options" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.RepairNow)), "Repair now" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.RepairNow)), "Runs the repairs turned on in the \"Repair options\" tab on the city you have loaded." },
                { m_Setting.GetOptionWarningLocaleID(nameof(Setting.RepairNow)), "What the repair removes is gone for good once you save, also if you subscribe to the mod again later. Content of a pack that is only temporarily disabled in your playset is removed too, so enable the pack first if you want to keep it. Save the repaired city under a new name and keep the original save. Continue?" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.ShowMissingPacks)), "Show missing packs" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.ShowMissingPacks)), "Opens a list of the packs this city misses in your web browser, with links to their Paradox Mods pages." },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.AutoRepairOnLoad)), "Repair automatically on load (Crash Prevention)" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.AutoRepairOnLoad)), "Runs the repairs turned on in the \"Repair options\" tab right after every city loads. Use it to prevent crashes before they happen. Careful, content of a pack that is only disabled in your playset is removed too, and so are buildings whose zone mod is disabled." },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.ShowScanNotice)), "Warn me when a city can crash" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.ShowScanNotice)), "Shows a message after loading a city if the scan found something that can crash the game and \"Repair now\" can fix. Not needed when the automatic repair is on. Also tells you when a city was opened before all assets were loaded, even with the automatic repair on." },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.RestoreJunctions)), "Repair road ends while loading" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.RestoreJunctions)), "Gives roads, pipes and power lines that lost the junction at their end a new one, and completes damaged power and water connections. This happens while the city loads, even with the automatic repair off, because the game can crash before you could press \"Repair now\". It removes nothing and leaves a healthy city alone." },

                { ScanNoticeSystem.kMessageId, "This city contains broken things that can crash the game. Nothing has been removed yet. Open the mod's settings to see what was found, then press \"Repair now\" there." },
                { ScanNoticeSystem.kReloadMessageId, "This city was opened before a mod had added all its assets, so some objects are missing for now. They are not lost, and nothing has been removed.\n\nThe assets are there now: return to the main menu and load the city again. It is not saved first." },
                { ScanNoticeSystem.kReloadBusyMessageId, "This city was opened while Extra Assets Importer was still adding its assets, so some objects are missing for now. They are not lost, and nothing has been removed.\n\nReturn to the main menu, wait until the importer is done, then load the city again. It is not saved first." },
                { ScanNoticeSystem.kReloadWaitMessageId, "This city was opened while Extra Assets Importer was still adding its assets, so some objects are missing for now. They are not lost, and nothing has been removed.\n\nReturn to the main menu, wait until the importer is done, then load the city again. It is not saved first.\n\nOr wait here: Asset Migration Utility can put most objects back once the importer is done. The city stays paused until then." },
                { ScanNoticeSystem.kRepairAnywayMessageId, "Nothing has been repaired yet. This city was opened before a mod had added all its assets, so some of its objects only look missing. Loading the city again from the main menu brings them back.\n\n\"Repair anyway\" removes them now, and once you save they are gone for good. Use it only if you cannot load the city again, and save under a new name." },
                { ScanNoticeSystem.kRepairAnywayId, "Repair anyway" },
                { ScanNoticeSystem.kWaitingId, "Waiting for Extra Assets Importer to add its assets..." },
                { ScanNoticeSystem.kMainMenuId, "Return to main menu" },
                { ScanNoticeSystem.kWaitId, "Wait here" },
                { ScanNoticeSystem.kKeepPlayingId, "Keep playing" },
                { ScanNoticeSystem.kAssetsBackId, "The missing assets are back, you can keep playing." },
                { ScanNoticeSystem.kContinueId, "Continue" },
                { ScanNoticeSystem.kOpenSettingsId, "Open settings" },
                { ScanNoticeSystem.kNotNowId, "Not now" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.EnableAll)), "Enable all (recommended)" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.EnableAll)), "Turns on every option below." },
            };
            Option(entries, nameof(Setting.BrokenObjects), "Remove broken objects and roads",
                "Removes buildings, vehicles, props and roads whose mod or asset is missing or got mixed up in the save, and their residents and companies move out. With this off nothing broken is removed. " + kCanCrash);
            Option(entries, nameof(Setting.ZonelessBuildings), "Remove buildings without a zone",
                "Removes buildings whose asset has no working zone (asset bug or disabled zone mod), but signature buildings are only reported. " + kCanCrash);
            Option(entries, nameof(Setting.PowerLinks), "Restore power connections",
                "Reconnects power lines that are attached to the middle of another power line or road but carry no power.");
            Option(entries, nameof(Setting.TransitVehicles), "Reset transit line vehicles",
                "Sets transit lines that use a missing vehicle back to random vehicles. " + kKeepsWarning);
            Option(entries, nameof(Setting.StreetTrees), "Reset street trees",
                "Gives roads painted with missing trees their default trees back. " + kCanCrash);
            Option(entries, nameof(Setting.MapRequirements), "Remove missing map requirements",
                "Removes missing packs from the list of content the map requires. " + kKeepsWarning);
            Option(entries, nameof(Setting.TransportStatistics), "Remove missing station statistics",
                "Removes the cargo and passenger statistics of missing station types. " + kKeepsWarning);
            Option(entries, nameof(Setting.WeatherEffects), "Reset missing weather",
                "Removes missing weather effects and re-rolls the weather. " + kKeepsWarning);
            Option(entries, nameof(Setting.CompanyBrands), "Replace missing company brands",
                "Gives companies with a missing brand a new random one, or none if they have no other brand to pick. " + kKeepsWarning);
            Option(entries, nameof(Setting.LevelUps), "Cancel level-ups to broken buildings",
                "Cancels level-ups that would turn a building into a missing or broken one, so the building stays as it is. " + kCanCrash);
            Option(entries, nameof(Setting.Policies), "Remove missing policies",
                "Removes policies that belong to missing mods. " + kKeepsWarning);
            Option(entries, nameof(Setting.ServiceBudgets), "Remove missing service budgets",
                "Removes budget settings of missing services. " + kKeepsWarning);
            Option(entries, nameof(Setting.Chirps), "Remove chirps about missing assets",
                "Removes chirps that mention missing assets. " + kKeepsWarning);
            Option(entries, nameof(Setting.ModList), "Clean up the mod list",
                "Removes mods you no longer use, and old versions of mods, from the list of mods the save remembers. " + kHarmless);
            return entries;
        }

        private void Option(Dictionary<string, string> entries, string name, string label, string description)
        {
            entries.Add(m_Setting.GetOptionLabelLocaleID(name), label);
            entries.Add(m_Setting.GetOptionDescLocaleID(name), description);
        }

        public void Unload()
        {
        }

        /// <summary>Identifies this source in the game's localization import log.</summary>
        public override string ToString() => nameof(CrashRepair) + ".LocaleEN";
    }
}
