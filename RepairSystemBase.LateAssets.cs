using System;
using System.Collections.Generic;
using System.Linq;
using Game.Prefabs;
using Unity.Entities;

namespace CrashRepair
{
    public abstract partial class RepairSystemBase
    {
        /// <summary>
        /// Some mods add their assets while the main menu is already open (Extra Assets Importer
        /// takes from seconds to minutes). In a city opened before they are done those assets
        /// count as missing, although loading the city again brings every object back. Deleting
        /// them would be a loss for nothing, so such a city is only scanned. Asset Migration
        /// Utility can give the objects their asset back without a reload; once nothing uses a
        /// late asset any more, the city is repaired normally. Returns the status line that says
        /// so, or empty when a repair is safe.
        /// </summary>
        private string OpenedTooEarly()
        {
            HashSet<Entity> placeholders = m_Secondary.Placeholders().ToHashSet();
            if (placeholders.Count == 0)
                return string.Empty;
            bool importing = OtherMods.isImporting;
            if (!importing && !placeholders.Any(IsRegisteredNow))
                return string.Empty;

            // Placeholders stay until the next load, also when nothing uses them any more.
            var probe = new RunState(RepairOptions.Scan);
            CollectBroken(probe);
            m_Secondary.Run(RepairOptions.Scan, _ => false);
            placeholders.IntersectWith(probe.m_Broken.Keys.Concat(m_Secondary.rows.Select(r => r.m_Prefab)));
            if (placeholders.Count == 0)
                return string.Empty;
            List<Entity> late = placeholders.Where(IsRegisteredNow).ToList();
            if (late.Count == 0 && !importing)
                return string.Empty;

            Mod.log.Warn($"City opened before every asset was there: {late.Count} assets in use were added after it loaded, Extra Assets Importer still working: {importing}. Nothing is removed. {string.Join(" | ", late.Take(50).Select(DescribePrefab))}");
            return StatusLabel.Reload(importing
                ? "Extra Assets Importer is still adding its assets, so some of what is listed below may not be missing at all. Nothing was repaired."
                : $"{late.Count} of the assets listed as missing were added by a mod after the city had loaded, so they are not really missing. Nothing was repaired.");
        }

        /// <summary>
        /// The game asked for exactly these ids while loading and did not find them
        /// (PrefabSystem.Deserialize); one it finds now was added since.
        /// </summary>
        private bool IsRegisteredNow(Entity placeholder)
        {
            try
            {
                return m_PrefabSystem.TryGetPrefab(m_PrefabSystem.GetObsoleteID(placeholder), out PrefabBase _);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
