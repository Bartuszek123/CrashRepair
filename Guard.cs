namespace CrashRepair
{
    /// <summary>
    /// Runs one independent part of a repair so that its failure is logged and
    /// reported without aborting the parts that do not depend on it.
    /// </summary>
    internal static class Guard
    {
        /// <summary>Returns false (after logging) when <paramref name="action"/> threw.</summary>
        public static bool Run(string what, System.Action action)
        {
            try
            {
                action();
                return true;
            }
            catch (System.Exception ex)
            {
                Mod.log.Error($"{what} failed: {ex}");
                return false;
            }
        }
    }
}
