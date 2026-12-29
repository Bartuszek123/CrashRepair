using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Colossal.Entities;
using Colossal.PSI.Environment;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;

namespace CrashRepair
{
    public abstract partial class RepairSystemBase
    {
        /// <summary>Logs the outcome of the instance scan or repair, writes the CSV, returns the status sentence.</summary>
        private string Report(int scanned, Dictionary<Entity, PrefabGroup> broken, string action)
        {
            var csv = new StringBuilder();
            csv.AppendLine("prefab_id;instance_count;sample_entity;sample_components");
            if (broken.Count == 0)
            {
                // Written empty too: a file left from another city would mislead whoever reads it.
                WriteReport(kObjectsCsv, csv);
                Mod.log.Info($"Scan done: {scanned} instances checked, no instance references a missing prefab.");
                return $"{scanned:N0} objects checked, nothing broken found.";
            }

            int total = broken.Values.Sum(g => g.m_Count);
            Mod.log.Warn($"Scan done: {scanned} instances checked, {total} instances have broken prefab references to {broken.Count} prefabs, missing or of the wrong kind ({action}):");

            const int kLoggedPrefabs = 200;
            int logged = 0;
            foreach (var pair in broken.OrderByDescending(p => p.Value.m_Count))
            {
                string id = DescribePrefab(pair.Key);
                string components = DescribeComponents(pair.Value.m_Sample);
                if (logged < kLoggedPrefabs)
                {
                    Mod.log.Warn($"  {id}: {pair.Value.m_Count} instances (sample {pair.Value.m_Sample.Index}, components: {components})");
                    logged++;
                }
                csv.AppendLine($"{id};{pair.Value.m_Count};{EntityLabel(pair.Value.m_Sample)};{components}");
            }
            if (broken.Count > kLoggedPrefabs)
                Mod.log.Warn($"  … and {broken.Count - kLoggedPrefabs} more (see the CSV)");
            WriteReport(kObjectsCsv, csv);
            return $"{total:N0} broken objects found in {scanned:N0} checked, from {broken.Count} missing or mixed-up assets. {action}.";
        }

        /// <summary>Logs a summary and writes the secondary reference rows to CSV; returns one status line per outcome.</summary>
        private List<string> ReportSecondary(RunState run)
        {
            bool scan = run.m_Options.isScan;
            var parts = new List<string>();
            var csv = new StringBuilder();
            csv.AppendLine("kind;holder_entity;prefab_id;action");
            if (m_Secondary.rows.Count > 0 || m_Secondary.failedKinds.Count > 0)
                Mod.log.Warn($"Secondary references to missing prefabs: {m_Secondary.Summary()}");
            foreach (SecondaryReferences.Row row in m_Secondary.rows)
            {
                string prefab = DescribePrefab(row.m_Prefab);
                csv.AppendLine($"{row.m_Kind};{EntityLabel(row.m_Holder)};{prefab};{row.m_Action}");
                Detail($"{row.m_Kind} on {row.m_Holder.Index} → {prefab}: {row.m_Action}");
            }
            foreach (string kind in m_Secondary.failedKinds)
                Mod.log.Warn($"Secondary reference kind '{kind}' failed, see the error above");
            WriteReport(kSecondaryCsv, csv);

            string repaired = m_Secondary.Summary(SecondaryReferences.Outcome.Repaired);
            if (repaired.Length > 0)
                parts.Add(StatusLabel.Fixed($"Also repaired: {repaired}."));
            string pending = m_Secondary.Summary(SecondaryReferences.Outcome.Pending);
            if (pending.Length > 0)
            {
                System.Func<string, string> label = m_Secondary.pendingCrashRisk ? StatusLabel.Severe : StatusLabel.Warning;
                parts.Add(label(scan
                    ? $"Other leftovers of missing content: {pending}. These can be fixed."
                    : $"Not repaired, the option is off: {pending}."));
            }
            string unfixable = m_Secondary.Summary(SecondaryReferences.Outcome.NotFixable);
            if (unfixable.Length > 0)
                parts.Add(StatusLabel.Warning($"Cannot be repaired: {unfixable}. The \"missing content\" warning in the load menu stays."));
            if (m_Secondary.failedKinds.Count > 0)
                parts.Add(StatusLabel.Error($"These checks failed: {string.Join(", ", m_Secondary.failedKinds)}. See Logs/CrashRepair.log."));
            return parts;
        }

