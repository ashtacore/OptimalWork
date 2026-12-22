using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using OptimalWork.Core;
using static OptimalWork.Tests.Program;

namespace OptimalWork.Tests;

internal static class GuardrailAndProfilingTests
{
    private static readonly TaskEnvironmentStress Stress = new(IsDark: true, IsBloody: true, InvolvesCorpse: true);
    private static readonly FoodSupplySnapshot HungryColony = new(24, 6, 0, 12, 0, true, true, false, null, true, true, true);

    internal static void NonMedicalPlannersProtectSleepAndPreferRecoveringWorkers()
    {
        WorkerNeedState deepSleep = new(RestLevel: 0.49, IsAsleep: true, MoodRate: 0.1);
        WorkerNeedState exhausted = new(RestLevel: 0.24, MoodRate: -0.1);
        WorkerNeedState recovering = new(RestLevel: 0.75, IsAsleep: true, MoodRate: 0.1);
        var needs = new[] { deepSleep, exhausted, recovering };
        var cooks = needs.Select((state, index) => new FoodWorkerSnapshot(index + 1, $"Cook {index}",
            index * 10, 0, true, false, false, false, Needs: state)).ToArray();
        var refuelers = needs.Select((state, index) => new FuelWorkerSnapshot(index + 1, $"Refueler {index}",
            index * 10, 0, true, false, false, Needs: state)).ToArray();
        var haulers = needs.Select((state, index) => new CrisisWorkerSnapshot(index + 1, $"Hauler {index}",
            index * 10, 0, true, false, false, Needs: state)).ToArray();
        FoodTargetSnapshot stove = new(101, "Stove", 0, 0, FoodActionKind.CookMeal, 0, false, false);
        ExposedItemSnapshot stock = new(102, "Exposed stock", 0, 0, 60, 0, 2, false, true, true, false);
        var readyFuel = FuelForecast(20, 0);
        var cookingSupply = HungryColony with { RawCookableNutrition = 2 };

        Require(FoodSupplyChainPlanner.Plan(cookingSupply, [stove], [cooks[0]], false, false).Actions.Count == 0 &&
            FuelSupplyChainPlanner.Plan(readyFuel, [], [], [refuelers[0]], false).Actions.Count == 0 &&
            RecoveryCrisisPlanner.Plan([stock], [], [haulers[0]], false).Actions.Count == 0,
            "Cooking, refueling and recovery should leave a high-mood worker below half rest asleep even without a backup.");
        Require(FoodSupplyChainPlanner.Plan(cookingSupply, [stove], cooks, false, false).Actions.Single() is
                { WorkerPawnId: 3, ActionKind: FoodActionKind.CookMeal } &&
            FuelSupplyChainPlanner.Plan(readyFuel, [], [], refuelers, false).Actions.Single() is
                { WorkerPawnId: 3, ActionKind: FuelChainActionKind.RefuelDevice } &&
            RecoveryCrisisPlanner.Plan([stock], [], haulers, false).Actions.Single() is
                { WorkerPawnId: 3, ActionKind: CrisisActionKind.HaulSpoilingFood },
            "Nearly rested, recovering workers can cover prioritized jobs ahead of closer exhausted workers.");

        var task = new ManagedSkillTask("wall", "Construction", TaskStakes.LowStakes, true, 0, 20, 8, 2);
        var workers = needs.Select((state, index) => new SkillWorkerSnapshot(index + 1, $"Builder {index}",
            10, PassionTier.None, 1, true, true, index * index * 100, Needs: state)).ToArray();
        Require(SkillRoutingPlanner.SelectWorker(task, workers, 0) is { PreferredPawnId: 3 } &&
            SkillRoutingPlanner.SelectWorker(task, [workers[0]], 0) is null,
            "Routine skill routing should protect deep sleep and prefer the recovering worker over awake exhaustion.");
    }

    internal static void WorkerNeedsChangeTravelCostOnRoutineTasks()
    {
        long Cost(WorkerNeedState needs) => WorkerGuardrailScorer.ComputeEffectiveTravelCost(10, MoodRiskLevel.Stable, needs, default);
        Require(Cost(default) == 10 && Cost(new(RestLevel: 0, FoodLevel: 0)) == 280,
            "Omitted needs should preserve travel cost while genuinely depleted needs should penalize routine assignments.");
        Require(Cost(new(RestLevel: 0.39, MoodRate: -0.1)) == 150 &&
                Cost(new(RestLevel: 0.39, MoodRate: 0.1)) == 90 &&
                Cost(new(RestLevel: 0.50, IsAsleep: true)) == 290 &&
                Cost(new(RestLevel: 0.75, IsAsleep: true, MoodRate: -0.1)) == 25 &&
                Cost(new(RestLevel: 0.75, IsAsleep: true, MoodRate: 0.1)) == 10,
            "Falling mood should worsen low rest, and recovering mood should offset the wake-up cost of nearly rested sleep.");
    }

    internal static void LifeOrDeathTriageFallsBackToSleepingDoctor()
    {
        PatientTriageSnapshot patient = new(3, "Bleeding patient", 0, 0, 1200, true, false, true, false, false, true);
        DoctorCandidateSnapshot sleeping = new(1, "Sleeping doctor", 1, true, true, false, false, true, false,
            Needs: new(RestLevel: 0.15, IsAsleep: true, FoodLevel: 0.2));
        DoctorCandidateSnapshot rested = sleeping with { PawnId = 2, PawnName = "Rested doctor", Needs = new() };
        DoctorPatientEdge near = new(1, 3, true, 120, 0, 180);
        DoctorPatientEdge far = new(2, 3, true, 1400, 0, 180);
        Require(MedicalTriagePlanner.Plan([patient], [sleeping, rested], [near, far]).Single() is
                { DoctorId: 1, Urgency: DispatchUrgency.LifeOrDeath, EstimatedSlackTicks: > 0 } &&
            MedicalTriagePlanner.Plan([patient], [sleeping, rested], [near, far with { EstimatedTravelTicks = 400 }])
                .Single().DoctorId == 2,
            "A sleeping low-rest doctor should cover lethal bleeding when a rested doctor cannot arrive in time.");
    }

