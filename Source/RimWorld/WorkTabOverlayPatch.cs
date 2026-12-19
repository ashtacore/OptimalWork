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
            if (!p.WorkTypeIsDisabled(wType) &&
                p.skills is { } skills && wType.relevantSkills is { Count: > 0 } relevantSkills)
            {
                SkillSamples.Clear();
                foreach (var skillDef in relevantSkills)
                {
                    if (skillDef is not null && skills.GetSkill(skillDef) is { } skill)
                    {
                        var passion = skill.passion switch
                        {
                            Passion.Minor => PassionTier.Minor,
                            Passion.Major => PassionTier.Major,
                            _ => PassionTier.None
                        };
                        SkillSamples.Add(new SkillSample(skill.Level, passion));
                    }
                }

                var summary = WorkSkillCalculator.Summarize(SkillSamples);
                if (summary.HasSkill)
                {
                    Text.Font = GameFont.Tiny;
                    Text.Anchor = TextAnchor.LowerLeft;
                    Widgets.Label(new Rect(x + 1f, box.yMax - 15f, 15f, 15f),
                        summary.AverageLevel.ToStringCached());

                    var icon = summary.MaxPassion switch
                    {
                        PassionTier.Minor => SkillUI.PassionMinorIcon,
                        PassionTier.Major => SkillUI.PassionMajorIcon,
                        _ => null
                    };
                    if (icon is not null)
                        GUI.DrawTexture(new Rect(x + 1f, y + 1f, 9f, 9f), icon);
                }
            }

            if (component.PriorityLocks.IsLocked(p.thingIDNumber, wType.defName))
            {
                Widgets.DrawBoxSolid(new Rect(box.xMax - 8f, y + 1f, 7f, 2f), LockColor);
                Widgets.DrawBoxSolid(new Rect(box.xMax - 3f, y + 3f, 2f, 5f), LockColor);
            }

            foreach (var proposal in component.PendingBaselineProposals)
            {
                if (proposal.PawnId != p.thingIDNumber || proposal.WorkTypeDefName != wType.defName)
                    continue;

                Widgets.DrawBoxSolid(new Rect(x + 2f, y + 2f, 4f, 4f), ProposalColor);
                break;
            }
        }
        finally
        {
            GUI.color = previousColor;
            Text.Font = previousFont;
            Text.Anchor = previousAnchor;
        }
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
