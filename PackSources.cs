using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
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

        public enum State
        {
            /// <summary>Not in the mods cache: unsubscribed, or taken off Paradox Mods.</summary>
            Gone,
            /// <summary>In the mods cache but not active in the playset; leaves the same placeholders as a removed pack.</summary>
            Disabled,
            /// <summary>
            /// Active (its content prefab is live), so the asset itself was dropped from the
            /// pack and the save's requirement on the pack is legitimate.
            /// </summary>
            Trimmed
        }

        /// <summary>One pack with missing assets, and how much of the city uses them.</summary>
        public sealed class Pack
        {
            public string m_Id;
            public string m_Name;
            public State m_State;
            public int m_Assets;
            public int m_Objects;
        }

        /// <summary>
        /// The packs behind the missing prefabs, the ones with the most objects first.
        /// <paramref name="objectsOf"/> counts the placed objects of a prefab.
        /// </summary>
        public List<Pack> MissingPacks(System.Func<Entity, int> objectsOf)
        {
            var packs = new Dictionary<string, Pack>();
            HashSet<string> subscribed = null;
            foreach (Entity prefab in m_Verdicts.MissingPrefabs())
            {
                string id = ModIdOf(prefab, out Entity content);
                if (id.Length == 0)
                    continue;
                if (!packs.TryGetValue(id, out Pack pack))
                {
                    bool active = m_EntityManager.HasComponent<PrefabData>(content) && m_EntityManager.IsComponentEnabled<PrefabData>(content);
                    packs[id] = pack = new Pack
                    {
                        m_Id = id,
                        m_Name = NameOf(id),
                        m_State = active ? State.Trimmed
                            : (subscribed ??= SubscribedIds()).Contains(id) ? State.Disabled : State.Gone
                    };
                }
                pack.m_Assets++;
                pack.m_Objects += objectsOf(prefab);
            }
            return packs.Values.OrderByDescending(p => p.m_Objects).ThenBy(p => p.m_Id).ToList();
        }

        private static Dictionary<string, string> s_Names;

        /// <summary>
        /// The pack's title from the game's own cache of mod pages, or "mod &lt;id&gt;" when
        /// the player's cache does not know it. Read once per session, on first need.
        /// </summary>
        private static string NameOf(string id)
        {
            if (s_Names == null)
            {
                s_Names = new Dictionary<string, string>();
                Guard.Run("Reading the mod names", () =>
                {
                    string path = Path.Combine(ModsCache, "pdx_mods_cache.json");
                    if (!File.Exists(path))
                        return;
                    foreach (Match match in kNamePattern.Matches(File.ReadAllText(path)))
                        s_Names[match.Groups[1].Value] = Regex.Unescape(match.Groups[2].Value).Trim();
                });
            }
            return s_Names.TryGetValue(id, out string name) && name.Length > 0 ? name : "mod " + id;
        }

        // An item starts with its id and version; only plain string fields come before its displayName.
        private static readonly Regex kNamePattern = new Regex(
            @"""id"":""(\d+)"",""version"":""[^""]*""(?:,""\w+"":""(?:[^""\\]|\\.)*"")*?,""displayName"":""((?:[^""\\]|\\.)*)""",
            RegexOptions.CultureInvariant);

        private static string ModsCache => Path.Combine(EnvPath.kUserDataPath, ".cache", "Mods");

        /// <summary>The ids of the packs in the mods cache (folders named "&lt;id&gt;_&lt;version&gt;").</summary>
        private static HashSet<string> SubscribedIds()
        {
            var ids = new HashSet<string>();
            string root = Path.Combine(ModsCache, "pdx_mods");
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