    internal static void HungryClaimantEatsBeforeDispatchingHeldWork()
    {
        var claims = new DispatchClaimCoordinator();
        var order = MealTestOrder();
        Require(claims.TryCreateClaim(order, true, 100), "The cook should claim the stove.");
        var claim = claims.GetActiveClaims().Single();

        Require(WorkerGuardrailScorer.GetDispatchStep(order.Category, 0.34, true, null, 110) ==
                WorkerDispatchStep.EatFirst &&
            WorkerGuardrailScorer.GetDispatchStep(order.Category, 0.34, false, null, 110) ==
                WorkerDispatchStep.Work &&
            WorkerGuardrailScorer.GetDispatchStep(AutomationCategory.MedicalTriage, 0.34, true, null, 110) ==
                WorkerDispatchStep.Work,
            "At 34% the first job should be a meal if available, while medical dispatch and missing meals proceed to work.");

        claims.MarkEatingDeferral(claim, 110, 456);
        claims.RevalidateEatingHold(claim, 230, true, false, 0.35f);
        Require(claim.EatingJobId is null && claim.EatWaitStartedTick is null &&
            WorkerGuardrailScorer.GetDispatchStep(order.Category, 0.35f, true, claim.EatWaitStartedTick, 230) ==
                WorkerDispatchStep.Work &&
            claims.GetReadyClaimForPawn(order.PawnId, false, 230) == claim &&
            claims.MarkDispatched(order.OrderId, 457, 230),
            "At the game's 35% food level the urgent pass clears the meal hold and the cook can take the same order.");
    }

    internal static void InterruptedOrTimedOutMealsReleaseTheTarget()
    {
        const int start = 110;
        const int mealJobId = 456;
        int timeout = start + WorkerGuardrailScorer.MaxEatBeforeWorkWaitTicks;
        var order = MealTestOrder() with { ExpiresTick = timeout + 100 };
        var target = order.Target with { CellX = 10, CellZ = 20 };
        var backup = order with { OrderId = "backup", PawnId = 2 };

        CheckRelease(validPawn: true, sameMeal: false, foodLevel: 0.34, releaseTick: 230);
        CheckRelease(validPawn: false, sameMeal: true, foodLevel: 0.60, releaseTick: 230);
        CheckRelease(validPawn: true, sameMeal: true, foodLevel: 0.34, releaseTick: timeout);

        void CheckRelease(bool validPawn, bool sameMeal, double foodLevel, int releaseTick)
        {
            var claims = new DispatchClaimCoordinator();
            Require(claims.TryCreateClaim(order, true, 100), "The cook should claim the stove.");
            var claim = claims.GetActiveClaims().Single();
            claims.MarkEatingDeferral(claim, start, mealJobId);
            claims.MarkEatingDeferral(claim, releaseTick - 1, mealJobId + 1);
            claims.RevalidateEatingHold(claim, releaseTick - 1, true, true, 0.34);
            Require(claim.EatingJobId == mealJobId &&
                claims.IsTargetHeldByAnotherPawnForMeal(2, target, releaseTick - 1) &&
                !claims.IsTargetHeldByAnotherPawnForMeal(1, target, releaseTick - 1) &&
                !claims.TryCreateClaim(backup, true, releaseTick - 1),
                "A second pawn polling the same thing is blocked while the original meal is running.");

            Require(!claims.IsTargetHeldByAnotherPawnForMeal(2, target, timeout),
                "Vanilla polling must see the deadline even before the next urgent cleanup.");
            claims.RevalidateEatingHold(claim, releaseTick, validPawn, sameMeal, foodLevel);
            Require(!claims.IsTargetHeldByAnotherPawnForMeal(2, target, releaseTick) &&
                claims.GetReadyClaimForPawn(1, false, releaseTick) is null &&
                claims.TryCreateClaim(backup, true, releaseTick),
                "The urgent pass frees the target immediately after an interrupted or timed-out meal.");
        }
    }

    internal static void OpportunisticHaulPreservesOnlyTheTrackedMealHold()
    {
        const int mealJobId = 456;
        const int urgentTick = 230;
        var order = MealTestOrder();
        CheckQueue(1, mealJobId, playerForced: false, preservesHold: true);
        CheckQueue(1, mealJobId, playerForced: true, preservesHold: false);
        CheckQueue(1, 900, playerForced: true, preservesHold: false);
        CheckQueue(1, 900, playerForced: false, preservesHold: false);
        CheckQueue(2, mealJobId, playerForced: false, preservesHold: false);

        void CheckQueue(int count, int firstJobId, bool playerForced, bool preservesHold)
        {
            var claims = new DispatchClaimCoordinator();
            Require(claims.TryCreateClaim(order, true, 100), "The cook should claim the stove.");
            var claim = claims.GetActiveClaims().Single();
            claims.MarkEatingDeferral(claim, 110, mealJobId);

            bool mealQueued = DispatchClaimCoordinator.IsTrackedMealRunningOrQueued(claim,
                currentJobId: 700, currentJobIsIngest: false, count, firstJobId, playerForced);
            claims.RevalidateEatingHold(claim, urgentTick, pawnStillValid: mealQueued,
                isCurrentlyEatingSameJob: mealQueued, foodLevel: 0.29);
            Require(claims.IsTargetHeldByAnotherPawnForMeal(2, order.Target, urgentTick) == preservesHold,
                "Only the tracked meal alone and unforced behind an opportunistic haul should survive the urgent pass.");
        }
    }

