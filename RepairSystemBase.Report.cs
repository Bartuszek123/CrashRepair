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
            if (broken.Count == 0)
            {
                Mod.log.Info($"Scan done: {scanned} instances checked, no instance references a missing prefab.");
                return $"{scanned:N0} objects checked, nothing broken found.";
            }

            int total = broken.Values.Sum(g => g.m_Count);
            Mod.log.Warn($"Scan done: {scanned} instances checked, {total} instances have broken prefab references to {broken.Count} prefabs, missing or of the wrong kind ({action}):");

            const int kLoggedPrefabs = 200;
            int logged = 0;
            var csv = new StringBuilder();
            csv.AppendLine("prefab_id;instance_count;sample_entity;sample_components");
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
            WriteCsv("missing_prefabs_report.csv", csv);
            return $"{total:N0} broken objects found in {scanned:N0} checked, from {broken.Count} missing or mixed-up assets. {action}.";
        }

        /// <summary>Logs a summary and writes the secondary reference rows to CSV; returns one status line per outcome.</summary>
        private List<string> ReportSecondary(RunState run)
        {
            bool scan = run.m_Options.isScan;
            var parts = new List<string>();
            if (m_Secondary.rows.Count == 0 && m_Secondary.failedKinds.Count == 0)
                return parts;

            Mod.log.Warn($"Secondary references to missing prefabs: {m_Secondary.Summary()}");
            var csv = new StringBuilder();
            csv.AppendLine("kind;holder_entity;prefab_id;action");
            foreach (SecondaryReferences.Row row in m_Secondary.rows)
            {
                string prefab = DescribePrefab(row.m_Prefab);
                csv.AppendLine($"{row.m_Kind};{EntityLabel(row.m_Holder)};{prefab};{row.m_Action}");
                Detail($"{row.m_Kind} on {row.m_Holder.Index} → {prefab}: {row.m_Action}");
            }
            foreach (string kind in m_Secondary.failedKinds)
                Mod.log.Warn($"Secondary reference kind '{kind}' failed, see the error above");
            WriteCsv("secondary_references_report.csv", csv);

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
        /// Tells the player when the "missing" content is merely disabled in the
        /// playset, or when it was dropped from a pack that is still installed.
        /// </summary>
        private List<string> ReportPackStates()
        {
            var lines = new List<string>();
            m_Packs.States(out List<string> disabled, out List<string> trimmed);
            if (disabled.Count > 0)
            {
                Mod.log.Warn($"Missing content belongs to subscribed but disabled packs: {string.Join(", ", disabled)}");
                lines.Add(StatusLabel.Info($"{disabled.Count} of the missing packs are only disabled in your playset (ids {string.Join(", ", disabled)}). Enable them before you repair if you want to keep their content."));
            }
            if (trimmed.Count > 0)
            {
                Mod.log.Warn($"Missing assets were removed from packs that are still installed and enabled: {string.Join(", ", trimmed)}");
                lines.Add(StatusLabel.Info($"Some missing assets are from packs you still have enabled (ids {string.Join(", ", trimmed)}). The pack author removed or renamed them, so there is nothing to subscribe to."));
            }
            return lines;
        }

        /// <summary>Names the placeholders nothing here accounts for; says so instead of promising a clean save.</summary>
        private string ReportUnhandled()
        {
            List<Entity> unhandled = m_Secondary.Unhandled();
            if (unhandled.Count == 0)
                return string.Empty;

            string names = string.Join(" | ", unhandled.Select(DescribePrefab));
            Mod.log.Warn($"{unhandled.Count} missing prefabs are referenced by data this mod does not handle: {names}");
            return StatusLabel.Warning($"{unhandled.Count} missing assets are still used by something this mod cannot repair (see log). The \"missing content\" warning in the load menu may stay.");
        }

        /// <summary>The report folder as the player sees it, relative to the game's user data folder.</summary>
        private const string kReportFolderLabel = "ModsData/" + nameof(CrashRepair);

        private static string ReportFolder() => Path.Combine(EnvPath.kUserDataPath, "ModsData", nameof(CrashRepair));

        private void WriteCsv(string fileName, StringBuilder csv)
        {
            Guard.Run($"Writing {fileName}", () =>
            {
                string dir = ReportFolder();
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, fileName);
                File.WriteAllText(path, csv.ToString());
                Mod.log.Info($"CSV report written to {path}");
            });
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
