using System.Linq;
using OptimalWork.Core;

namespace OptimalWork.Tests;

internal static class RecoveryCrisisPlannerTests
{
    internal static void DeterioratingMedicineAndRottingMealsOutrankOutdoorStoneChunks()
    {
        var stone = Item(1, value: 1000, deterioration: 0);
        var medicine = Item(2, value: 100, deterioration: 3) with { IsCriticalSupply = true };
        var meals = Item(3, value: 50, deterioration: 0) with { HoursUntilRot = 4, IsCriticalSupply = true };
        var plan = RecoveryCrisisPlanner.Plan([stone, medicine, meals], [], [Worker(1), Worker(2), Worker(3)], false);

        Program.Require(RecoveryCrisisPlanner.ComputeAvoidableLossScore(stone) == 0 &&
            plan.Actions.Select(a => a.TargetThingId).SequenceEqual([3, 2]),
            "Recover rotting meals and deteriorating medicine in score order, leaving durable stone alone.");
    }

    internal static void BlightedPlantsTakePriorityOverRoutinePerishableHauling()
    {
        var blight = Crop(2) with { IsBlighted = true };
        var plan = RecoveryCrisisPlanner.Plan([Item(1)], [blight], [Worker(1)], false);

        Program.Require(plan.Actions.Single() is { ActionKind: CrisisActionKind.CutBlightedPlant,
            TargetThingId: 2, Urgency: DispatchUrgency.Critical }, "The available worker must cut the blight first.");
    }

    internal static void ColdSnapElevatesHarvestableOutdoorCropsBeforeTheyDie()
    {
        var lowerYield = Crop(1);
        var higherYield = Crop(2) with { EstimatedYieldValue = 50 };
        var sheltered = Crop(3) with { ThreatenedByWeather = false, EstimatedYieldValue = 100 };
        var immature = Crop(4) with { IsHarvestableNow = false, EstimatedYieldValue = 100 };
        var plants = new[] { lowerYield, higherYield, sheltered, immature };

        var plan = RecoveryCrisisPlanner.Plan([Item(5)], plants, [Worker(1), Worker(2)], true);
        Program.Require(plan.Actions.Select(a => a.TargetThingId).SequenceEqual([2, 1]) &&
            plan.Actions.All(a => a is { ActionKind: CrisisActionKind.EmergencyHarvestCrop, Urgency: DispatchUrgency.High }),
            "Harvest threatened, harvestable crops in yield order before exposure hauling.");
        Program.Require(RecoveryCrisisPlanner.Plan([], plants, [Worker(1)], false).Actions.Count == 0,
            "The same crops should not generate crisis orders after the weather clears.");
    }

    internal static void WeatherRescueHarvestsAnEightyPercentCropButLeavesABelowThresholdCrop()
    {
        var harvestable = Crop(1) with { Label = "80% grown rice", IsHarvestableNow = true };
        var tooYoung = Crop(2) with { Label = "40% grown rice", IsHarvestableNow = false };
        var plan = RecoveryCrisisPlanner.Plan([], [tooYoung, harvestable], [Worker(1), Worker(2)], true);

        Program.Require(plan.Actions.Single() is { TargetThingId: 1, ActionKind: CrisisActionKind.EmergencyHarvestCrop },
            "Rescue the pre-maturity crop reported harvestable by the game, leaving the crop below the harvest threshold.");
    }

    internal static void FreezerOutageHaulsSpoilingFoodOrEmitsColdStorageBlockerAlert()
    {
        var food = Item(1) with { IsInWarmFreezer = true, HoursUntilRot = 5 };
        var lessUrgentFood = food with { ThingId = 2, HoursUntilRot = 6 };
        var blocked = food with { ThingId = 3, HasValidStorageDestination = false };
        var plan = RecoveryCrisisPlanner.Plan([lessUrgentFood, blocked, food], [], [Worker(1), Worker(2)], false);

        Program.Require(plan.Actions.Select(a => (a.TargetThingId, a.ActionKind, a.Urgency)).SequenceEqual(
            [(1, CrisisActionKind.HaulSpoilingFood, DispatchUrgency.Critical),
             (2, CrisisActionKind.HaulSpoilingFood, DispatchUrgency.High)]),
            "Use cold storage in deadline order, with a critical threshold strictly below six hours.");
        Program.Require(plan.Alerts.Single() is { FocusThingId: 3, IsCritical: true,
            Label: "Freezer outage: no valid cold storage for spoiling food" },
            "The blocked stack should raise a critical cold-storage alert instead of producing a haul order.");
    }