    internal static void FinishingMealStartsHeldWorkOverDiscretionaryJoy()
    {
        var claims = new DispatchClaimCoordinator();
        var order = MealTestOrder();
        Require(claims.TryCreateClaim(order, true, 100), "The cook should claim the stove.");
        var claim = claims.GetActiveClaims().Single();
        Require(WorkerGuardrailScorer.GetDispatchStep(order.Category, 0.29, true, null, 110) ==
            WorkerDispatchStep.EatFirst, "The hungry cook should eat first.");
        claims.MarkEatingDeferral(claim, 110, 456);

        const int urgentTick = 110;
        const int finishTick = urgentTick + 10;
        var unrelated = order with { OrderId = "other", PawnId = 2, Target = order.Target with { ThingId = 102 },
            ExpiresTick = urgentTick + TickBudgetProfiler.UrgentIntervalTicks };
        Require(claims.TryCreateClaim(unrelated, true, urgentTick), "Another pawn should have ordinary pending work.");
        var eatingHolds = new List<ActiveDispatchClaim>();
        claims.CopyActiveEatingHoldsTo(eatingHolds);
        Require(claims.HasActiveEatingHolds && eatingHolds.Count == 1 &&
            NextStep(eatingHolds[0], finishTick - 1, 456, ingest: true) == WorkerDispatchStep.Work &&
            NextStep(eatingHolds[0], finishTick, 789, postureWait: true) == WorkerDispatchStep.StartHeldWork &&
            NextStep(eatingHolds[0], finishTick, 789, postureWait: true, protectedJob: true) == WorkerDispatchStep.Work,
            "The tick after the last Ingest tick should offer only the cook's held work, even between urgent passes.");

        // If no dispatch is attempted during the posture wait, the next pass can still beat Joy.
        claims.RevalidateEatingHold(claim, finishTick, pawnStillValid: true, isCurrentlyEatingSameJob: false,
            foodLevel: 0.35f, isPostureWait: true);
        Require(NextStep(claim, finishTick + 1, 790, discretionaryJoy: true) == WorkerDispatchStep.StartHeldWork &&
            NextStep(claim, finishTick + 1, 790, discretionaryJoy: true, protectedJob: true) == WorkerDispatchStep.Work,
            "A skipped posture-wait handoff must leave held work available over unprotected Joy.");
        Require(claims.MarkDispatched(order.OrderId, 791, finishTick + 1) &&
            !claims.HasActiveEatingHolds && claims.GetReadyClaimForPawn(2, false, finishTick + 1) is not null,
            "Dispatch should stop per-tick meal polling while ordinary pending work remains.");

        WorkerDispatchStep NextStep(ActiveDispatchClaim heldClaim, int tick, int currentJobId,
            bool ingest = false, bool postureWait = false,
            bool discretionaryJoy = false, bool protectedJob = false) =>
            WorkerGuardrailScorer.GetPostMealDispatchStep(
                claims.GetReadyClaimForPawn(heldClaim.Order.PawnId, false, tick) == heldClaim,
                heldClaim.EatWaitStartedTick.HasValue,
                DispatchClaimCoordinator.IsTrackedMealRunningOrQueued(heldClaim, currentJobId, ingest, 0, null, false),
                0.35f, isIdleOrDiscretionaryJoy: discretionaryJoy, isPostureWait: postureWait,
                hasPlayerOrUrgentProtection: protectedJob);
    }

    internal static void FirstCompetingScanHoldsTargetWhenVanillaMealStarts()
    {
        var claims = new DispatchClaimCoordinator();
        var order = MealTestOrder();
        Require(claims.TryCreateClaim(order, true, 100), "The cook should claim the stove.");

        const int pollTick = 111;
        const int timeout = pollTick + WorkerGuardrailScorer.MaxEatBeforeWorkWaitTicks;
        Require(!claims.IsTargetHeldByAnotherPawnForMeal(2, order.Target, pollTick, Probe, forced: true) &&
            !claims.IsTargetHeldByAnotherPawnForMeal(2, order.Target, pollTick, Probe, emergency: true) &&
            !claims.IsTargetHeldByAnotherPawnForMeal(2, order.Target, pollTick),
            "Forced and emergency scans should neither block nor start a meal hold.");
        Require(claims.IsTargetHeldByAnotherPawnForMeal(2, order.Target, pollTick, Probe) &&
            claims.IsTargetHeldByAnotherPawnForMeal(2, order.Target, pollTick + 1) &&
            !claims.IsTargetHeldByAnotherPawnForMeal(2, order.Target, pollTick + 1, Probe, forced: true) &&
            !claims.IsTargetHeldByAnotherPawnForMeal(2, order.Target, pollTick + 1, Probe, emergency: true) &&
            !claims.IsTargetHeldByAnotherPawnForMeal(2, order.Target, timeout, Probe),
            "The first ordinary scan after a pawn starts eating from a nutrient paste dispenser should start a bounded hold.");

        // Model MealNutrientPaste, the final ingestible returned by the RimWorld adapter.
        (bool, int?) Probe(int pawnId) => pawnId == order.PawnId &&
            WorkerGuardrailScorer.IsVanillaMealIngest(0.34, isNutritionalFood: true, isDrug: false)
                ? (true, 456) : (false, null);
    }

    internal static void IneligibleVanillaIngestDoesNotHoldWork()
    {
        CheckIngest(0.60, isNutritionalFood: false, isDrug: true);
        CheckIngest(0.34, isNutritionalFood: true, isDrug: true);
        CheckIngest(0.34, isNutritionalFood: false, isDrug: false);
        CheckIngest(0.35, isNutritionalFood: true, isDrug: false);

        static void CheckIngest(double foodLevel, bool isNutritionalFood, bool isDrug)
        {
            var claims = new DispatchClaimCoordinator();
            var order = MealTestOrder();
            Require(claims.TryCreateClaim(order, true, 100), "The cook should claim the stove.");
            Require(!claims.IsTargetHeldByAnotherPawnForMeal(2, order.Target, 111, Probe) &&
                !claims.IsTargetHeldByAnotherPawnForMeal(2, order.Target, 112) &&
                claims.GetReadyClaimForPawn(order.PawnId, false, order.ExpiresTick) is null,
                "An ineligible Ingest job must neither block a competing worker nor extend the claim.");

            (bool, int?) Probe(int pawnId) => pawnId == order.PawnId &&
                WorkerGuardrailScorer.IsVanillaMealIngest(foodLevel, isNutritionalFood, isDrug)
                    ? (true, 456) : (false, null);
        }
    }

    internal static void SleepingRescuerStartsOrdinaryRescueDirectly()
    {
        var rescue = MealTestOrder() with { Category = AutomationCategory.MedicalTriage,
            Urgency = DispatchUrgency.LifeOrDeath, WorkGiverDefName = "DoctorRescue" };
        var tend = rescue with { WorkGiverDefName = "DoctorTendEmergency", AllowEmergencyPass = true };
        Require(EmergencyInterruptPolicy.ShouldStartRescueDirectly(rescue, true, true, true) &&
            !EmergencyInterruptPolicy.ShouldStartRescueDirectly(tend, false, true, true) &&
            !EmergencyInterruptPolicy.ShouldStartRescueDirectly(tend with { AllowEmergencyPass = false }, false, true, true) &&
            !EmergencyInterruptPolicy.ShouldStartRescueDirectly(rescue, true, false, true) &&
            !EmergencyInterruptPolicy.ShouldStartRescueDirectly(rescue, true, true, false),
            "Only an approved wake-up for ordinary rescue bypasses the sleep schedule and starts the job directly.");
    }

