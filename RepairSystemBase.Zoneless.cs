using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;

namespace CrashRepair
{
    public abstract partial class RepairSystemBase
    {
        private const string kAssetBugsFolder = "AssetBugs";
        private const string kZonelessFilePrefix = "zoneless_";

        /// <summary>
        /// Finds every installed building asset without a zone, writes one report per
        /// source mod (so a player can hand it to that mod's author) and returns the
        /// status sentence. The placed copies were collected by the instance scan.
        /// </summary>
        private string ReportZoneless(RunState run)
        {
            var bySource = new SortedDictionary<string, List<Entity>>();
            int installed = 0;
            using (var prefabs = m_SpawnablePrefabQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity prefab in prefabs)
                {
                    if (m_Verdicts.Get(prefab) != PrefabVerdicts.Verdict.Zoneless)
                        continue;
                    string source = m_Packs.ModIdOf(prefab, out _);
                    if (!bySource.TryGetValue(source, out List<Entity> assets))
                        bySource[source] = assets = new List<Entity>();
                    assets.Add(prefab);
                    installed++;
                }
            }
            WriteZonelessReports(bySource, run.m_Zoneless);
            if (installed == 0)
                return string.Empty;

            foreach (var pair in bySource)
                Mod.log.Warn($"{pair.Value.Count} building assets without a zone in {PackSources.Label(pair.Key)}: {string.Join(" | ", pair.Value.Select(DescribePrefab))}");
            string where = kReportFolderLabel + "/" + kAssetBugsFolder + "/";
            if (run.m_Zoneless.Count == 0)
                return StatusLabel.Warning($"{installed} building assets from {bySource.Count} mods have no working zone (asset bug or disabled zone mod). None is placed in this city. Reports for the authors are in {where}.");
            int placed = run.m_Zoneless.Values.Sum(g => g.m_Count);
            string fate = "Not removed";
            int demolished = 0;
            if (run.m_Options.Has(RepairOption.ZonelessBuildings))
            {
                demolished = placed - run.m_ZonelessSignatures - run.m_ZonelessKept;
                fate = demolished == placed ? "All removed" : demolished == 0 ? "None removed" : $"{demolished:N0} removed";
            }
            string signatures = run.m_ZonelessSignatures == 0 ? string.Empty
                : $" {run.m_ZonelessSignatures} of them are signature buildings, which this mod never removes. Bulldoze them yourself if the game crashes.";
            string kept = run.m_ZonelessKept == 0 ? string.Empty
                : $" {run.m_ZonelessKept} of them have their own roads or paths and were kept. Removing them is not safe while something broken stays in the city.";
            string text = $"{placed:N0} buildings have no working zone (asset bug or disabled zone mod) and can crash the game. {fate}. Reports for the authors are in {where}.{signatures}{kept}";
            return demolished == placed ? StatusLabel.Fixed(text) : StatusLabel.Severe(text);
        }

        /// <summary>
        /// One text file per source mod in ModsData/CrashRepair/AssetBugs/. Files from
        /// an earlier run are removed first, so the folder always matches the current
        /// playset.
        /// </summary>
        private void WriteZonelessReports(SortedDictionary<string, List<Entity>> bySource, Dictionary<Entity, PrefabGroup> placed)
        {
            Guard.Run("Writing the zoneless asset reports", () =>
            {
                string dir = Path.Combine(ReportFolder(), kAssetBugsFolder);
                if (Directory.Exists(dir))
                {
                    foreach (string old in Directory.GetFiles(dir, kZonelessFilePrefix + "*.txt"))
                        File.Delete(old);
                }
                if (bySource.Count == 0)
                    return;
                Directory.CreateDirectory(dir);
                foreach (var pair in bySource)
                {
                    string file = kZonelessFilePrefix + (pair.Key.Length == 0 ? "local" : "mod_" + pair.Key) + ".txt";
                    File.WriteAllText(Path.Combine(dir, file), ZonelessReportText(pair.Key, pair.Value, placed));
                }
                Mod.log.Info($"Zoneless asset reports written to {dir}");
            });
        }

        private const string kZonelessExplanation =
            "These growable buildings have no usable zone: their zone reference is empty or points at\n" +
            "something without zone data. Zoning never spawns them, and a placed copy can crash the\n" +
            "game: BuildingUpkeepSystem and other simulation systems read the zone of every building\n" +
            "without checking it.\n" +
            "Possible causes:\n" +
            "- the asset was published with no zone set (SpawnableBuilding.m_ZoneType is empty; the game\n" +
            "  then logs \"Trying to add null prefab in <asset>/SpawnableBuilding\");\n" +
            "- the zone comes from a separate zone mod that is not enabled.\n" +
            "Fix: if the buildings use a zone mod, enable it first; otherwise set the zone of each asset\n" +
            "in the editor and publish an update.\n";

        private string ZonelessReportText(string modId, List<Entity> assets, Dictionary<Entity, PrefabGroup> placed)
        {
            var text = new StringBuilder();
            text.AppendLine($"Crash Repair: building assets without a zone in {PackSources.Label(modId)}");
            if (modId.Length > 0)
                text.AppendLine(PackSources.PageUrl(modId));
            text.AppendLine();
            text.Append(kZonelessExplanation.Replace("\n", System.Environment.NewLine));
            text.AppendLine();
            text.AppendLine($"Assets ({assets.Count}):");
            foreach (Entity prefab in assets)
            {
                string count = placed.TryGetValue(prefab, out PrefabGroup group)
                    ? $" (placed in the current city: {group.m_Count})" : string.Empty;
                string kind = EntityManager.HasComponent<SignatureBuildingData>(prefab) ? " [signature building]" : string.Empty;
                text.AppendLine($"- {DescribePrefab(prefab)}{kind}{count}");
            }
            return text.ToString();
        }
    }
}
