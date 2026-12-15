using System.Collections.Generic;
using System.IO;
using Colossal.Entities;
using Colossal.PSI.Environment;
using Game.Prefabs;
using Unity.Entities;

namespace CrashRepair
{
    /// <summary>
    /// Which Paradox Mods pack a prefab comes from, and what state that pack is in
    /// on this machine (removed, subscribed but disabled, or active but without
    /// the asset). A pack's assets name it through ModPrerequisiteData, whose
    /// content prefab is called "Mod:&lt;id&gt;".
    /// </summary>
    internal sealed class PackSources
    {
        private const string kModPrefix = "Mod:";

        private readonly EntityManager m_EntityManager;
        private readonly PrefabSystem m_PrefabSystem;
        private readonly PrefabVerdicts m_Verdicts;

        public PackSources(EntityManager entityManager, PrefabSystem prefabSystem, PrefabVerdicts verdicts)
        {
            m_EntityManager = entityManager;
            m_PrefabSystem = prefabSystem;
            m_Verdicts = verdicts;
        }

        /// <summary>
        /// The Paradox Mods id the prefab's asset was published under, or empty for a
        /// local or game asset. <paramref name="content"/> is the pack's content prefab
        /// (Entity.Null when there is none).
        /// </summary>
        public string ModIdOf(Entity prefab, out Entity content)
        {
            content = Entity.Null;
            if (!m_EntityManager.TryGetComponent(prefab, out ModPrerequisiteData mod))
                return string.Empty;
            content = mod.m_ContentPrerequisite;
            string name = m_PrefabSystem.GetPrefabName(content);
            return name.StartsWith(kModPrefix) ? name.Substring(kModPrefix.Length) : string.Empty;
        }

        /// <summary>How a report names the source of an asset.</summary>
        public static string Label(string modId) =>
            modId.Length == 0 ? "local assets (not from Paradox Mods)" : $"Paradox Mods {modId}";

        /// <summary>The pack's page on Paradox Mods.</summary>
        public static string PageUrl(string modId) => $"https://mods.paradoxplaza.com/mods/{modId}/Windows";

        /// <summary>
        /// Sorts the packs behind the missing prefabs: <paramref name="disabled"/>
        /// are still subscribed (their folder is in the mods cache) but not active in
        /// the playset, and leave exactly the same placeholders as a removed pack;
        /// <paramref name="trimmed"/> are active (their content prefab is live), so
        /// the asset itself was dropped from the pack and the save's requirement on
        /// the pack is legitimate.
        /// </summary>
        public void States(out List<string> disabled, out List<string> trimmed)
        {
            disabled = new List<string>();
            trimmed = new List<string>();
            var seen = new HashSet<string>();
            HashSet<string> subscribed = null;
            foreach (Entity prefab in m_Verdicts.MissingPrefabs())
            {
                string id = ModIdOf(prefab, out Entity content);
                if (id.Length == 0 || !seen.Add(id))
                    continue;
                if (m_EntityManager.HasComponent<PrefabData>(content) && m_EntityManager.IsComponentEnabled<PrefabData>(content))
                    trimmed.Add(id);
                else if ((subscribed ??= SubscribedIds()).Contains(id))
                    disabled.Add(id);
            }
        }

        /// <summary>The ids of the packs in the mods cache (folders named "&lt;id&gt;_&lt;version&gt;").</summary>
        private static HashSet<string> SubscribedIds()
        {
            var ids = new HashSet<string>();
            string root = Path.Combine(EnvPath.kUserDataPath, ".cache", "Mods", "pdx_mods");
            if (!Directory.Exists(root))
                return ids;
            foreach (string dir in Directory.GetDirectories(root))
            {
                string name = Path.GetFileName(dir);
                int separator = name.IndexOf('_');
                if (separator > 0)
                    ids.Add(name.Substring(0, separator));
            }
            return ids;
        }
    }
}
