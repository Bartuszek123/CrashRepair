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

        public IEnumerable<KeyValuePair<string, string>> ReadEntries(
            IList<IDictionaryEntryError> errors, Dictionary<string, int> indexCounts)
        {
            return new Dictionary<string, string>
            {
                { m_Setting.GetSettingsLocaleID(), "Crash Repair" },
                { m_Setting.GetOptionTabLocaleID(Setting.kSection), "Main" },
                { m_Setting.GetOptionGroupLocaleID(Setting.kStatusGroup), "Last scan result" },
                { m_Setting.GetOptionGroupLocaleID(Setting.kRepairGroup), "Savegame repair" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.RepairNow)), "Repair now" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.RepairNow)), "Bulldozes everything in the current city that belongs to a missing mod or asset: cars, props, surfaces, road markings, buildings (their residents and companies move out) and roads (junctions that other roads still use are kept and switched to a remaining road type). Also clears the hidden leftovers that would keep spawning broken objects or keep the load menu asking for the pack: transit line vehicle choices, street trees painted on roads, the map's requirement list, station transport statistics and leftover weather effects. It also restores missing power connections where a power line attaches to the middle of another line or road (this has nothing to do with missing mods), and tidies the save's internal list of used mods (housekeeping only). With Advanced cleanup on, it additionally fixes company brands, pending building upgrades, policies, service budgets and chirps. Afterwards, save your city under a NEW name and keep the original file as a backup. Note: nothing comes back if you re-subscribe the missing mod later." },
                { m_Setting.GetOptionWarningLocaleID(nameof(Setting.RepairNow)), "This permanently bulldozes everything whose source mod or asset is missing (objects, buildings with their occupants, roads) and it will not come back even if you re-subscribe that mod later. If a pack is only disabled in your playset, enable it instead. Keep your original savegame as a backup and save the repaired city under a new name. Continue?" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.AutoRepairOnLoad)), "Repair automatically on load" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.AutoRepairOnLoad)), "Runs the same repair as 'Repair now' a moment after every savegame finishes loading. Leftovers of mods you remove later are cleaned before they can cause a crash, and missing power connections are restored even in a save with no missing content. Off by default so the first repair is always your own decision. Careful: a pack that is merely disabled in your playset, or a save made for a different playset, loses its content the same way. With Advanced cleanup on, the automatic repair includes the advanced part as well." },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.AdvancedCleanup)), "Advanced cleanup" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.AdvancedCleanup)), "Only needed when the load menu still shows the 'missing content' warning after a normal repair. Repair now then also fixes the remaining data that points at missing assets: company brands (a new brand is picked), pending building upgrades into a missing building (the upgrade is cancelled, the building stays), policies, service budgets and chirps. Each is handled the way the game itself would, but this touches more than placed objects, so leave it off unless you need it. It applies to Repair now and, if the automatic repair is on, to that as well. Check the load menu entry of the NEW save afterwards; the original file always keeps its warning." },
            };
        }

        public void Unload()
        {
        }

        /// <summary>Identifies this source in the game's localization import log.</summary>
        public override string ToString() => nameof(CrashRepair) + ".LocaleEN";
    }
}
