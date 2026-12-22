using System;
using System.Collections.Generic;
using OptimalWork.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace OptimalWork.RimWorld;

internal static class WorkTabOverlayPatch
{
    private static readonly Color LockColor = new(0.95f, 0.78f, 0.34f, 0.9f);
    private static readonly Color ProposalColor = new(0.4f, 0.87f, 0.95f, 0.9f);
    private static readonly Color AutoRaisedColor = new(0.43f, 0.93f, 0.46f, 0.9f);
    private static readonly Color AutoLoweredColor = new(1f, 0.62f, 0.27f, 0.9f);
    private static readonly List<SkillSample> SkillSamples = new();

    internal static void BeforeWorkBox(float x, float y, Pawn? p, WorkTypeDef? wType)
    {
        if (Event.current is not { type: EventType.MouseDown, button: 1, shift: true } mouseEvent ||
            p?.MapHeld is not Map map || map != Find.CurrentMap || wType is null ||
            !Mouse.IsOver(new Rect(x, y, WidgetsWork.WorkBoxSize, WidgetsWork.WorkBoxSize)))
        {
            return;
        }

        if (map.GetComponent<OptimalWorkMapComponent>() is not { } component)
            return;

        if (mouseEvent.control)
            component.PriorityLocks.TogglePawnLock(p.thingIDNumber);
        else
            component.PriorityLocks.ToggleCellLock(p.thingIDNumber, wType.defName);
        mouseEvent.Use();
    }

    internal static void AfterWorkBox(float x, float y, Pawn? p, WorkTypeDef? wType, bool __runOriginal)
    {
        if (!__runOriginal || Event.current?.type != EventType.Repaint ||
            p?.MapHeld is not Map map || map != Find.CurrentMap || wType is null ||
            map.GetComponent<OptimalWorkMapComponent>() is not { } component)
        {
            return;
        }

        var box = new Rect(x, y, WidgetsWork.WorkBoxSize, WidgetsWork.WorkBoxSize);
        var previousColor = GUI.color;
        var previousFont = Text.Font;
        var previousAnchor = Text.Anchor;
        try
        {
            GUI.color = Color.white;
            if (!p.WorkTypeIsDisabled(wType))
            {
                var summary = BaselinePriorityCollector.SummarizeSkill(p, wType, SkillSamples);
                if (summary.HasSkill)
                {
                    Text.Font = GameFont.Tiny;
                    Text.Anchor = TextAnchor.LowerRight;
                    Widgets.Label(new Rect(box.xMax - 16f, box.yMax - 14f, 15f, 14f),
                        summary.AverageLevel.ToStringCached());

                    var icon = summary.MaxPassion switch
                    {
                        PassionTier.Minor => SkillUI.PassionMinorIcon,
                        PassionTier.Major => SkillUI.PassionMajorIcon,
                        _ => null
                    };
                    if (icon is not null)
                        GUI.DrawTexture(new Rect(x + 1f, box.yMax - 10f, 9f, 9f), icon);
                }
            }

            int pawnId = p.thingIDNumber;
            string workTypeDefName = wType.defName;
            if (component.PriorityLocks.IsLocked(pawnId, workTypeDefName))
            {
                Widgets.DrawBoxSolid(new Rect(x + 1f, y + 1f, 7f, 2f), LockColor);
                Widgets.DrawBoxSolid(new Rect(x + 1f, y + 3f, 2f, 5f), LockColor);
            }

            WorkPriorityProposal? pendingProposal = null;
            var proposals = component.PendingBaselineProposals;
            for (int i = 0; i < proposals.Count; i++)
            {
                var proposal = proposals[i];
                if (proposal.PawnId != pawnId || proposal.WorkTypeDefName != workTypeDefName)
                    continue;

                pendingProposal = proposal;
                break;
            }

            int currentPriority = 0;
            AppliedPriorityOverride? activeOverride = null;
            if (pendingProposal is null && p.workSettings is { Initialized: true } settings &&
                component.TryGetActiveAutoOverride(pawnId, workTypeDefName, out var applied))
            {
                currentPriority = settings.GetPriority(wType);
                activeOverride = applied;
            }

            var indicator = WorkCellIndicatorResolver.Resolve(currentPriority, pendingProposal, activeOverride);
            if (indicator.HasIndicator)
                DrawOverrideArrow(new Rect(box.xMax - 8f, y + 1f, 7f, 7f), indicator);
        }
        finally
        {
            GUI.color = previousColor;
            Text.Font = previousFont;
            Text.Anchor = previousAnchor;
        }
    }

    private static void DrawOverrideArrow(Rect rect, WorkCellOverrideIndicator indicator)
    {
        bool raised = indicator.Direction == WorkCellOverrideDirection.Raised;
        float left = MathF.Round(rect.x);
        float top = MathF.Round(rect.y);
        var color = indicator.Kind == WorkCellOverrideKind.PendingRecommendation
            ? ProposalColor
            : raised ? AutoRaisedColor : AutoLoweredColor;

        for (int row = 0; row < 4; row++)
        {
            float rowY = top + (raised ? row : 6 - row);
            Widgets.DrawBoxSolid(new Rect(left + 3 - row, rowY, 1 + 2 * row, 1), color);
        }

        Widgets.DrawBoxSolid(new Rect(left + 2f, top + (raised ? 4f : 0f), 3f, 3f), color);
    }

    internal static void AfterWorkTab(Rect rect, bool __runOriginal)
    {
        if (!__runOriginal || Event.current is null || Event.current.type == EventType.Layout ||
            Find.CurrentMap is not Map map || map.GetComponent<OptimalWorkMapComponent>() is not { } component)
        {
            return;
        }

        // Vanilla's checkbox ends at x=145, its first legend starts at x=370,
        // and the table starts 40 pixels below the top of the content rect.
        float left = rect.x + 153f;
        float right = Math.Min(rect.x + 364f, rect.xMax - 4f);
        const float gap = 6f;
        const float modeWidth = 113f;
        float reviewWidth = right - left - modeWidth - gap;
        if (reviewWidth < 76f || rect.height < 35f)
            return;

        var modeRect = new Rect(left, rect.y + 5f, modeWidth, 28f);
        var reviewRect = new Rect(modeRect.xMax + gap, modeRect.y, reviewWidth, modeRect.height);
        var previousColor = GUI.color;
        var previousFont = Text.Font;
        var previousAnchor = Text.Anchor;
        try
        {
            GUI.color = Color.white;
            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.MiddleCenter;
            if (Widgets.ButtonText(modeRect, $"OW: {component.EffectiveGlobalMode}"))
                component.CycleMapMode();
            TooltipHandler.TipRegion(modeRect,
                "Change this map's automation mode. Shift+Right-Click a work box to toggle its cell lock. " +
                "Ctrl+Shift+Right-Click a work box to toggle the pawn-wide lock.");

            if (Widgets.ButtonText(reviewRect, $"Review ({component.PendingBaselineProposals.Count})"))
                Find.WindowStack.Add(new BaselineProposalReviewWindow(map, component));
        }
        finally
        {
            GUI.color = previousColor;
            Text.Font = previousFont;
            Text.Anchor = previousAnchor;
        }
    }
}
