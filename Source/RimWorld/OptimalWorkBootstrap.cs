using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

[StaticConstructorOnStartup]
public static class OptimalWorkBootstrap
{
    private const string HarmonyId = "ashtacore.optimalwork";

    public static bool HarmonyReady { get; }
    public static string StatusMessage { get; }

    static OptimalWorkBootstrap()
    {
        try
        {
            ApplyHarmonyPatches();
            HarmonyReady = true;
            StatusMessage = "Harmony 3 active. Work selection tracing is available.";
        }
        catch (Exception exception)
        {
            StatusMessage = "Harmony work tracing unavailable. See the RimWorld log for details.";
            Log.Warning($"[OptimalWork] Work selection tracing could not be initialized: {exception}");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ApplyHarmonyPatches()
    {
        var version = typeof(Harmony).Assembly.GetName().Version;
        if (version?.Major != 3)
            throw new NotSupportedException($"Harmony 3 is required. Found assembly version {version}.");

        var target = AccessTools.Method(
            typeof(JobGiver_Work),
            nameof(JobGiver_Work.TryIssueJobPackage),
            new[] { typeof(Pawn), typeof(JobIssueParams) });
        if (target is null || target.ReturnType != typeof(ThinkResult))
            throw new MissingMethodException("Expected JobGiver_Work.TryIssueJobPackage(Pawn, JobIssueParams) returning ThinkResult.");

        var postfix = AccessTools.Method(typeof(WorkSelectionTracePatch), nameof(WorkSelectionTracePatch.Postfix))
            ?? throw new MissingMethodException(nameof(WorkSelectionTracePatch.Postfix));
        new Harmony(HarmonyId).Patch(target, postfix: new HarmonyMethod(postfix));
    }
}
