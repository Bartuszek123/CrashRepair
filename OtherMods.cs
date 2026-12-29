using System;
using System.Linq;
using System.Reflection;

namespace CrashRepair
{
    /// <summary>
    /// The two mods that decide whether an asset is really missing, asked by reflection:
    /// neither is a dependency, and any change on their side only turns the answer to "no".
    /// </summary>
    internal static class OtherMods
    {
        /// <summary>Whether Extra Assets Importer (PDX 80529) is still adding assets.</summary>
        public static bool isImporting => Ask(() =>
            Find("ExtraAssetsImporter", "ExtraAssetsImporter.AssetImporter.AssetsImporterManager")
                ?.GetProperty("IsImporting", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is bool importing && importing);

        /// <summary>
        /// Whether Asset Migration Utility (PDX 127507) can give objects their asset back. It
        /// does so once, when a city has finished loading, and again when its "run once"
        /// button is pressed.
        /// </summary>
        public static bool canMigrate => Ask(() => MigrationSettings(out PropertyInfo run) is object settings && run != null
            && settings.GetType().GetProperty("IsEnabled")?.GetValue(settings) is bool enabled && enabled);

        /// <summary>Presses that button. Returns false when it could not.</summary>
        public static bool Migrate() => Ask(() =>
        {
            object settings = MigrationSettings(out PropertyInfo run);
            if (settings == null || run == null)
                return false;
            run.SetValue(settings, true);
            return true;
        });

        private static object MigrationSettings(out PropertyInfo run)
        {
            object settings = Find("AssetMigrationUtility", "AssetMigrationUtility.Mod")
                ?.GetField("m_Setting", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            run = settings?.GetType().GetProperty("RunOnce");
            return settings;
        }

        // The last one loaded: a mod updated during the session leaves its old assembly behind.
        private static Type Find(string assembly, string type) =>
            AppDomain.CurrentDomain.GetAssemblies().LastOrDefault(a => a.GetName().Name == assembly)?.GetType(type);

        private static bool Ask(Func<bool> question)
        {
            try
            {
                return question();
            }
            catch (Exception ex)
            {
                Mod.log.Warn($"Another mod could not be asked: {ex.Message}");
                return false;
            }
        }
    }
}