        /// <summary>
        /// Which packs the missing content comes from and what a repair would remove of
        /// each, so the player can enable or subscribe to a pack first. One status line
        /// per pack state; the log and the page of links (<see cref="Mod.missingPacksPage"/>)
        /// list every pack.
        /// </summary>
        private List<string> ReportPacks(RunState run)
        {
            var lines = new List<string>();
            List<PackSources.Pack> packs = m_Packs.MissingPacks(
                prefab => run.m_Broken.TryGetValue(prefab, out PrefabGroup group) ? group.m_Count : 0);
            foreach (PackSources.Pack pack in packs)
                Mod.log.Warn($"Missing content of {pack.m_Name} ({pack.m_State}): {pack.m_Assets} assets, {pack.m_Objects} objects in the city, {PackSources.PageUrl(pack.m_Id)}");
            WritePackPage(packs);

            void Line(PackSources.State state, string text, string advice)
            {
                List<PackSources.Pack> some = packs.Where(p => p.m_State == state).ToList();
                if (some.Count == 0)
                    return;
                const int kNamed = 5;
                string names = string.Join(", ", some.Take(kNamed).Select(p => $"{p.m_Name} ({p.m_Objects:N0} objects)"));
                if (some.Count > kNamed)
                    names += $" and {some.Count - kNamed} more";
                lines.Add(StatusLabel.Info($"{text}: {names}. {advice}"));
            }

            Line(PackSources.State.Disabled, "Packs that seem to be only disabled in your playset", "Enable them before you repair if you want to keep their objects.");
            Line(PackSources.State.Gone, "Packs you no longer have", "Subscribe to them again before you repair if you want to keep their objects.");
            Line(PackSources.State.Trimmed, "Packs you have enabled that no longer contain some of their assets", "The pack author removed or renamed them, so there is nothing to subscribe to.");
            return lines;
        }

        /// <summary>A local web page with a link to every pack; removed when nothing is missing, so it never shows another city.</summary>
        private void WritePackPage(List<PackSources.Pack> packs)
        {
            Mod.missingPacksPage = null;
            Guard.Run("Writing the missing packs page", () =>
            {
                if (packs.Count == 0)
                {
                    if (Directory.Exists(ReportFolder()))
                        File.Delete(Path.Combine(ReportFolder(), kPacksPage));
                    return;
                }
                var html = new StringBuilder();
                html.AppendLine("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Crash Repair: missing packs</title>");
                html.AppendLine("<style>body{font:16px sans-serif;margin:2em;max-width:60em}td,th{padding:.4em 1em .4em 0;text-align:left}</style></head><body>");
                html.AppendLine("<h1>Missing packs</h1><p>The last scanned city uses assets of these packs, but the game could not find them. A repair removes their objects.</p>");
                html.AppendLine("<table><tr><th>Pack</th><th>State</th><th>Missing assets</th><th>Objects in the city</th></tr>");
                foreach (PackSources.Pack pack in packs)
                {
                    string state = pack.m_State == PackSources.State.Disabled ? "Disabled in your playset"
                        : pack.m_State == PackSources.State.Trimmed ? "Enabled, but these assets are no longer in it" : "Not installed";
                    html.AppendLine($"<tr><td><a href=\"{PackSources.PageUrl(pack.m_Id)}\">{System.Security.SecurityElement.Escape(pack.m_Name)}</a></td><td>{state}</td><td>{pack.m_Assets}</td><td>{pack.m_Objects}</td></tr>");
                }
                html.AppendLine("</table></body></html>");
                Mod.missingPacksPage = WriteReport(kPacksPage, html);
            });
        }

        /// <summary>Names the placeholders nothing here accounts for; says so instead of promising a clean save.</summary>
        private string ReportUnhandled()
        {
            // An asset added after the load keeps its placeholder until the next one, used or not.
            List<Entity> unhandled = m_Secondary.Unhandled().Where(p => !IsRegisteredNow(p)).ToList();
            if (unhandled.Count == 0)
                return string.Empty;

            string names = string.Join(" | ", unhandled.Select(DescribePrefab));
            Mod.log.Warn($"{unhandled.Count} missing prefabs are referenced by data this mod does not handle: {names}");
            return StatusLabel.Warning($"{unhandled.Count} missing assets are still used by something this mod cannot repair (see log). The \"missing content\" warning in the load menu may stay.");
        }

        private const string kObjectsCsv = "missing_prefabs_report.csv";
        private const string kSecondaryCsv = "secondary_references_report.csv";
        private const string kPacksPage = "missing_packs.html";

        /// <summary>The report folder as the player sees it, relative to the game's user data folder.</summary>
        private const string kReportFolderLabel = "ModsData/" + nameof(CrashRepair);

        private static string ReportFolder() => Path.Combine(EnvPath.kUserDataPath, "ModsData", nameof(CrashRepair));

        /// <summary>Writes a file into the report folder; returns its path, or null when that failed.</summary>
        private static string WriteReport(string fileName, StringBuilder text)
        {
            string path = Path.Combine(ReportFolder(), fileName);
            return Guard.Run($"Writing {fileName}", () =>
            {
                Directory.CreateDirectory(ReportFolder());
                File.WriteAllText(path, text.ToString());
                Mod.log.Info($"Report written to {path}");
            }) ? path : null;
        }

