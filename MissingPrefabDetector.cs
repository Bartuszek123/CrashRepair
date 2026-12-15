using Game.Prefabs;
using Unity.Entities;

namespace CrashRepair
{
    /// <summary>
    /// The single detection rule for a broken prefab reference. A reference is
    /// "missing" when the target entity is gone entirely, or is an obsolete
    /// placeholder created by the game's ResolvePrefabsSystem for prefabs
    /// absent from the current session (PrefabData disabled, negative index,
    /// no managed PrefabBase behind it).
    /// </summary>
    internal static class MissingPrefabDetector
    {
        /// <summary>True when the entity carries PrefabData (a real prefab or a placeholder); Entity.Null is not one.</summary>
        public static bool IsPrefabEntity(EntityManager entityManager, Entity entity)
        {
            return entity != Entity.Null && entityManager.HasComponent<PrefabData>(entity);
        }

        /// <summary>
        /// The prefab is gone or is an obsolete placeholder. Entity.Null counts as
        /// missing here; <see cref="PrefabVerdicts.IsMissing"/> treats it as "no reference".
        /// </summary>
        public static bool IsMissing(EntityManager entityManager, PrefabSystem prefabSystem, Entity prefab)
        {
            if (!IsPrefabEntity(entityManager, prefab))
                return true;
            if (entityManager.IsComponentEnabled<PrefabData>(prefab))
                return false;
            if (entityManager.GetComponentData<PrefabData>(prefab).m_Index >= 0)
                return false;
            // Cross-check with the managed prefab registry: a real prefab always
            // has a PrefabBase; obsolete placeholders never do.
            return !prefabSystem.TryGetPrefab(prefab, out PrefabBase _);
        }
    }
}