    internal static void PendingAssignmentsSurviveMoodFlipsAndYieldToBetterWorkers()
    {
        FoodTargetSnapshot stove = new(101, "Stove", 0, 0, FoodActionKind.CookMeal, 0, false, false);
        ExposedItemSnapshot stock = new(102, "Exposed stock", 0, 0, 60, 0, 2, false, true, true, false);
        var supply = HungryColony with { RawCookableNutrition = 2 };
        var fuel = FuelForecast(20, 0);
        PendingWorkerPreference incumbent = PendingWorkerPreference.None;
        WorkerNeedState improving = new(RestLevel: 0.36, MoodRate: 0.1);
        WorkerNeedState declining = improving with { MoodRate = -0.1 };
        WorkerNeedState rested = new(RestLevel: 0.85);

        Check(improving, declining, 1);
        incumbent = PendingWorkerPreference.Incumbent;
        Check(declining, improving, 1);
        Check(improving, declining, 1);
        Check(declining, improving, 1);
        Check(declining, rested, 2);

        var claims = new DispatchClaimCoordinator();
        var order = MealTestOrder();
        Require(claims.TryCreateClaim(order, false, 100) && claims.AcceptClaim(order.OrderId, 105),
            "The player should be able to accept the proposed cooking assignment.");
        var accepted = claims.GetActiveClaims().Single();
        DispatchClaimCoordinator.RefreshPendingOrder(accepted, order with
            { OrderId = "cooking-replan", CreatedTick = 110, ExpiresTick = 130 });
        Require(claims.GetReadyClaimForPawn(order.PawnId, false, order.ExpiresTick) == accepted &&
            claims.GetReadyClaimForPawn(order.PawnId, false, 130) is null,
            "Revalidating the same cooking assignment should preserve acceptance through the renewed window.");

        incumbent = accepted.WorkerPreference;
        Check(declining, rested, 1);
        Check(declining with { IsAsleep = true }, rested, 2);

        void Check(WorkerNeedState first, WorkerNeedState second, int expected)
        {
            var cooks = new[] { new FoodWorkerSnapshot(1, "First", 20, 0, true, false, false, false, Needs: first),
                new FoodWorkerSnapshot(2, "Second", 0, 0, true, false, false, false, Needs: second) };
            var refuelers = new[] { new FuelWorkerSnapshot(1, "First", 20, 0, true, false, false, Needs: first),
                new FuelWorkerSnapshot(2, "Second", 0, 0, true, false, false, Needs: second) };
            var haulers = new[] { new CrisisWorkerSnapshot(1, "First", 20, 0, true, false, false, Needs: first),
                new CrisisWorkerSnapshot(2, "Second", 0, 0, true, false, false, Needs: second) };

            Require(FoodSupplyChainPlanner.Plan(supply, [stove], cooks, false, false, 24, null,
                    (_, pawn, _) => Preference(pawn)).Actions.Single().WorkerPawnId == expected &&
                FuelSupplyChainPlanner.Plan(fuel, [], [], refuelers, false, 0, null, null, null, null,
                    workerPreference: (_, pawn, _, _, _, _) => Preference(pawn)).Actions.Single().WorkerPawnId == expected &&
                RecoveryCrisisPlanner.Plan([stock], [], haulers, false,
                    workerPreference: (_, pawn, _) => Preference(pawn)).Actions.Single().WorkerPawnId == expected,
                $"Cooking, refueling and recovery should assign worker {expected} with preference {incumbent}.");
        }

        PendingWorkerPreference Preference(int pawn) => pawn == 1 ? incumbent : PendingWorkerPreference.None;
    }

    private static DispatchOrder MealTestOrder() =>
        new("cook", AutomationCategory.FoodAndRecovery, DispatchUrgency.Critical, 1, "Cook",
            "CookMeals", new(DispatchTargetKind.Thing, 101, 0, 0), "Stove", "Low food", false, 100, 120);

