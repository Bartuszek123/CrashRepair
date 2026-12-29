using Colossal.Entities;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Unity.Entities;

namespace CrashRepair
{
    internal static class EntityChecks
    {
        /// <summary>An entity that exists and is not already on its way out.</summary>
        public static bool IsLive(this EntityManager entityManager, Entity entity) =>
            entity != Entity.Null && entityManager.Exists(entity) && !entityManager.HasComponent<Deleted>(entity);

        /// <summary>
        /// Whether a segment's end or attached node is not a junction (anymore): the test
        /// ConnectedEdgeSystem makes before it logs "Start node has no ConnectedEdge".
        /// </summary>
        public static bool IsLostNode(this EntityManager entityManager, Entity node) =>
            !entityManager.Exists(node) || !entityManager.HasBuffer<ConnectedEdge>(node);

        /// <summary>
        /// Gives a junction the LocalConnect tag its road type calls for, or takes it away.
        /// The tag lets a path or driveway attach to a road beside it. It is not part of the
        /// junction archetype: GenerateNodesSystem.cs:1528-1540 adds it by the same rule.
        /// </summary>
        public static void SyncLocalConnect(this EntityManager entityManager, Entity node, Entity prefab)
        {
            bool present = entityManager.HasComponent<LocalConnect>(node);
            bool wanted = entityManager.TryGetComponent(prefab, out LocalConnectData data)
                && ((data.m_Flags & LocalConnectFlags.ExplicitNodes) == 0
                    || (present && ((data.m_Flags & LocalConnectFlags.KeepOpen) != 0 || entityManager.IsAttached(node))));
            if (wanted && !present)
                entityManager.AddComponent<LocalConnect>(node);
            else if (!wanted && present)
                entityManager.RemoveComponent<LocalConnect>(node);
        }

        /// <summary>Whether a road passes through the junction without ending there.</summary>
        private static bool IsAttached(this EntityManager entityManager, Entity node)
        {
            if (!entityManager.TryGetBuffer(node, true, out DynamicBuffer<ConnectedEdge> edges))
                return false;
            foreach (ConnectedEdge connected in edges)
            {
                if (entityManager.TryGetComponent(connected.m_Edge, out Edge ends) && ends.m_Start != node && ends.m_End != node)
                    return true;
            }
            return false;
        }
    }
}
