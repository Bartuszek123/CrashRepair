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

        /// <summary>Something that can crash the game and that this mod can only report.</summary>
        public static string Unrepairable(string text) => Prefix(kUnrepairable, text);

        /// <summary>The city was opened before every asset was there; only loading it again helps.</summary>
        public static string Reload(string text) => Prefix(kReload, text);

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
            bool Any(string label) => AnyLine(lines, label);
            if (Any(kError))
                return Error("Something went wrong while checking this city. See Logs/CrashRepair.log.");
            if (AnyReload(lines))
                return Severe("This city was opened before all mods had added their assets. Nothing was removed. Load it again from the main menu.");
            if (AnySevere(lines))
                return Severe(scan
                    ? "Found things that can crash the game. Press Repair now."
                    : "Not everything was repaired. Something that can crash the game is still in the city, see Details below. " + kSaveReminder);
            if (Any(kUnrepairable))
                return Severe("Found something that can crash the game, but this mod cannot repair it yet. See Details below." + (scan ? string.Empty : " " + kSaveReminder));
            if (Any(kWarning))
                return Warning(scan
                    ? "Found nothing that can crash the game, only leftovers. Press Repair now to clean up what can be fixed."
                    : "Repaired, but some leftovers that do not crash the game are still there. " + kSaveReminder);
            if (Any(kFixed))
                return Fixed("Repaired. " + kSaveReminder);
            return Ok("This city looks good! Nothing to repair.");
        }

        /// <summary>True when something that can crash the game and that a repair can remove is among the status lines.</summary>
        public static bool AnySevere(string[] lines) =>
            System.Array.Exists(lines, l => l.StartsWith(kSevere) && !l.StartsWith(kUnrepairable) && !l.StartsWith(kReload));

        /// <summary>True when the city has to be loaded again before anything can be repaired.</summary>
        public static bool AnyReload(string[] lines) => AnyLine(lines, kReload);

        /// <summary>True when a check failed, so nobody knows what is in the city.</summary>
        public static bool AnyError(string[] lines) => AnyLine(lines, kError);

        private static bool AnyLine(string[] lines, string label) =>
            System.Array.Exists(lines, l => l.StartsWith(label));

        // Shown after every repair, worded once.
        private const string kSaveReminder = "The repair only counts once you save, so save under a new name and keep the original as a backup.";

        private const string kSevere = "[SEVERE] ", kWarning = "[WARNING] ", kFixed = "[FIXED] ",
            kReload = kSevere + "Load this city again: ",
            kUnrepairable = kSevere + "Cannot be repaired by this mod yet: ",
            kOk = "[OK] ", kInfo = "[INFO] ", kError = "[ERROR] ";

        private static string Prefix(string label, string text) =>
            string.IsNullOrEmpty(text) ? text : label + text;
    }
}
