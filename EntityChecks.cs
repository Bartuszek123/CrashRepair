using Game.Common;
using Unity.Entities;

namespace CrashRepair
{
    internal static class EntityChecks
    {
        /// <summary>An entity that exists and is not already on its way out.</summary>
        public static bool IsLive(this EntityManager entityManager, Entity entity) =>
            entity != Entity.Null && entityManager.Exists(entity) && !entityManager.HasComponent<Deleted>(entity);
    }
}
