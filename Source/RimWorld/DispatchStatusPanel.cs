using System;
using OptimalWork.Core;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

internal sealed class DispatchStatusPanel
{
    private const float HeaderHeight = 24f;
    private const float RowHeight = 28f;
    private const float Padding = 5f;
    private const float ButtonWidth = 55f;
    private const float MaximumHeight = 174f;
    private Vector2? position;
    private Vector2 scrollPosition;
    private (ActiveDispatchClaim Claim, string Action)? pressedButton;

    internal void Draw(Map map, OptimalWorkMapComponent component)
    {
        var windows = Find.WindowStack;
        var mod = LoadedModManager.GetMod<OptimalWorkMod>();
        if (mod is not { ShowStatusPanel: true } ||
            Find.CurrentMap != map || !WorldRendererUtility.DrawingMap ||
            Find.UIRoot.screenshotMode.FiltersCurrentEvent ||
            windows.NonImmediateDialogWindowOpen || windows.AnyWindowAbsorbingAllInput)
        {
            pressedButton = null;
            return;
        }

        // ImmediateWindow registers on repaint and forwards mouse input through its Window callback.
        if (Event.current?.type != EventType.Repaint)
            return;

        int tick = Find.TickManager.TicksGame;
        var claims = component.Claims.GetActiveClaims();
        int count = 0;
        foreach (var claim in claims)
            if (claim.Order.ExpiresTick > tick)
                count++;

        float top = Padding;
        var bar = Find.ColonistBar;
        foreach (var location in bar.DrawLocs)
            top = Math.Max(top, location.y + bar.Size.y + Padding);

        float telemetryHeight = mod.DebugLogging ? HeaderHeight : 0f;
        float headerHeight = HeaderHeight + telemetryHeight;
        float height = Math.Min(Math.Min(MaximumHeight + telemetryHeight, headerHeight + Math.Max(1, count) * RowHeight + 2 * Padding),
            UI.screenHeight - top);
        float width = Math.Min(460f, UI.screenWidth);
        if (height < headerHeight + 2 * Padding || width <= 3 * (ButtonWidth + 3f) + 2 * Padding + 20f)
        {
            pressedButton = null;
            return;
        }

        int id = Math.Max(1, Gen.HashCombineInt(0x4F574450, map.uniqueID) & int.MaxValue);
        foreach (var window in windows.Windows)
            if (window.ID == -id && window is ImmediateWindow)
                position = window.windowRect.position;

        var anchor = position ?? new Vector2(Padding, top);
        var rect = new Rect(
            Math.Clamp(anchor.x, 0f, UI.screenWidth - width),
            Math.Clamp(anchor.y, top, UI.screenHeight - height),
            width, height);
        windows.ImmediateWindow(id, rect, WindowLayer.GameUI, () =>
        {
            var font = Text.Font;
            var textAnchor = Text.Anchor;
            var color = GUI.color;
            bool wrap = Text.WordWrap;
            var mouseEvent = Event.current.rawType;
            if (mouseEvent == EventType.MouseDown)
                pressedButton = null;
            try
            {
                Text.Font = GameFont.Small;
                Text.Anchor = TextAnchor.MiddleLeft;
                Text.WordWrap = false;
                GUI.color = Color.white;
                const float modeWidth = 110f;
                Widgets.Label(new Rect(Padding, Padding, width - modeWidth - 2 * Padding, HeaderHeight), "OptimalWork");
                if (Widgets.ButtonText(new Rect(width - modeWidth - Padding, Padding, modeWidth, HeaderHeight - 2f),
                    component.EffectiveGlobalMode.ToString()))
                {
                    component.CycleMapMode();
                }

                if (telemetryHeight > 0f)
                {
                    var profiler = component.TickProfiler;
                    var urgent = profiler.Urgent;
                    var forecast = profiler.Forecast;
                    var label = new Rect(Padding, Padding + HeaderHeight, width - 2 * Padding, telemetryHeight);
                    var summary = $"TPS cost {profiler.AmortizedMicrosecondsPerTick:0.##} µs/tick · " +
                        $"Urg {urgent.AverageMicroseconds:0}/{urgent.MaxMicroseconds:0} · " +
                        $"Fcst {forecast.AverageMicroseconds:0}/{forecast.MaxMicroseconds:0} µs avg/max";
                    Widgets.Label(label, summary.Truncate(label.width));
                }

                var viewport = new Rect(Padding, Padding + headerHeight, width - 2 * Padding,
                    height - headerHeight - 2 * Padding);
                if (count == 0)
                {
                    scrollPosition = Vector2.zero;
                    Widgets.Label(viewport, "Idle — no active dispatches");
                }
                else
                {
                    float contentHeight = count * RowHeight;
                    float contentWidth = viewport.width - (contentHeight > viewport.height ? 16f : 0f);
                    Widgets.BeginScrollView(viewport, ref scrollPosition, new Rect(0f, 0f, contentWidth, contentHeight));
                    try
                    {
                        var policy = component.EffectivePolicy;
                        float y = 0f;
                        foreach (var claim in claims)
                        {
                            if (claim.Order.ExpiresTick <= tick)
                                continue;

                            DrawClaim(map, component, claim, policy, contentWidth, y);
                            y += RowHeight;
                        }
                    }
                    finally
                    {
                        Widgets.EndScrollView();
                    }
                }

                GUI.DragWindow(new Rect(0f, 0f, width, Padding + HeaderHeight));
            }
            finally
            {
                if (mouseEvent == EventType.MouseUp)
                    pressedButton = null;
                Text.WordWrap = wrap;
                Text.Font = font;
                Text.Anchor = textAnchor;
                GUI.color = color;
            }
        });
    }