    internal static void StressShiftsTravelCostWithoutDisqualifyingWorkers()
    {
        Require(WorkerGuardrailScorer.ComputeMoodDistancePenalty(MoodRiskLevel.Stable, Stress) == 0 &&
            WorkerGuardrailScorer.ComputeEffectiveTravelCost(4, MoodRiskLevel.ExtremeBreakRisk, default) == 4,
            "Stable workers and unstressful jobs should incur no mood penalty.");
        Require(WorkerGuardrailScorer.ComputeEffectiveTravelCost(-5, MoodRiskLevel.MinorBreakRisk, new(IsDark: true)) == 40 &&
            WorkerGuardrailScorer.ComputeMoodDistancePenalty(MoodRiskLevel.MajorBreakRisk, Stress) == 720 &&
            WorkerGuardrailScorer.ComputeMoodDistancePenalty(MoodRiskLevel.ExtremeBreakRisk, Stress) == 1800,
            "Mental-break risk should compound environmental stress and clamp negative distance.");

        ExposedItemSnapshot item = new(100, "Spoiling stock", 0, 0, 60, 0, 2, false, true, true, false, Stress);
        CrisisWorkerSnapshot atRisk = new(1, "Nearby hauler", 1, 0, true, true, true, MoodRiskLevel.MajorBreakRisk);
        CrisisWorkerSnapshot stable = new(2, "Stable hauler", 25, 0, true, true, true);
        Require(RecoveryCrisisPlanner.Plan([item], [], [atRisk, stable], false).Actions.Single() is
            { WorkerPawnId: 2, ActionKind: CrisisActionKind.HaulSpoilingFood } &&
            RecoveryCrisisPlanner.Plan([item], [], [atRisk], false).Actions.Single().WorkerPawnId == 1 &&
            RecoveryCrisisPlanner.Plan([item with { EnvironmentStress = default }], [], [atRisk, stable], false)
                .Actions.Single().WorkerPawnId == 1,
            "Urgent hauling should favor the stable worker in stressful conditions and keep the at-risk worker as fallback.");

        var tree = new TreeCandidateSnapshot(101, "Marked tree", 0, 0, 25, true, new(IsDark: true));
        FuelWorkerSnapshot riskyCutter = new(1, "Nearby cutter", 1, 0, true, true, false, MoodRiskLevel.ExtremeBreakRisk);
        FuelWorkerSnapshot stableCutter = new(2, "Stable cutter", 25, 0, true, true, false);
        var shortage = FuelForecast(0, 20);
        Require(FuelSupplyChainPlanner.Plan(shortage, [tree], [], [riskyCutter, stableCutter], false).Actions.Single() is
            { WorkerPawnId: 2, ActionKind: FuelChainActionKind.CutMarkedTree } &&
            FuelSupplyChainPlanner.Plan(shortage, [tree], [], [riskyCutter], false).Actions.Single().WorkerPawnId == 1,
            "A dark woodcutting job should prefer a stable cutter and still supply fuel with only an at-risk cutter.");
        var ready = FuelForecast(20, 0);
        ready = ready with { Consumers = [ready.Consumers[0] with { EnvironmentStress = Stress }] };
        Require(FuelSupplyChainPlanner.Plan(ready, [], [], [riskyCutter, stableCutter], false).Actions.Single() is
            { WorkerPawnId: 2, ActionKind: FuelChainActionKind.RefuelDevice },
            "Refueling should account for environmental stress at the consumer.");

        var chemfuelShortage = FuelForecast(0, 20, "Chemfuel");
        IReadOnlyList<RefineryIngredient> ingredients = [new(200, "WoodLog", 70, 70, 0)];
        var refinery = new RefineryBillCandidate(104, "Dark refinery", 0, 0, "Chemfuel", 35, true, "chemfuel-bill",
            new Dictionary<int, IReadOnlyList<RefineryIngredient>> { [1] = ingredients, [2] = ingredients },
            true, new(IsDark: true));
        var riskyRefiner = riskyCutter with { CanRefine = true };
        var stableRefiner = stableCutter with { CanRefine = true, CellX = 5 };
        Require(FuelSupplyChainPlanner.Plan(chemfuelShortage, [], [refinery], [riskyRefiner, stableRefiner], false)
                .Actions.Single() is { WorkerPawnId: 2, ActionKind: FuelChainActionKind.RefineChemfuel },
            "A dark powered refinery should favor the slightly farther stable worker.");
        var fallback = FuelSupplyChainPlanner.Plan(chemfuelShortage, [], [refinery], [riskyRefiner], false);
        Require(fallback.Actions.Single() is
            { WorkerPawnId: 1, ActionKind: FuelChainActionKind.RefineChemfuel, FuelDefName: "Chemfuel" } &&
            fallback.Alerts.Count == 0,
            "The only eligible worker should still be assigned to produce the required chemfuel batch.");

        FoodWorkerSnapshot riskyButcher = new(1, "Nearby butcher", 1, 0, false, true, true, false, MoodRiskLevel.MajorBreakRisk);
        FoodWorkerSnapshot stableButcher = new(2, "Stable butcher", 25, 0, false, true, true, false);
        FoodTargetSnapshot table = new(102, "Butcher table", 0, 0, FoodActionKind.ButcherCorpse, 0, false, false);
        Require(FoodSupplyChainPlanner.Plan(HungryColony, [table], [riskyButcher, stableButcher], false, false)
                .Actions.Single() is { WorkerPawnId: 2, ActionKind: FoodActionKind.ButcherCorpse } &&
            FoodSupplyChainPlanner.Plan(HungryColony, [table], [riskyButcher], false, false).Actions.Single().WorkerPawnId == 1,
            "Butchering should count as corpse work even without sampled stress and keep a fallback.");
        var prey = new FoodTargetSnapshot(103, "Marked prey", 0, 0, FoodActionKind.HuntMarkedPrey, 24, true, false);
        Require(FoodSupplyChainPlanner.Plan(HungryColony, [prey], [riskyButcher, stableButcher], false, false)
                .Actions.Single() is { WorkerPawnId: 2, ActionKind: FoodActionKind.HuntMarkedPrey },
            "Marked hunting should carry the implicit corpse penalty.");
    }

