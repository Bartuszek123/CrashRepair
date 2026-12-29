using System.Collections.Generic;
using System.Linq;
using Game;
using Game.Common;
using Game.SceneFlow;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using UnityEngine.Scripting;

namespace CrashRepair
{
    /// <summary>
    /// Runs every repair that changes the world, in a running game. Registered in
    /// the PreTool phase: the ToolSystem runs it before PostTool, where the game's
    /// SubElementDeleteSystem cascades a deleted owner's sub-nets, lots, routes and
    /// vehicles, and before the Modification phases that clean every other
    /// owner-side reference, so a Deleted tag set here travels the same frame as
    /// a bulldozed object's. Triggered by the "Repair now" button, or scheduled by
    /// <see cref="LoadScanSystem"/> a few frames after loading, once the net
    /// search tree has been rebuilt. Disabled until scheduled; disables itself
    /// again afterwards.
    /// </summary>
    public partial class RepairRunSystem : RepairSystemBase
    {
        /// <summary>Frames between the end of the loading screen and a run scheduled by the load.</summary>
        public const int kLoadDelayFrames = 2;

        private RepairOptions m_Options;
        private bool m_RebuildOnly;
        private bool m_FromButton;
        private int m_Countdown;
        private bool m_FinishPending;
        private ToolSystem m_ToolSystem;
        private DefaultToolSystem m_DefaultTool;
        private ScanNoticeSystem m_Notice;

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            m_ToolSystem = World.GetOrCreateSystemManaged<ToolSystem>();
            m_DefaultTool = World.GetOrCreateSystemManaged<DefaultToolSystem>();
            m_Notice = World.GetOrCreateSystemManaged<ScanNoticeSystem>();
            Enabled = false;
        }

        /// <summary>
        /// Queues only the rebuild of the roads whose junction was restored while loading,
        /// for a load without the automatic repair.
        /// </summary>
        public void ScheduleRebuild(int delayFrames)
        {
            Arm(delayFrames);
            m_RebuildOnly = true;
        }

        /// <summary>
        /// Queues a repair with <paramref name="options"/>; it runs <paramref name="delayFrames"/>
        /// frames after any loading screen has ended.
        /// </summary>
        public void Schedule(RepairOptions options, int delayFrames)
        {
            Arm(delayFrames);
            m_RebuildOnly = false;
            m_FromButton = false;
            m_Options = options;
        }

        /// <summary>
        /// The player pressed Repair now: runs on the next frame, and in a city that was opened
        /// before every asset was there the player is asked whether to repair it anyway.
        /// </summary>
        public void ScheduleFromButton(RepairOptions options)
        {
            Schedule(options, 0);
            m_FromButton = true;
        }

        /// <summary>Drops whatever was queued for the previous city; its follow-up means nothing in the next one.</summary>
        public void Cancel()
        {
            m_FinishPending = false;
            Enabled = false;
        }

        private void Arm(int delayFrames)
        {
            // A follow-up still owed by the previous run must not be lost.
            if (m_FinishPending)
                FinishRepair();
            m_Countdown = delayFrames;
            m_FinishPending = false;
            Enabled = true;
        }

        [Preserve]
        protected override void OnUpdate()
        {
            // A run scheduled at load waits for the loading screen to end; the frame
            // countdown starts only then.
            if (GameManager.instance.isGameLoading)
                return;
            if (!GameManager.instance.gameMode.IsGame())
            {
                // Left the city: a follow-up owed to it must not run on the next one.
                m_FinishPending = false;
                Enabled = false;
                return;
            }
            if (m_FinishPending)
            {
                // The entities deleted last frame are gone now, so the statistics
                // rebuilt here count only what remains.
                FinishRepair();
                m_FinishPending = false;
                Enabled = false;
                return;
            }
            if (m_Countdown-- > 0)
                return;
            if (m_RebuildOnly)
            {
                RebuildRestoredJunctions();
                Enabled = false;
                return;
            }
            // A road or object tool still holds Temp copies of the originals from the
            // previous frame; switching to the default tool makes ToolSystem discard
            // them this frame, before anything is deleted.
            if (!m_Options.isScan)
                m_ToolSystem.activeTool = m_DefaultTool;
            m_FinishPending = RunRepair(m_Options);
            if (!m_FinishPending)
                Enabled = false;
            if (StatusLabel.AnyReload(Mod.lastScanLines))
            {
                // Also after a repair: it did not touch such a city.
                if (m_FromButton)
                    m_Notice.Schedule(ScanNoticeSystem.Notice.RepairAnyway);
                else if (Mod.settings.ShowScanNotice || m_Notice.playerWaits)
                    m_Notice.Schedule(ScanNoticeSystem.Notice.Reload);
            }
            else if (m_Options.isScan)
                FollowUpScan();
            else if (m_Notice.playerWaits)
                m_Notice.Schedule(ScanNoticeSystem.Notice.AssetsBack);
        }

        /// <summary>
        /// What follows a scan without the automatic repair: the rebuild of roads whose junction
        /// was restored, and the notice to the player.
        /// </summary>
        public void FollowUpScan()
        {
            // With something in the city that can crash the game (a broken road, a street
            // tree without an asset) the rebuild waits for a repair: it reads the data of
            // everything around the road unchecked.
            bool crashRisk = StatusLabel.AnySevere(Mod.lastScanLines);
            if (m_LostJunctions.hasPendingRebuild)
            {
                if (!crashRisk && !StatusLabel.AnyError(Mod.lastScanLines))
                    ScheduleRebuild(kLoadDelayFrames);
                else
                    Mod.SetStatus(Mod.lastScanLines.Prepend(StatusLabel.Warning(
                        "The traffic lanes at the roads that got a junction again are not built yet. Press Repair now before you save this city, otherwise you have to rebuild those roads by hand.")).ToArray(), scan: true);
            }
            if (crashRisk && Mod.settings.ShowScanNotice)
                m_Notice.Schedule(ScanNoticeSystem.Notice.CrashRisk);
            else if (m_Notice.playerWaits)
                m_Notice.Schedule(ScanNoticeSystem.Notice.AssetsBack);
        }

        /// <summary>Marks the roads around the restored junctions Updated, so the game builds their lanes.</summary>
        private void RebuildRestoredJunctions()
        {
            Guard.Run("Rebuilding restored junctions", () =>
            {
                var roads = new HashSet<Entity>(m_LostJunctions.TakeRebuild());
                if (roads.Count == 0)
                    return;
                AddSurroundings(roads);
                using var array = new NativeArray<Entity>(roads.ToArray(), Allocator.Temp);
                EntityManager.AddComponent<Updated>(array);
                Mod.log.Info($"{roads.Count} roads and junctions marked for rebuilding after their junction was restored");
            });
        }
    }
}