    private void DrawClaim(Map map, OptimalWorkMapComponent component, ActiveDispatchClaim claim,
        AutomationPolicy policy, float width, float y)
    {
        var order = claim.Order;
        string state = claim.Dispatched ? "Working" : claim.Accepted ? "Ready" : "Proposed";
        float buttonsX = width - 3 * (ButtonWidth + 3f);
        var labelRect = new Rect(0f, y, buttonsX, RowHeight);
        Widgets.Label(labelRect, $"{state} · {order.PawnName} · {order.TargetLabel}".Truncate(labelRect.width));
        TooltipHandler.TipRegion(labelRect, $"{order.Urgency} · {order.TargetLabel}\n{order.Reason}");

        if (DrawButton(buttonsX, y, claim, "Locate") && IsLive(component, claim))
        {
            var target = component.ResolveDispatchTarget(order.Target);
            if (target.IsValid)
                CameraJumper.TryJump(target.Cell, map);
        }

        int tick = Find.TickManager.TicksGame;
        buttonsX += ButtonWidth + 3f;
        if (!claim.Accepted && policy.GetEffectiveMode(order.Category) == AutomationMode.Recommend &&
            DrawButton(buttonsX, y, claim, "Accept") && IsLive(component, claim))
        {
            component.Claims.AcceptClaim(order.OrderId, tick);
        }
        else if (claim.ActiveJobId is int jobId)
        {
            var pawn = component.FindDispatchPawn(order.PawnId);
            bool canStop = pawn is not null && JobInterruptGuard.CanManuallyStop(pawn, jobId);
            if (DrawButton(buttonsX, y, claim, "Stop", active: canStop) && IsLive(component, claim) &&
                pawn is not null && JobInterruptGuard.CanManuallyStop(pawn, jobId) &&
                component.Claims.ReleaseClaim(order.OrderId, true, tick))
            {
                pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
            }
        }

        if (DrawButton(buttonsX + ButtonWidth + 3f, y, claim, "Cancel") && IsLive(component, claim))
            component.Claims.ReleaseClaim(order.OrderId, true, tick);
    }

    private bool DrawButton(float x, float y, ActiveDispatchClaim claim, string action, bool active = true)
    {
        var rect = new Rect(x, y + 2f, ButtonWidth, RowHeight - 4f);
        var button = (claim, action);
        var evt = Event.current;
        if (!active && pressedButton == button)
            pressedButton = null;
        if (active && evt.type == EventType.MouseDown && evt.button == 0 && rect.Contains(evt.mousePosition))
            pressedButton = button;
        if (evt.rawType == EventType.MouseDrag && pressedButton == button && !rect.Contains(evt.mousePosition))
            pressedButton = null;

        return Widgets.ButtonText(rect, action, active: active) && active && pressedButton == button;
    }

    private static bool IsLive(OptimalWorkMapComponent component, ActiveDispatchClaim displayedClaim)
    {
        if (displayedClaim.Order.ExpiresTick <= Find.TickManager.TicksGame)
            return false;

        foreach (var claim in component.Claims.GetActiveClaims())
            if (ReferenceEquals(claim, displayedClaim))
                return true;

        return false;
    }
}