    internal static void LocalWorkersWinWithAdequateRoleCoverage()
    {
        CrisisPlantSnapshot blight = new(100, "Blighted rice", 0, 0, true, false, false, 0);
        Require(RecoveryCrisisPlanner.Plan([], [blight],
            [new(1, "Distant", 95, 0, true, true, true), new(2, "Local", 3, 2, true, true, true)], false)
            .Actions.Single() is { WorkerPawnId: 2, ActionKind: CrisisActionKind.CutBlightedPlant },
            "A local worker should contain the blight before one crosses the map.");

        Require(FuelSupplyChainPlanner.Plan(FuelForecast(20, 0), [], [],
            [new(1, "Distant", 95, 0, true, true, false), new(2, "Local", 3, 2, true, true, false)], false)
            .Actions.Single() is { WorkerPawnId: 2, ActionKind: FuelChainActionKind.RefuelDevice },
            "A local refueler should beat a cross-map worker.");

        var localFoodPlan = FoodSupplyChainPlanner.Plan(HungryColony with { RawCookableNutrition = 12 },
            [new(101, "Stove", 0, 0, FoodActionKind.CookMeal, 0, false, false),
             new(102, "Table", 0, 0, FoodActionKind.ButcherCorpse, 0, false, false)],
            [new(1, "Distant cook", 95, 0, true, false, false, false),
             new(2, "Local cook", 3, 2, true, true, false, false),
             new(3, "Backup butcher", 5, 0, false, true, false, false)], false, false);
        Require(localFoodPlan.Actions.Select(a => (a.ActionKind, a.WorkerPawnId)).SequenceEqual(
            [(FoodActionKind.CookMeal, 2), (FoodActionKind.ButcherCorpse, 3)]),
            "A local cook can take the stove when a second eligible butcher covers the other role.");

        var overlappingFoodPlan = FoodSupplyChainPlanner.Plan(HungryColony with { RawCookableNutrition = 2 },
            [new(101, "Stove", 0, 0, FoodActionKind.CookMeal, 0, false, false),
             new(102, "Table", 0, 0, FoodActionKind.ButcherCorpse, 0, false, false),
             new(103, "Marked prey", 0, 0, FoodActionKind.HuntMarkedPrey, 24, true, false)],
            [new(1, "A", 95, 0, true, false, false, false),
             new(2, "B", 1, 0, true, true, false, false),
             new(3, "C", 3, 0, false, true, true, false)], false, false);
        Require(overlappingFoodPlan.Actions.Select(a => (a.ActionKind, a.WorkerPawnId)).SequenceEqual(
            [(FoodActionKind.CookMeal, 1), (FoodActionKind.ButcherCorpse, 2), (FoodActionKind.HuntMarkedPrey, 3)]),
            "The distant dedicated cook should preserve distinct coverage for butchering and marked hunting.");

        var huntingColony = HungryColony with { RawCookableNutrition = 2, UnbutcheredCorpseNutrition = 0 };
        FoodTargetSnapshot stove = new(101, "Stove", 0, 0, FoodActionKind.CookMeal, 0, false, false);
        FoodTargetSnapshot firstPrey = new(103, "First prey", 2, 0, FoodActionKind.HuntMarkedPrey, 8, true, false);
        FoodTargetSnapshot secondPrey = firstPrey with { ThingId = 104, Label = "Second prey" };
        FoodWorkerSnapshot[] huntWorkers =
        [
            new(1, "A", 95, 0, true, false, false, false),
            new(2, "B", 1, 0, true, false, true, false),
            new(3, "C", 3, 0, false, false, true, false)
        ];
        Require(FoodSupplyChainPlanner.Plan(huntingColony, [stove, firstPrey], huntWorkers, false, false)
                .Actions.Select(a => (a.ActionKind, a.WorkerPawnId)).SequenceEqual(
                    [(FoodActionKind.CookMeal, 2), (FoodActionKind.HuntMarkedPrey, 3)]),
            "The local cook should take the stove when one hunter can cover all marked prey.");

        var twoPreyPlan = FoodSupplyChainPlanner.Plan(huntingColony, [stove, firstPrey, secondPrey], huntWorkers, false, false);
        var hunts = twoPreyPlan.Actions.Where(a => a.ActionKind == FoodActionKind.HuntMarkedPrey).ToArray();
        Require(twoPreyPlan.Actions.Single(a => a.ActionKind == FoodActionKind.CookMeal).WorkerPawnId == 1 &&
            hunts.Select(a => a.WorkerPawnId).Order().SequenceEqual([2, 3]) &&
            hunts.Select(a => a.TargetThingId).Order().SequenceEqual([firstPrey.ThingId, secondPrey.ThingId]) &&
            twoPreyPlan.NutritionShortfall - firstPrey.EstimatedNutrition - secondPrey.EstimatedNutrition == 0,
            "The dedicated cook should free both hunters to cover the remaining 16 nutrition with distinct prey.");

        var restrictedHuntPlan = FoodSupplyChainPlanner.Plan(huntingColony, [stove, firstPrey, secondPrey], huntWorkers,
            false, false, 24, (kind, pawnId, thingId) =>
                kind != FoodActionKind.HuntMarkedPrey || pawnId != 3 || thingId != secondPrey.ThingId);
        Require(restrictedHuntPlan.Actions.Select(a => (a.WorkerPawnId, a.TargetThingId)).SequenceEqual(
            [(1, stove.ThingId), (3, firstPrey.ThingId), (2, secondPrey.ThingId)]),
            "The first hunt should preserve the only worker who can reach the second prey.");

        SkillWorkerSnapshot distant = new(1, "Distant", 12, PassionTier.Major, 1, true, true, 95 * 95);
        SkillWorkerSnapshot local = new(2, "Local", 10, PassionTier.Minor, 0.8, true, true, 25);
        ManagedSkillTask task = new("wall", "Construction", TaskStakes.LowStakes, true, 0, 20, 8, 2);
        Require(SkillRoutingPlanner.SelectWorker(task, [distant, local], 0) is
            { PreferredPawnId: 2, IsApprenticeRoute: false } &&
            SkillRoutingPlanner.SelectWorker(task with { EnvironmentStress = Stress },
                [distant, local with { MoodRisk = MoodRiskLevel.MajorBreakRisk }], 0) is
            { PreferredPawnId: 1, IsApprenticeRoute: false },
            "Routine skill work should stay local when safe and favor the stable worker on stressful tasks.");

        distant = distant with { SkillLevel = 7, Passion = PassionTier.Minor };
        local = local with { SkillLevel = 6 };
        Require(SkillRoutingPlanner.SelectWorker(task, [distant, local], 0) is
            { PreferredPawnId: 2, IsApprenticeRoute: true } &&
            SkillRoutingPlanner.SelectWorker(task, [distant with { Passion = PassionTier.Major }, local], 0) is
            { PreferredPawnId: 1, IsApprenticeRoute: true },
            "Locality should break a one-level apprentice gap while preserving passion precedence.");
    }

    internal static void ProfilerEvictsOldSamplesAndResetsBothCycles()
    {
        var profiler = new TickBudgetProfiler();
        profiler.RecordUrgent(9600, 100_000);
        profiler.RecordForecast(6000);
        profiler.RecordForecast(12000, 800);
        for (int i = 1; i <= TickBudgetProfiler.WindowSize; i++)
            profiler.RecordUrgent(i * 120, i * 100);

        Require(profiler.Urgent == new TickCycleStatistics(16, 1020, 1920) { MaxAllocatedBytes = 1600 } &&
            profiler.Forecast == new TickCycleStatistics(2, 9000, 12000) { MaxAllocatedBytes = 800 } &&
            profiler.AmortizedMicrosecondsPerTick == 23.5,
            "The urgent window should evict the old maximum and amortize both averages by their cadences.");
        profiler.Reset();
        Require(profiler.Urgent == default && profiler.Forecast == default &&
            profiler.AmortizedMicrosecondsPerTick == 0, "Reset should clear both rolling windows.");
        profiler.RecordUrgent(120);
        Require(profiler.Urgent == new TickCycleStatistics(1, 120, 120),
            "Samples recorded after a reset should start a fresh window.");
    }

