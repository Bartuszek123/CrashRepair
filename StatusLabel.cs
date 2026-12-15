namespace CrashRepair
{
    /// <summary>
    /// Severity labels in front of the status lines shown in the options. Plain text:
    /// the options page renders no colour or markup. An empty line stays empty, so a
    /// step that has nothing to say still adds nothing.
    /// </summary>
    internal static class StatusLabel
    {
        /// <summary>Something that can crash the game is still in the save.</summary>
        public static string Severe(string text) => Prefix(kSevere, text);

        /// <summary>Leftovers that do not crash the game (requirements, statistics, power links).</summary>
        public static string Warning(string text) => Prefix(kWarning, text);

        public static string Fixed(string text) => Prefix(kFixed, text);

        public static string Ok(string text) => Prefix(kOk, text);

        public static string Info(string text) => Prefix(kInfo, text);

        /// <summary>A check or the repair itself failed.</summary>
        public static string Error(string text) => Prefix(kError, text);

        /// <summary>
        /// The one-line verdict over all status lines: the worst label among them
        /// decides. <paramref name="scan"/> tells a scan (nothing changed yet) from a
        /// finished repair.
        /// </summary>
        public static string Summary(string[] lines, bool scan)
        {
            bool Any(string label) => System.Array.Exists(lines, l => l.StartsWith(label));
            if (Any(kError))
                return Error("Something went wrong while checking this city. See Logs/CrashRepair.log.");
            if (Any(kSevere))
                return Severe(scan
                    ? "Found things that can crash the game. Press Repair now."
                    : "Not everything was repaired. Something that can crash the game is still in the city, see Details below. " + kSaveReminder);
            if (Any(kWarning))
                return Warning(scan
                    ? "Found nothing that can crash the game, only leftovers. Press Repair now to clean up what can be fixed."
                    : "Repaired, but some leftovers that do not crash the game are still there. " + kSaveReminder);
            if (Any(kFixed))
                return Fixed("Repaired. " + kSaveReminder);
            return Ok("This city looks good! Nothing to repair.");
        }

        // Shown after every repair, worded once.
        private const string kSaveReminder = "The repair only counts once you save, so save under a new name and keep the original as a backup.";

        private const string kSevere = "[SEVERE] ", kWarning = "[WARNING] ", kFixed = "[FIXED] ",
            kOk = "[OK] ", kInfo = "[INFO] ", kError = "[ERROR] ";

        private static string Prefix(string label, string text) =>
            string.IsNullOrEmpty(text) ? text : label + text;
    }
}
