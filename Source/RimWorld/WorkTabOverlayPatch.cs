using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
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

    internal static void AfterSetPriority(WorkTypeDef __0, Pawn? ___pawn, bool __runOriginal)
    {
        if (__runOriginal && !OptimalWorkMapComponent.SuppressManualPriorityRetire &&
            ___pawn is { MapHeld: Map map } pawn)
        {
            map.GetComponent<OptimalWorkMapComponent>()?.RetireActiveAutoOverride(pawn.thingIDNumber, __0.defName);
        }
    }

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
            p is null || wType is null || GetCurrentMapComponent(p) is not { } component)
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

            var indicator = ResolveIndicator(p, wType, component);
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

    internal static IEnumerable<CodeInstruction> TranspileWorkBoxBackground(IEnumerable<CodeInstruction> instructions)
    {
        var codes = new List<CodeInstruction>(instructions);
        var vanillaPassion = AccessTools.Method(typeof(Pawn_SkillTracker),
            nameof(Pawn_SkillTracker.MaxPassionOfRelevantSkillsFor), new[] { typeof(WorkTypeDef) });
        var skillsField = AccessTools.Field(typeof(Pawn), nameof(Pawn.skills));
        var overlayPassion = AccessTools.Method(typeof(WorkTabOverlayPatch), nameof(PassionForVanillaBackground));
        int call = codes.FindIndex(code => code.opcode == OpCodes.Callvirt && Equals(code.operand, vanillaPassion));
        if (vanillaPassion is null || skillsField is null || overlayPassion is null || call < 3 ||
            call != codes.FindLastIndex(code => Equals(code.operand, vanillaPassion)) ||
            codes[call - 3].opcode != OpCodes.Ldarg_1 ||
            codes[call - 2].opcode != OpCodes.Ldfld || !Equals(codes[call - 2].operand, skillsField) ||
            codes[call - 1].opcode != OpCodes.Ldarg_2 ||
            codes[call - 2].labels.Count != 0 || codes[call - 1].labels.Count != 0 || codes[call].labels.Count != 0 ||
            codes[call - 2].blocks.Count != 0 || codes[call - 1].blocks.Count != 0 || codes[call].blocks.Count != 0)
        {
            Log.Warning("[OptimalWork] Unrecognized Work box passion IL. The vanilla passion flame will remain enabled.");
            return codes;
        }

        // Keep the Pawn on the stack instead of loading Pawn.skills. Vanilla skips only the flame for Passion.None.
        codes[call - 2].opcode = OpCodes.Nop;
        codes[call - 2].operand = null;
        codes[call].opcode = OpCodes.Call;
        codes[call].operand = overlayPassion;
        return codes;
    }

    private static Passion PassionForVanillaBackground(Pawn p, WorkTypeDef workDef)
    {
        if (Event.current?.type == EventType.Repaint && GetCurrentMapComponent(p) is not null &&
            !p.WorkTypeIsDisabled(workDef))
        {
            return Passion.None;
        }

        return p.skills.MaxPassionOfRelevantSkillsFor(workDef);
    }

    internal static void AfterWorkBoxTooltip(Pawn? p, WorkTypeDef? wDef, bool __runOriginal, ref string __result)
    {
        if (!__runOriginal || p is null || wDef is null || GetCurrentMapComponent(p) is not { } component)
            return;

        var tipLine = WorkCellIndicatorResolver.FormatTooltipLine(ResolveIndicator(p, wDef, component));
        if (tipLine is not null)
            __result += "\n\n" + tipLine;
    }

    private static OptimalWorkMapComponent? GetCurrentMapComponent(Pawn pawn) =>
        pawn.MapHeld is Map map && map == Find.CurrentMap ? map.GetComponent<OptimalWorkMapComponent>() : null;

    private static WorkCellOverrideIndicator ResolveIndicator(
        Pawn pawn, WorkTypeDef workType, OptimalWorkMapComponent component)
    {
        int pawnId = pawn.thingIDNumber;
        string workTypeDefName = workType.defName;
        int currentPriority = pawn.workSettings?.GetPriority(workType) ?? 0;
        var activeOverride = component.ResolveActiveAutoOverride(pawnId, workTypeDefName, currentPriority);

        WorkPriorityProposal? pendingProposal = null;
        foreach (var proposal in component.PendingBaselineProposals)
        {
            if (proposal.PawnId == pawnId && proposal.WorkTypeDefName == workTypeDefName)
            {
                pendingProposal = proposal;
                break;
            }
        }

        return WorkCellIndicatorResolver.Resolve(currentPriority, pendingProposal, activeOverride);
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
