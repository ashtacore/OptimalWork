using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

[StaticConstructorOnStartup]
public static class OptimalWorkBootstrap
{
    private const string HarmonyId = "ashtacore.optimalwork";
    private const string WorkTabHarmonyId = HarmonyId + ".worktab";

    public static bool HarmonyReady { get; }
    public static string StatusMessage { get; }

    static OptimalWorkBootstrap()
    {
        try
        {
            ApplyHarmonyPatches();
            HarmonyReady = true;
            StatusMessage = "Harmony 3 active. Work dispatch and selection tracing are available.";
        }
        catch (Exception exception)
        {
            StatusMessage = "Work dispatch and tracing unavailable. See the RimWorld log for details.";
            Log.Warning($"[OptimalWork] Work dispatch and selection tracing could not be initialized: {exception}");
        }

        try
        {
            ApplyWorkTabPatches();
            StatusMessage = HarmonyReady
                ? "Harmony 3 active. Work dispatch, selection tracing, and Work tab controls are available."
                : "Work tab controls are available. Work dispatch and tracing are unavailable.";
        }
        catch (Exception exception)
        {
            if (HarmonyReady)
                StatusMessage = "Work dispatch and selection tracing are available. Work tab controls are unavailable.";
            Log.Warning($"[OptimalWork] Work tab controls could not be initialized: {exception}");
        }

        try
        {
            ApplyCriticalLoadGizmoPatch();
        }
        catch (Exception exception)
        {
            Log.Warning($"[OptimalWork] Critical Load gizmos could not be initialized: {exception}");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ApplyCriticalLoadGizmoPatch()
    {
        RequireHarmony3();

        var target = AccessTools.Method(typeof(Building), nameof(Building.GetGizmos), Type.EmptyTypes);
        if (target is null || target.DeclaringType != typeof(Building) || target.ReturnType != typeof(IEnumerable<Gizmo>))
            throw new MissingMethodException("Expected Building.GetGizmos() returning IEnumerable<Gizmo>.");

        new Harmony(HarmonyId + ".criticalload").Patch(target,
            postfix: new HarmonyMethod(typeof(CriticalLoadGizmoPatch), nameof(CriticalLoadGizmoPatch.Postfix)));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ApplyHarmonyPatches()
    {
        RequireHarmony3();

        var target = AccessTools.Method(
            typeof(JobGiver_Work),
            nameof(JobGiver_Work.TryIssueJobPackage),
            new[] { typeof(Pawn), typeof(JobIssueParams) });
        if (target is null || target.DeclaringType != typeof(JobGiver_Work) || target.ReturnType != typeof(ThinkResult))
            throw new MissingMethodException("Expected JobGiver_Work.TryIssueJobPackage(Pawn, JobIssueParams) returning ThinkResult.");

        var postfix = AccessTools.Method(typeof(WorkSelectionTracePatch), nameof(WorkSelectionTracePatch.Postfix))
            ?? throw new MissingMethodException(nameof(WorkSelectionTracePatch.Postfix));
        var prefix = AccessTools.Method(typeof(WorkDispatchHook), nameof(WorkDispatchHook.Prefix))
            ?? throw new MissingMethodException(nameof(WorkDispatchHook.Prefix));
        new Harmony(HarmonyId).Patch(target, prefix: new HarmonyMethod(prefix), postfix: new HarmonyMethod(postfix));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ApplyWorkTabPatches()
    {
        RequireHarmony3();

        var drawWorkBox = AccessTools.Method(typeof(WidgetsWork), nameof(WidgetsWork.DrawWorkBoxFor),
            new[] { typeof(float), typeof(float), typeof(Pawn), typeof(WorkTypeDef), typeof(bool) });
        if (drawWorkBox is null || drawWorkBox.ReturnType != typeof(void))
            throw new MissingMethodException("Expected WidgetsWork.DrawWorkBoxFor(float, float, Pawn, WorkTypeDef, bool) returning void.");

        var drawWorkTab = AccessTools.Method(typeof(MainTabWindow_Work), nameof(MainTabWindow_Work.DoWindowContents),
            new[] { typeof(Rect) });
        if (drawWorkTab is null || drawWorkTab.DeclaringType != typeof(MainTabWindow_Work) ||
            drawWorkTab.ReturnType != typeof(void))
        {
            throw new MissingMethodException("Expected MainTabWindow_Work.DoWindowContents(Rect) returning void.");
        }

        var harmony = new Harmony(WorkTabHarmonyId);
        try
        {
            harmony.Patch(drawWorkBox,
                prefix: new HarmonyMethod(typeof(WorkTabOverlayPatch), nameof(WorkTabOverlayPatch.BeforeWorkBox)),
                postfix: new HarmonyMethod(typeof(WorkTabOverlayPatch), nameof(WorkTabOverlayPatch.AfterWorkBox)));
            harmony.Patch(drawWorkTab,
                postfix: new HarmonyMethod(typeof(WorkTabOverlayPatch), nameof(WorkTabOverlayPatch.AfterWorkTab)));
        }
        catch
        {
            harmony.UnpatchAll(WorkTabHarmonyId);
            throw;
        }
    }

    private static void RequireHarmony3()
    {
        var version = typeof(Harmony).Assembly.GetName().Version;
        if (version?.Major != 3)
            throw new NotSupportedException($"Harmony 3 is required. Found assembly version {version}.");
    }
}
