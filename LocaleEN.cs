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

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.AutoRepairOnLoad)), "Repair automatically on load (Crash Prevention)" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.AutoRepairOnLoad)), "Runs the repairs turned on in the \"Repair options\" tab right after every city loads. Use it to prevent crashes before they happen. Careful, content of a pack that is only disabled in your playset is removed too, and so are buildings whose zone mod is disabled." },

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
            Option(entries, nameof(Setting.LevelUps), "Cancel level-ups to missing buildings",
                "Cancels level-ups that would turn a building into a missing one, so the building stays as it is. " + kKeepsWarning);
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
