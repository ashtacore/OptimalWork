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
    private const string SkillRoutingHarmonyId = HarmonyId + ".skillrouting";

    public static bool HarmonyReady { get; }
    public static bool SkillRoutingReady { get; private set; }
    public static bool PrisonerTrainingGizmoReady { get; private set; }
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

        try
        {
            ApplyPrisonerTrainingGizmoPatch();
            PrisonerTrainingGizmoReady = true;
        }
        catch (Exception exception)
        {
            PrisonerTrainingGizmoReady = false;
            Log.Warning($"[OptimalWork] Medical training gizmos could not be initialized: {exception}");
        }

        try
        {
            ApplySkillRoutingPatches();
            SkillRoutingReady = true;
        }
        catch (Exception exception)
        {
            SkillRoutingReady = false;
            Log.Warning($"[OptimalWork] Skill routing could not be initialized: {exception}");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ApplySkillRoutingPatches()
    {
        RequireHarmony3();

        var scannerParameters = new[] { typeof(Pawn), typeof(Thing), typeof(bool) };
        var frameEligibility = AccessTools.Method(typeof(WorkGiver_ConstructFinishFrames),
            nameof(WorkGiver_Scanner.HasJobOnThing), scannerParameters);
        if (frameEligibility is null || frameEligibility.DeclaringType != typeof(WorkGiver_Scanner) ||
            frameEligibility.ReturnType != typeof(bool))
        {
            throw new MissingMethodException("Expected finish-frame eligibility to inherit WorkGiver_Scanner.HasJobOnThing.");
        }

        // Harmony 3 requires patching the declared MethodInfo rather than a subclass-reflected inherited method.
        var scannerEligibility = AccessTools.DeclaredMethod(typeof(WorkGiver_Scanner),
            nameof(WorkGiver_Scanner.HasJobOnThing), scannerParameters)
            ?? throw new MissingMethodException("Expected WorkGiver_Scanner.HasJobOnThing(Pawn, Thing, bool) returning bool.");

        // These scanners override the base predicate and therefore need their own patches.
        var refuelEligibility = AccessTools.DeclaredMethod(typeof(WorkGiver_Refuel),
            nameof(WorkGiver_Scanner.HasJobOnThing), scannerParameters);
        var huntEligibility = AccessTools.DeclaredMethod(typeof(WorkGiver_HunterHunt),
            nameof(WorkGiver_Scanner.HasJobOnThing), scannerParameters);
        var harvestEligibility = AccessTools.DeclaredMethod(typeof(WorkGiver_GrowerHarvest),
            nameof(WorkGiver_Scanner.HasJobOnCell), new[] { typeof(Pawn), typeof(IntVec3), typeof(bool) });
        if (refuelEligibility is null || refuelEligibility.ReturnType != typeof(bool) ||
            huntEligibility is null || huntEligibility.ReturnType != typeof(bool) ||
            harvestEligibility is null || harvestEligibility.ReturnType != typeof(bool))
            throw new MissingMethodException("Expected refuel, hunt and harvest eligibility overrides.");

        // RimWorld 1.7.5041 declares the humanlike override on this class.
        var tendEligibility = AccessTools.Method(typeof(WorkGiver_TendOther_Humanlike),
            nameof(WorkGiver_Tend.HasJobOnThing), scannerParameters);
        if (tendEligibility is null || tendEligibility.DeclaringType != typeof(WorkGiver_TendOther_Humanlike) ||
            tendEligibility.ReturnType != typeof(bool))
        {
            throw new MissingMethodException("Expected WorkGiver_TendOther_Humanlike.HasJobOnThing(Pawn, Thing, bool) returning bool.");
        }

        var billEligibility = AccessTools.Method(typeof(Bill), nameof(Bill.PawnAllowedToStartAnew), new[] { typeof(Pawn) });
        if (billEligibility is null || billEligibility.DeclaringType != typeof(Bill) || billEligibility.ReturnType != typeof(bool))
            throw new MissingMethodException("Expected Bill.PawnAllowedToStartAnew(Pawn) returning bool.");

        var billScan = AccessTools.Method(typeof(WorkGiver_DoBill), "StartOrResumeBillJob",
            new[] { typeof(Pawn), typeof(IBillGiver), typeof(bool) });
        if (billScan is null || billScan.DeclaringType != typeof(WorkGiver_DoBill) || billScan.ReturnType != typeof(Job))
            throw new MissingMethodException("Expected WorkGiver_DoBill.StartOrResumeBillJob(Pawn, IBillGiver, bool) returning Job.");

        var findIngredients = AccessTools.Method(typeof(WorkGiver_DoBill), "TryFindBestBillIngredients",
            new[] { typeof(Bill), typeof(Pawn), typeof(Thing), typeof(List<ThingCount>), typeof(List<IngredientCount>) });
        if (findIngredients is null || !findIngredients.IsStatic || findIngredients.ReturnType != typeof(bool))
            throw new MissingMethodException("Expected WorkGiver_DoBill.TryFindBestBillIngredients returning bool.");

        var spawnsRemovedParts = AccessTools.PropertyGetter(typeof(Recipe_RemoveBodyPart), "SpawnPartsWhenRemoved");
        if (spawnsRemovedParts is null || spawnsRemovedParts.IsStatic || spawnsRemovedParts.ReturnType != typeof(bool))
            throw new MissingMethodException("Expected Recipe_RemoveBodyPart.SpawnPartsWhenRemoved returning bool.");

        var harmony = new Harmony(SkillRoutingHarmonyId);
        try
        {
            SkillRoutingAdapter.FindIngredients = findIngredients.CreateDelegate<SkillRoutingAdapter.FindBillIngredients>();
            SkillRoutingAdapter.SpawnsRemovedParts = spawnsRemovedParts.CreateDelegate<Func<Recipe_RemoveBodyPart, bool>>();
            harmony.Patch(billScan,
                prefix: new HarmonyMethod(typeof(SkillRoutingPatches), nameof(SkillRoutingPatches.BeforeBillScan)),
                finalizer: new HarmonyMethod(typeof(SkillRoutingPatches), nameof(SkillRoutingPatches.RestoreBillScan)));
            harmony.Patch(billEligibility,
                postfix: new HarmonyMethod(typeof(SkillRoutingPatches), nameof(SkillRoutingPatches.AfterBillEligibility)));
            var thingEligibilityPostfix =
                new HarmonyMethod(typeof(SkillRoutingPatches), nameof(SkillRoutingPatches.AfterFrameEligibility));
            harmony.Patch(scannerEligibility, postfix: thingEligibilityPostfix);
            harmony.Patch(refuelEligibility, postfix: thingEligibilityPostfix);
            harmony.Patch(huntEligibility, postfix: thingEligibilityPostfix);
            harmony.Patch(harvestEligibility,
                postfix: new HarmonyMethod(typeof(SkillRoutingPatches), nameof(SkillRoutingPatches.AfterHarvestEligibility)));
            harmony.Patch(tendEligibility,
                postfix: new HarmonyMethod(typeof(SkillRoutingPatches), nameof(SkillRoutingPatches.AfterTendEligibility)));
        }
        catch
        {
            harmony.UnpatchAll(SkillRoutingHarmonyId);
            SkillRoutingAdapter.FindIngredients = null;
            SkillRoutingAdapter.SpawnsRemovedParts = null;
            throw;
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
    private static void ApplyPrisonerTrainingGizmoPatch()
    {
        RequireHarmony3();

        var target = AccessTools.Method(typeof(Pawn), nameof(Pawn.GetGizmos), Type.EmptyTypes);
        if (target is null || target.DeclaringType != typeof(Pawn) || target.ReturnType != typeof(IEnumerable<Gizmo>))
            throw new MissingMethodException("Expected Pawn.GetGizmos() returning IEnumerable<Gizmo>.");

        new Harmony(HarmonyId + ".prisonertraining").Patch(target,
            postfix: new HarmonyMethod(typeof(PrisonerTrainingGizmoPatch), nameof(PrisonerTrainingGizmoPatch.Postfix)));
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

        var setPriority = AccessTools.DeclaredMethod(typeof(Pawn_WorkSettings), nameof(Pawn_WorkSettings.SetPriority),
            new[] { typeof(WorkTypeDef), typeof(int) });
        if (setPriority is null || setPriority.IsStatic || setPriority.ReturnType != typeof(void))
            throw new MissingMethodException("Expected Pawn_WorkSettings.SetPriority(WorkTypeDef, int) returning void.");

        var workSettingsPawn = AccessTools.DeclaredField(typeof(Pawn_WorkSettings), "pawn");
        if (workSettingsPawn is null || workSettingsPawn.IsStatic || workSettingsPawn.FieldType != typeof(Pawn))
            throw new MissingFieldException("Expected Pawn_WorkSettings.pawn to hold the owning Pawn.");

        var drawWorkBox = AccessTools.Method(typeof(WidgetsWork), nameof(WidgetsWork.DrawWorkBoxFor),
            new[] { typeof(float), typeof(float), typeof(Pawn), typeof(WorkTypeDef), typeof(bool) });
        if (drawWorkBox is null || drawWorkBox.ReturnType != typeof(void))
            throw new MissingMethodException("Expected WidgetsWork.DrawWorkBoxFor(float, float, Pawn, WorkTypeDef, bool) returning void.");

        var drawWorkBoxBackground = AccessTools.DeclaredMethod(typeof(WidgetsWork), "DrawWorkBoxBackground",
            new[] { typeof(Rect), typeof(Pawn), typeof(WorkTypeDef) });
        if (drawWorkBoxBackground is null || !drawWorkBoxBackground.IsStatic || drawWorkBoxBackground.ReturnType != typeof(void))
            throw new MissingMethodException("Expected WidgetsWork.DrawWorkBoxBackground(Rect, Pawn, WorkTypeDef) returning void.");

        var workBoxTooltip = AccessTools.DeclaredMethod(typeof(WidgetsWork), nameof(WidgetsWork.TipForPawnWorker),
            new[] { typeof(Pawn), typeof(WorkTypeDef), typeof(bool) });
        if (workBoxTooltip is null || !workBoxTooltip.IsStatic || workBoxTooltip.ReturnType != typeof(string))
            throw new MissingMethodException("Expected WidgetsWork.TipForPawnWorker(Pawn, WorkTypeDef, bool) returning string.");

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
            harmony.Patch(setPriority,
                postfix: new HarmonyMethod(typeof(WorkTabOverlayPatch), nameof(WorkTabOverlayPatch.AfterSetPriority)));
            harmony.Patch(drawWorkBox,
                prefix: new HarmonyMethod(typeof(WorkTabOverlayPatch), nameof(WorkTabOverlayPatch.BeforeWorkBox)),
                postfix: new HarmonyMethod(typeof(WorkTabOverlayPatch), nameof(WorkTabOverlayPatch.AfterWorkBox)));
            harmony.Patch(drawWorkTab,
                postfix: new HarmonyMethod(typeof(WorkTabOverlayPatch), nameof(WorkTabOverlayPatch.AfterWorkTab)));
            harmony.Patch(workBoxTooltip,
                postfix: new HarmonyMethod(typeof(WorkTabOverlayPatch), nameof(WorkTabOverlayPatch.AfterWorkBoxTooltip)));
            harmony.Patch(drawWorkBoxBackground,
                transpiler: new HarmonyMethod(typeof(WorkTabOverlayPatch), nameof(WorkTabOverlayPatch.TranspileWorkBoxBackground)));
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