    internal static void FortyColonistsProduceDeterministicPlansWithinTickBudget()
    {
        int[] ids = Enumerable.Range(1, 40).ToArray();
        int X(int id) => id * 17 % 135;
        int Z(int id) => id * 13 % 95;
        MoodRiskLevel Mood(int id) => id % 7 == 0 ? MoodRiskLevel.MajorBreakRisk : MoodRiskLevel.Stable;
        string[] workTypes = ["Doctor", "Cooking", "Growing", "Construction", "Hauling"];
        var locks = new PriorityLockStore();
        var lastChange = new Dictionary<(int, string), int>();
        long urgentElapsed = 0;
        long forecastElapsed = 0;
        long maxUrgentBytes = 0;
        long maxForecastBytes = 0;

        // Warm both urgent paths and the forecast block before measuring repeated snapshots.
        var expectedUrgent = RunUrgent(forecastDue: false);
        RunUrgent(forecastDue: true);
        var expectedForecast = RunForecast();
        urgentElapsed = 0;
        forecastElapsed = 0;
        maxUrgentBytes = 0;
        maxForecastBytes = 0;
        Require(expectedUrgent.Medical.Count == 10 && expectedUrgent.Medical.All(a => a.EstimatedSlackTicks > 0) &&
            expectedUrgent.Medical.Select(a => a.PatientId).Distinct().Count() == 10 &&
            expectedUrgent.Medical.Select(a => a.DoctorId).Distinct().Count() == 10,
            "Each urgent patient should receive a distinct doctor with time to tend.");
        var expectedCrisis = expectedForecast.Crisis;
        Require(expectedCrisis.Forecast.Consumers.Count == 20 && expectedCrisis.Forecast.CriticalShortfallByFuel.Count == 2 &&
            expectedCrisis.Fuel.Actions.Select(a => a.ActionKind).Distinct().Count() == 3 &&
            expectedCrisis.Fuel.Actions.Select(a => a.WorkerPawnId).Distinct().Count() == expectedCrisis.Fuel.Actions.Count &&
            expectedCrisis.Fuel.Actions.Select(a => a.TargetThingId).Distinct().Count() == expectedCrisis.Fuel.Actions.Count,
            "The fuel plan should forecast both shortages and assign refills, trees and refinery bills without duplicate work.");
        Require(expectedForecast.Food.Actions.Select(a => a.ActionKind).SequenceEqual(
            [FoodActionKind.CookMeal, FoodActionKind.ButcherCorpse, FoodActionKind.HuntMarkedPrey]) &&
            expectedForecast.Food.Actions.Select(a => a.WorkerPawnId).Distinct().Count() == 3 &&
            expectedCrisis.Recovery.Actions.Count == 8 &&
            expectedCrisis.Recovery.Actions.Select(a => a.TargetThingId).Distinct().Count() == 8 &&
            expectedCrisis.Recovery.Actions.Select(a => a.WorkerPawnId).Distinct().Count() == 8 &&
            expectedForecast.Skill is { IsApprenticeRoute: false } &&
            expectedForecast.Baseline.Count == workTypes.Length * 2 &&
            expectedForecast.Baseline.All(p => p.ProposedPriority is >= 1 and <= 4),
            "The colony should cover all three food roles, cap recovery, route routine work and staff baseline coverage.");

        int duration = TickBudgetProfiler.WindowSize * TickBudgetProfiler.ForecastIntervalTicks;
        for (int tick = TickBudgetProfiler.UrgentIntervalTicks; tick <= duration; tick += TickBudgetProfiler.UrgentIntervalTicks)
        {
            bool forecastDue = tick % TickBudgetProfiler.ForecastIntervalTicks == 0;
            var urgent = RunUrgent(forecastDue);
            Require(expectedUrgent.Medical.SequenceEqual(urgent.Medical) &&
                (forecastDue ? urgent.Crisis is null : urgent.Crisis is { } crisis && SameCrisis(expectedCrisis, crisis)),
                "Repeating identical crisis snapshots should give identical urgent plans.");

            if (!forecastDue)
                continue;

            var forecast = RunForecast();
            Require(SameCrisis(expectedCrisis, forecast.Crisis) &&
                expectedForecast.Food.Actions.SequenceEqual(forecast.Food.Actions) &&
                expectedForecast.Food.Alerts.SequenceEqual(forecast.Food.Alerts) &&
                expectedForecast.Skill == forecast.Skill && expectedForecast.Baseline.SequenceEqual(forecast.Baseline),
                "Repeating identical colony snapshots should give identical forecast plans.");
        }

        double urgentMicroseconds = TickBudgetProfiler.ToMicroseconds(urgentElapsed);
        double forecastMicroseconds = TickBudgetProfiler.ToMicroseconds(forecastElapsed);
        double overhead = (urgentMicroseconds + forecastMicroseconds) / duration;
        double urgentAverage = urgentMicroseconds / (duration / TickBudgetProfiler.UrgentIntervalTicks);
        double forecastAverage = forecastMicroseconds / (duration / TickBudgetProfiler.ForecastIntervalTicks);
        Console.WriteLine($"PROFILE 40-colonist sustained-crisis: urgent={urgentAverage:0.0}us ({maxUrgentBytes} B peak), forecast={forecastAverage:0.0}us ({maxForecastBytes} B peak), amortized={overhead:0.00}us/tick (budget 500us/tick)");
        Require(overhead < 500,
            $"Snapshot and planning overhead was {overhead:0.##} µs/tick.");
        Require(maxUrgentBytes < 2 * 1024 * 1024 && maxForecastBytes < 512 * 1024,
            $"Peak allocation per cycle was {maxUrgentBytes:N0} bytes urgent and {maxForecastBytes:N0} bytes forecast.");

        (IReadOnlyList<TriageAssignment> Medical, CrisisPlans? Crisis) RunUrgent(bool forecastDue)
        {
            long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            var patients = ids.TakeLast(10).Select(i => new PatientTriageSnapshot(i, $"Patient {i}", X(i), Z(i), 1800 + 20 * i,
                true, false, true, false, false, true)).ToArray();
            var doctors = ids.Take(12).Select(i => new DoctorCandidateSnapshot(i, $"Doctor {i}", 0.5 + i * 0.05,
                true, true, false, false, true, false)).ToArray();
            var edges = (from doctor in doctors from patient in patients select new DoctorPatientEdge(doctor.PawnId,
                patient.PatientId, true, (int)WorkerGuardrailScorer.ManhattanDistance(X(doctor.PawnId), Z(doctor.PawnId),
                    patient.CellX, patient.CellZ) * 8, 60, 180)).ToArray();
            var medical = MedicalTriagePlanner.Plan(patients, doctors, edges);
            CrisisPlans? crisis = forecastDue ? null : RunCrisis();
            urgentElapsed += Stopwatch.GetTimestamp() - start;
            maxUrgentBytes = Math.Max(maxUrgentBytes, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
            return (medical, crisis);
        }

        CrisisPlans RunCrisis()
        {
            var crisisWorkers = ids.Select(i => new CrisisWorkerSnapshot(i, $"Colonist {i}", X(i), Z(i), true, i % 3 != 0, true, Mood(i))).ToArray();
            var fuelWorkers = ids.Select(i => new FuelWorkerSnapshot(i, $"Colonist {i}", X(i), Z(i), true, i % 3 != 0, i % 2 == 0, Mood(i))).ToArray();
            var items = Enumerable.Range(100, 80).Select(i => new ExposedItemSnapshot(i, "Exposed stack", X(i), Z(i), 100 + i, 6,
                2 + i % 30, true, i % 5 == 0, true, false, i % 4 == 0 ? Stress : default)).ToArray();
            var plants = Enumerable.Range(200, 40).Select(i => new CrisisPlantSnapshot(i, "Crop", X(i), Z(i), i % 10 == 0,
                true, i % 3 == 0, 18)).ToArray();
            var consumers = Enumerable.Range(300, 20).Select(i => new FuelConsumerSnapshot(i, "Fuel device",
                i < 310 ? "WoodLog" : "Chemfuel", X(i), Z(i), 0, 30, 12, 15, true, true,
                FuelConsumptionKind.Continuous, 1, false, 0, i % 3 == 0, -1, 0)).ToArray();
            var trees = Enumerable.Range(400, 15).Select(i => new TreeCandidateSnapshot(i, "Marked tree", X(i), Z(i), 20, true)).ToArray();
            var refineries = Enumerable.Range(500, 10).Select(i => new RefineryBillCandidate(i, "Refinery", X(i), Z(i),
                "Chemfuel", 35, true, $"bill-{i}", ids.Where(id => id % 2 == 0).ToDictionary(id => id,
                    _ => (IReadOnlyList<RefineryIngredient>)[new(i + 1000, "RawFungus", 70, 70, 0.05)]), true)).ToArray();
            FuelStockSnapshot[] stocks = [new("WoodLog", 36)];

            var forecast = FuelPowerForecaster.Evaluate(consumers, [], stocks);
            var fuel = FuelSupplyChainPlanner.Plan(forecast, trees, refineries, fuelWorkers, false, surplusFoodNutrition: 100);
            var recovery = RecoveryCrisisPlanner.Plan(items, plants, crisisWorkers, true);
            return new(forecast, fuel, recovery);
        }

        (CrisisPlans Crisis, FoodSupplyChainPlan Food, SkillRoutingDecision? Skill, IReadOnlyList<WorkPriorityProposal> Baseline) RunForecast()
        {
            long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            var pawns = ids.Select(i => new PawnWorkSnapshot(i, $"Colonist {i}", workTypes.ToDictionary(work => work,
                _ => new WorkTypeAptitude(false, 0, new(true, 4 + i % 13, PassionTier.Minor), 1)))).ToArray();
            var demands = workTypes.Select(work => new WorkTypeDemandSnapshot(work, work, false, true, 2, 4, true)).ToArray();
            var baseline = BaselinePriorityOptimizer.Evaluate(pawns, demands, locks, lastChange, 600);
            var crisis = RunCrisis();
            var foodWorkers = ids.Select(i => new FoodWorkerSnapshot(i, $"Colonist {i}", X(i), Z(i), i % 3 == 0, i % 4 == 0, i % 5 == 0, true, Mood(i))).ToArray();
            FoodTargetSnapshot[] foodTargets =
            [
                new(600, "Stove", 4, 5, FoodActionKind.CookMeal, 0, false, false),
                new(601, "Butcher table", 6, 4, FoodActionKind.ButcherCorpse, 0, false, false),
                new(602, "Marked prey", 25, 50, FoodActionKind.HuntMarkedPrey, 20, true, false)
            ];
            var food = FoodSupplyChainPlanner.Plan(HungryColony with { DailyNutritionDemand = 64, RawCookableNutrition = 32 },
                foodTargets, foodWorkers, false, false);
            var skillWorkers = ids.Select(i => new SkillWorkerSnapshot(i, $"Colonist {i}", 4 + i % 13, PassionTier.Minor,
                i % 13, true, i % 4 != 0, X(i) * X(i) + Z(i) * Z(i), MoodRisk: Mood(i))).ToArray();
            var task = new ManagedSkillTask("wall", "Construction", TaskStakes.LowStakes, true, 0, 20, 8, 3);
            var skill = SkillRoutingPlanner.SelectWorker(task, skillWorkers, 600);
            forecastElapsed += Stopwatch.GetTimestamp() - start;
            maxForecastBytes = Math.Max(maxForecastBytes, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
            return (crisis, food, skill, baseline);
        }
    }

    private readonly record struct CrisisPlans(FuelPowerForecast Forecast, FuelSupplyChainPlan Fuel, RecoveryCrisisPlan Recovery);

    private static bool SameCrisis(CrisisPlans expected, CrisisPlans actual) =>
        expected.Forecast.Consumers.SequenceEqual(actual.Forecast.Consumers) &&
        SameTotals(expected.Forecast.TotalShortfallByFuel, actual.Forecast.TotalShortfallByFuel) &&
        SameTotals(expected.Forecast.CriticalShortfallByFuel, actual.Forecast.CriticalShortfallByFuel) &&
        SameFuelActions(expected.Fuel.Actions, actual.Fuel.Actions) &&
        expected.Fuel.Alerts.SequenceEqual(actual.Fuel.Alerts) &&
        expected.Recovery.Actions.SequenceEqual(actual.Recovery.Actions) &&
        expected.Recovery.Alerts.SequenceEqual(actual.Recovery.Alerts);

    private static bool SameTotals(IReadOnlyDictionary<string, int> expected, IReadOnlyDictionary<string, int> actual) =>
        expected.Count == actual.Count && expected.All(pair => actual.TryGetValue(pair.Key, out int units) && units == pair.Value);

    private static bool SameFuelActions(IReadOnlyList<FuelChainAction> expected, IReadOnlyList<FuelChainAction> actual) =>
        expected.Count == actual.Count && expected.Zip(actual).All(pair =>
            (pair.First with { Ingredients = null, RefillSource = null }) ==
            (pair.Second with { Ingredients = null, RefillSource = null }) &&
            (pair.First.Ingredients ?? []).SequenceEqual(pair.Second.Ingredients ?? []) &&
            (pair.First.RefillSource?.StackIds ?? []).SequenceEqual(pair.Second.RefillSource?.StackIds ?? []));

    private static FuelPowerForecast FuelForecast(int allocated, int shortfall, string fuel = "WoodLog")
    {
        ConsumerFuelProjection consumer = new(99, "Hospital generator", fuel, 0, 0, 4, 24,
            allocated + shortfall, allocated, shortfall, true, false, allocated > 0, DispatchUrgency.Critical, "Low fuel");
        var shortfalls = new Dictionary<string, int> { [fuel] = shortfall };
        return new([consumer], shortfalls, shortfalls);
    }
}