        private string PrefabOf(Entity entity) =>
            EntityManager.TryGetComponent(entity, out PrefabRef prefabRef) ? DescribePrefab(prefabRef.m_Prefab) : "?";

        private string DescribePrefab(Entity prefab) => m_Verdicts.Describe(prefab);

        /// <summary>Index:Version, the form the CSVs use to identify an entity.</summary>
        private static string EntityLabel(Entity entity) => $"{entity.Index}:{entity.Version}";

        private string DescribeComponents(Entity entity)
        {
            using var types = EntityManager.GetComponentTypes(entity, Allocator.Temp);
            return string.Join(",", types.ToArray()
                .Select(t => t.GetManagedType()?.Name ?? "?")
                .OrderBy(n => n));
        }

        /// <summary>
        /// The status lines of the instance scan. Called when every step has queued its
        /// deletions, so the label tells the outcome: anything broken that stays in the
        /// save can still crash the game.
        /// </summary>
        private IEnumerable<string> ReportObjects(RunState run)
        {
            bool remove = run.m_Options.Has(RepairOption.BrokenObjects);
            string fate = remove ? "These are removed and their occupants move out" : "If removed, their occupants move out";
            int staying = StayingBroken(run);
            System.Func<string, string> label = run.m_Broken.Count == 0 ? StatusLabel.Ok
                : staying == 0 ? StatusLabel.Fixed : StatusLabel.Severe;
            return new[]
            {
                label(Report(run.m_Scanned, run.m_Broken, ObjectAction(run, staying))),
                label(ReportWrongKind(run.m_Broken)),
                run.m_KeptObjects == 0 ? string.Empty
                    : StatusLabel.Severe($"{run.m_KeptObjects} broken objects with their own roads or paths were kept. Removing them is not safe while a broken junction stays in the city."),
                StatusLabel.Info(run.m_Occupied == 0 ? string.Empty
                    : $"{run.m_Occupied} of them are buildings with residents or companies inside. {fate}.")
            };
        }

        /// <summary>
        /// The status line for the broken groups whose prefab is not missing: installed
        /// assets of the wrong kind (<see cref="PrefabVerdicts.IsBroken(Entity, Entity, PrefabVerdicts.Kind, out Entity)"/>) and empty road
        /// containers (group key Entity.Null).
        /// </summary>
        private string ReportWrongKind(Dictionary<Entity, PrefabGroup> broken)
        {
            var wrongKind = broken.Where(p => p.Key != Entity.Null && !m_Verdicts.IsMissing(p.Key)).ToList();
            broken.TryGetValue(Entity.Null, out PrefabGroup empty);
            var parts = new List<string>();
            if (wrongKind.Count > 0)
            {
                int total = wrongKind.Sum(p => p.Value.m_Count);
                Mod.log.Warn($"{wrongKind.Count} of the assets above are installed but of the wrong kind for the {total} objects using them (listed in the CSV with the others)");
                string names = string.Join(", ", wrongKind.OrderByDescending(p => p.Value.m_Count).Take(3).Select(p => DescribePrefab(p.Key)));
                parts.Add($"{total:N0} of them use an asset that is installed but does not fit them ({names})");
            }
            if (empty.m_Count > 0)
                parts.Add($"{empty.m_Count:N0} are fence or marking lines with nothing in them");
            if (parts.Count == 0)
                return string.Empty;
            return string.Join(" and ", parts) + ". These can crash the game when you build or bulldoze next to them, so they count as broken.";
        }

        /// <summary>What happened to the broken objects and roads, for the status line; <paramref name="staying"/> of them are left in the save.</summary>
        private static string ObjectAction(RunState run, int staying)
        {
            if (run.m_Reload)
                return "Not removed, some may be back after you load the city again";
            if (run.m_Options.isScan)
                return "These can be removed";
            if (staying == 0)
                return "All removed";
            if (!run.m_Options.Has(RepairOption.BrokenObjects))
                return "Not removed, the option is off";
            return $"Removed, except {staying:N0} that could not be removed safely";
        }

        // Per-run detail log (one line per repaired road, junction, building, …),
        // capped so a huge save cannot flood the log; the CSVs stay complete.
        private const int kMaxDetailLines = 500;

        private int m_DetailLines;

        private void Detail(string message)
        {
            if (m_DetailLines < kMaxDetailLines)
                Mod.log.Info("  " + message);
            else if (m_DetailLines == kMaxDetailLines)
                Mod.log.Info($"  … further details omitted after {kMaxDetailLines} lines (see the CSV reports)");
            m_DetailLines++;
        }
    }
}
