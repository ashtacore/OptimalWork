using System;
using System.Collections.Generic;
using OptimalWork.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace OptimalWork.RimWorld;

internal sealed class BaselineProposalReviewWindow : Window
{
    private const float RowHeight = 52f;
    private const float ButtonHeight = 28f;
    private const float ActionWidth = 66f;
    private const float Gap = 6f;

    private readonly Map map;
    private readonly OptimalWorkMapComponent component;
    private readonly Dictionary<int, Pawn> mapPawns = new();
    private Vector2 scrollPosition;

    internal BaselineProposalReviewWindow(Map map, OptimalWorkMapComponent component)
    {
        this.map = map;
        this.component = component;
        doCloseX = true;
        closeOnAccept = false;
        absorbInputAroundWindow = true;
    }

    public override Vector2 InitialSize => new(Math.Min(700f, UI.screenWidth), Math.Min(500f, UI.screenHeight));

    public override void DoWindowContents(Rect rect)
    {
        var previousColor = GUI.color;
        var previousFont = Text.Font;
        var previousAnchor = Text.Anchor;
        try
        {
            GUI.color = Color.white;
            Text.Font = GameFont.Medium;
            Text.Anchor = TextAnchor.UpperLeft;
            Widgets.Label(new Rect(0f, 0f, rect.width - 30f, 32f), "Baseline priority proposals");

            var proposals = component.PendingBaselineProposals;
            if (proposals.Count > 0 && !component.EffectivePolicy.CanRecommend(AutomationCategory.BaselinePriorities))
                proposals.Clear();
            bool manualPriorities = Find.PlaySettings.useWorkPriorities;
            Text.Font = GameFont.Small;
            if (!manualPriorities)
                Widgets.Label(new Rect(0f, 36f, rect.width, 28f), "Enable manual priorities in the Work tab to apply proposals.");

            mapPawns.Clear();
            if (manualPriorities && proposals.Count > 0 && map == Find.CurrentMap)
            {
                using var spawnedPawns = SnapshotListPool<Pawn>.RentCopy(map.mapPawns.AllPawnsSpawned);
                foreach (Pawn pawn in spawnedPawns)
                {
                    if (!pawn.Dead && pawn.Faction == Faction.OfPlayer && pawn.workSettings is { EverWork: true })
                        mapPawns[pawn.thingIDNumber] = pawn;
                }
            }

            float footerY = rect.height - ButtonHeight;
            var applyAll = new Rect(0f, footerY, 96f, ButtonHeight);
            if (Widgets.ButtonText(applyAll, "Apply All", active: manualPriorities && proposals.Count > 0))
            {
                for (int i = 0; i < proposals.Count;)
                {
                    if (GetApplyBlocker(proposals[i], out var settings, out var workType) is null)
                    {
                        component.ApplyBaselinePriority(settings!, workType!, proposals[i], recordAutoOverride: false);
                        proposals.RemoveAt(i);
                    }
                    else
                        i++;
                }
            }

            if (Widgets.ButtonText(new Rect(102f, footerY, 70f, ButtonHeight), "Clear", active: proposals.Count > 0))
                proposals.Clear();

            float listTop = manualPriorities ? 40f : 68f;
            if (proposals.Count == 0)
            {
                Widgets.Label(new Rect(0f, listTop, rect.width, 28f), "No pending proposals.");
                scrollPosition = Vector2.zero;
                return;
            }

            var listRect = new Rect(0f, listTop, rect.width, footerY - listTop - Gap);
            var viewRect = new Rect(0f, 0f, listRect.width - 18f, proposals.Count * RowHeight);
            Widgets.BeginScrollView(listRect, ref scrollPosition, viewRect);
            try
            {
                int first = Math.Max(0, (int)(scrollPosition.y / RowHeight));
                for (int i = first; i < proposals.Count && i * RowHeight < scrollPosition.y + listRect.height; i++)
                {
                    if (DrawProposal(new Rect(0f, i * RowHeight, viewRect.width, RowHeight), proposals[i], manualPriorities))
                    {
                        proposals.RemoveAt(i);
                        break;
                    }
                }
            }
            finally
            {
                Widgets.EndScrollView();
            }
        }
        finally
        {
            GUI.color = previousColor;
            Text.Font = previousFont;
            Text.Anchor = previousAnchor;
        }
    }

    private bool DrawProposal(Rect row, WorkPriorityProposal proposal, bool manualPriorities)
    {
        Widgets.DrawHighlightIfMouseover(row);
        float actionX = row.xMax - 3 * (ActionWidth + Gap);
        float textWidth = actionX - row.x - Gap;
        string title = $"{proposal.PawnName} / {proposal.WorkTypeLabel}   {proposal.CurrentPriority} → {proposal.ProposedPriority}";
        Widgets.Label(new Rect(row.x, row.y + 4f, textWidth, 22f), title.Truncate(textWidth));
        Widgets.Label(new Rect(row.x, row.y + 26f, textWidth, 22f), proposal.Reason.Truncate(textWidth));
        TooltipHandler.TipRegion(new Rect(row.x, row.y, textWidth, row.height), $"{title}\n{proposal.Reason}");

        string? blocker = GetApplyBlocker(proposal, out var settings, out var workType);
        if (!manualPriorities)
            blocker = "Manual priorities are off.";
        var apply = new Rect(actionX, row.y + (RowHeight - ButtonHeight) / 2f, ActionWidth, ButtonHeight);
        if (Widgets.ButtonText(apply, "Apply", active: blocker is null))
        {
            component.ApplyBaselinePriority(settings!, workType!, proposal, recordAutoOverride: false);
            return true;
        }
        if (blocker is not null)
            TooltipHandler.TipRegion(apply, blocker);

        var lockCell = new Rect(apply.xMax + Gap, apply.y, ActionWidth, ButtonHeight);
        if (Widgets.ButtonText(lockCell, "Lock"))
        {
            component.PriorityLocks.SetCellLock(proposal.PawnId, proposal.WorkTypeDefName, true);
            return true;
        }

        return Widgets.ButtonText(new Rect(lockCell.xMax + Gap, apply.y, ActionWidth, ButtonHeight), "Dismiss");
    }

    private string? GetApplyBlocker(WorkPriorityProposal proposal, out Pawn_WorkSettings? settings, out WorkTypeDef? workType)
    {
        settings = null;
        workType = null;
        if (component.PriorityLocks.IsLocked(proposal.PawnId, proposal.WorkTypeDefName))
            return "This work priority is locked.";

        if (!mapPawns.TryGetValue(proposal.PawnId, out var pawn) || pawn.workSettings is not { } pawnSettings)
            return "This pawn is unavailable on this map.";

        workType = DefDatabase<WorkTypeDef>.GetNamedSilentFail(proposal.WorkTypeDefName);
        if (workType is null || pawn.WorkTypeIsDisabled(workType) || proposal.ProposedPriority is < 0 or > 4)
            return "This work priority is unavailable.";

        if (pawnSettings.GetPriority(workType) != proposal.CurrentPriority)
            return "This priority changed after the proposal was made.";

        // Setting a priority to zero can remove queued work and end current work in vanilla.
        if (proposal.ProposedPriority == 0 && pawn.jobs is { } jobs &&
            (jobs.curJob?.workGiverDef?.workType == workType || jobs.jobQueue.Count > 0))
        {
            return "Wait for the pawn's current or queued work before turning off this work type.";
        }

        settings = pawnSettings;
        return null;
    }
}