    internal static void FreezerWithValidColdStorageAndNoHaulersHasNoStorageBlocker()
    {
        var food = Item(1) with { IsInWarmFreezer = true, HoursUntilRot = 5, HasValidStorageDestination = true };
        var plan = RecoveryCrisisPlanner.Plan([food], [], [], false);

        Program.Require(plan.Actions.Count == 0 && plan.Alerts.Count == 0,
            "A valid cold destination should not be reported missing when there are no available haulers.");
    }

    internal static void HigherPriorityWarmStockpileBlocksAnOtherwiseUsableColdBackup()
    {
        const int normal = 2;
        const int important = 4;
        var food = Item(1) with
        {
            IsInWarmFreezer = true,
            HoursUntilRot = 5,
            // Normal warm source, Important warm competitor, Normal cold backup.
            ColdStoragePriorities = new(normal, important)
        };
        var blocked = RecoveryCrisisPlanner.Plan([food], [], [Worker(1)], false);
        var resolved = RecoveryCrisisPlanner.Plan(
            [food with { ColdStoragePriorities = new(important, important) }], [], [Worker(1)], false);

        Program.Require(blocked.Actions.Count == 0 && blocked.Alerts.Single() is { FocusThingId: 1, IsCritical: true,
            Label: "Freezer outage: higher-priority warm stockpile blocks cold backup" },
            "Report the competing warm stockpile instead of scheduling a haul vanilla would undo.");
        Program.Require(resolved.Alerts.Count == 0 &&
            resolved.Actions.Single() is { TargetThingId: 1, ActionKind: CrisisActionKind.HaulSpoilingFood },
            "Matching the warm competitor's priority should allow the rescue because vanilla will not haul to equal priority.");
    }

    internal static void ExposedItemWithoutValidStorageDestinationIsNotDispatched()
    {
        var blocked = Item(1, value: 1000) with { HasValidStorageDestination = false };
        var reachable = Item(2);
        var plan = RecoveryCrisisPlanner.Plan([blocked, reachable], [], [Worker(1)], false);
        Program.Require(plan.Actions.Single().TargetThingId == 2,
            "An exposed item without valid storage cannot displace a recoverable item.");
    }

    internal static void SingleWorkerIsNeverDoubleAssignedAcrossCrises()
    {
        var plant = Crop(1) with { IsBlighted = true };
        var food = Item(2) with { IsInWarmFreezer = true, HoursUntilRot = 4 };
        var plan = RecoveryCrisisPlanner.Plan([food, Item(3)], [plant, plant, Crop(4)], [Worker(1), Worker(2)], true,
            (kind, pawn, _) => kind != CrisisActionKind.CutBlightedPlant || pawn == 2);

        Program.Require(plan.Actions.Select(a => (a.WorkerPawnId, a.TargetThingId)).SequenceEqual([(2, 1), (1, 2)]),
            "Use the reachable backup for blight, claim the plant only once, and assign each worker at most one crisis.");
    }

    private static ExposedItemSnapshot Item(int id, double value = 100, double deterioration = 3) =>
        new(id, $"Item {id}", 0, 0, value, deterioration, double.PositiveInfinity, true, false, true, false);

    private static CrisisPlantSnapshot Crop(int id) => new(id, $"Crop {id}", 0, 0, false, true, true, 20);

    private static CrisisWorkerSnapshot Worker(int id) => new(id, $"Worker {id}", 0, 0, true, true, true);
}
