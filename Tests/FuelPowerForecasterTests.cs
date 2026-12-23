using System.Linq;
using OptimalWork.Core;
using static OptimalWork.Tests.Program;

namespace OptimalWork.Tests;

internal static class FuelPowerForecasterTests
{
    internal static void SingleDayBurnForecastSubtractsOnboardFuelAndAppliesRain()
    {
        var torch = Consumer(1, 6) with { IsExposedToRain = true, ExtraDailyRainBurn = 12 };
        var forecast = FuelPowerForecaster.Evaluate([torch], [], []);
        var projection = forecast.Consumers.Single();

        Require(projection.EffectiveDailyBurn == 36 && projection.HoursRemaining == 4,
            "Rain must shorten the fuel runway.");
        Require(projection.HorizonFuelDeficit == 30 && forecast.TotalShortfallByFuel["Wood"] == 30,
            "Only the one-day burn not already on board should be counted as a deficit.");
        Require(projection.ReadyForRefuelNow, "Enabled auto-refuel should be ready at the threshold.");
    }

    internal static void EarliestThreatenedConsumerReceivesAvailableStockFirstWithoutDoubleCounting()
    {
        var tiedLaterId = Consumer(3, 4);
        var tiedEarlierId = Consumer(2, 4);
        var later = Consumer(1, 12);
        var forecast = FuelPowerForecaster.Evaluate([later, tiedLaterId, tiedEarlierId], [],
            [new FuelStockSnapshot("Wood", 24)]);

        Require(forecast.Consumers[0] is { ThingId: 2, AllocatedStock: 20, UncoveredShortfall: 0 },
            "The earlier depletion should get first access, with thing ID breaking the tie.");
        Require(forecast.Consumers[1] is { ThingId: 3, AllocatedStock: 4, UncoveredShortfall: 16 } &&
            forecast.Consumers[2] is { ThingId: 1, AllocatedStock: 0, UncoveredShortfall: 12 },
            "Later allocations must use only the remaining stock.");
        Require(forecast.TotalShortfallByFuel["Wood"] == 28,
            "The map shortfall must reflect shared stock only once.");
    }

    internal static void CompatibleFuelsCoverBothConsumersFromRemainingStock()
    {
        var first = Consumer(1, 0) with
        {
            FuelDefName = "FuelA", DailyBurnRate = 5, CompatibleFuelDefNames = ["FuelB", "FuelA"]
        };
        var second = first with { ThingId = 2, Label = "Consumer 2" };
        var forecast = FuelPowerForecaster.Evaluate([second, first], [],
            [new FuelStockSnapshot("FuelA", 5), new FuelStockSnapshot("FuelB", 5)]);

        Require(forecast.Consumers[0] is { ThingId: 1, FuelDefName: "FuelA", AllocatedStock: 5, UncoveredShortfall: 0 } &&
            forecast.Consumers[1] is { ThingId: 2, FuelDefName: "FuelB", AllocatedStock: 5, UncoveredShortfall: 0 } &&
            forecast.TotalShortfallByFuel.Count == 0,
            "After the first consumer takes the primary fuel, the second should use the remaining compatible fuel.");
    }

    internal static void HospitalGeneratorSuppressedWhenAlternatePowerAndBatteriesCoverLoad()
    {
        var generator = Generator(1, 6, 300);
        var grid = new PowerNetSnapshot(0, 100, 300, 200, 75, true);
        var batteryCovered = FuelPowerForecaster.Evaluate([generator], [grid], []);
        var surplusCovered = FuelPowerForecaster.Evaluate([generator],
            [grid with { NonFueledGenerationWatts = 200, StoredBatteryWd = 0 }], []);

        Require(batteryCovered.Consumers.Single() is { IsCriticalThreat: false, Urgency: DispatchUrgency.High } &&
            surplusCovered.Consumers.Single().IsCriticalThreat == false,
            "An exact 75 Wd reserve or sufficient alternate generation should avoid hospital escalation.");
        Require(batteryCovered.CriticalShortfallByFuel.Count == 0,
            "Covered power loss must not produce a critical fuel shortfall.");
    }

    internal static void HospitalTorchOrSoleGeneratorEscalatesAsCriticalThreat()
    {
        var torch = Consumer(1, 6) with { IsCriticalLoad = true, AutoRefuelEnabled = false };
        var generator = Generator(2, 12, 300);
        var unrelated = Consumer(3, 2);
        var grid = new PowerNetSnapshot(0, 0, 300, 200, 99, true);
        var forecast = FuelPowerForecaster.Evaluate([unrelated, generator, torch], [grid],
            [new FuelStockSnapshot("Wood", 5)]);

        Require(forecast.Consumers[0] is
            {
                ThingId: 1, IsCriticalThreat: true, Urgency: DispatchUrgency.Critical,
                AutoRefuelBlocked: true, ReadyForRefuelNow: false, AllocatedStock: 5
            }, "The hospital torch should get first allocation and surface the player's auto-refuel block.");
        Require(forecast.Consumers[1] is { ThingId: 2, IsCriticalThreat: true, Urgency: DispatchUrgency.Critical },
            "The hospital grid needs 100 Wd after the generator depletes. 99 Wd cannot cover it.");
        Require(forecast.Consumers[2].ThingId == 3 && forecast.CriticalShortfallByFuel["Wood"] == 25,
            "Critical shortfall should include both hospital devices and exclude unrelated fuel demand.");
    }

    internal static void FlickedOffGeneratorIsIgnoredForOptimalPowerCoexistence()
    {
        var idleGenerator = Consumer(1, 0) with { PowerNetId = 0, RatedPowerOutputWatts = 300, IsActive = false };
        var grid = new PowerNetSnapshot(0, 0, 0, 200, 0, true);
        var active = Consumer(2, 6);

        var forecast = FuelPowerForecaster.Evaluate([idleGenerator, active], [grid],
            [new FuelStockSnapshot("Wood", 18)]);

        Require(forecast.Consumers.Single() is { ThingId: 2, AllocatedStock: 18 } &&
            forecast.TotalShortfallByFuel.Count == 0,
            "A flicked-off generator must neither raise a threat nor consume shared fuel stock.");
    }

    internal static void IntermittentStoveUsesDutyCycleInsteadOfFullContinuousBurn()
    {
        var stove = Consumer(1, 3) with
        {
            ConsumptionKind = FuelConsumptionKind.UseDependent,
            EstimatedDutyCycle = 0.25,
            IsExposedToRain = true,
            ExtraDailyRainBurn = 12
        };

        var forecast = FuelPowerForecaster.Evaluate([stove, stove with { ThingId = 2, EstimatedDutyCycle = 0 }], [], []);

        Require(forecast.Consumers[0] is { EffectiveDailyBurn: 6, HoursRemaining: 12, HorizonFuelDeficit: 3 },
            "The stove should forecast burn at one quarter of full usage.");
        Require(double.IsPositiveInfinity(forecast.Consumers[1].HoursRemaining) &&
            forecast.Consumers[1].HorizonFuelDeficit == 0,
            "An unused stove should forecast no fuel draw.");
    }

    internal static void StaggeredGeneratorLossesShareOneBatteryReserve()
    {
        var early = Generator(1, 4, 1000);
        var late = Generator(2, 6, 1000);
        var grid = new PowerNetSnapshot(0, 0, 2000, 800, 500, true);

        var blackout = FuelPowerForecaster.Evaluate([late, early], [grid], []);
        var covered = FuelPowerForecaster.Evaluate([late, early], [grid with { StoredBatteryWd = 600 }], []);

        Require(blackout.Consumers.All(projection => projection.IsCriticalThreat),
            "Both losses contribute to the blackout, even though the first leaves enough live generation.");
        Require(covered.Consumers.All(projection => !projection.IsCriticalThreat),
            "An exact 600 Wd reserve should sustain the load through hour 24.");
    }

    internal static void ExistingDeficitDrainsBatteryBeforeGeneratorDepletes()
    {
        var generator = Generator(1, 6, 300);
        var grid = new PowerNetSnapshot(0, 0, 300, 500, 400, true);

        var forecast = FuelPowerForecaster.Evaluate([generator], [grid], []);

        Require(forecast.Consumers.Single().IsCriticalThreat,
            "The initial deficit spends 50 Wd before shutdown, leaving less than the 375 Wd needed afterward.");
    }

    internal static void EmptyGeneratorDoesNotSubtractAnotherGeneratorsOutput()
    {
        var empty = Generator(1, 0, 0) with { RatedPowerOutputWatts = 1000 };
        var full = Generator(2, 48, 1000);
        var grid = new PowerNetSnapshot(0, 0, 1000, 500, 0, true);

        var forecast = FuelPowerForecaster.Evaluate([empty, full], [grid], []);

        Require(forecast.Consumers.All(projection => !projection.IsCriticalThreat),
            "The empty generator's rated output cannot erase the running generator's coverage.");
    }

    internal static void EmptySoleSourceIsCriticalWhenBatteryCannotCoverExistingDeficit()
    {
        var empty = Generator(1, 0, 0) with { RatedPowerOutputWatts = 1000 };
        var grid = new PowerNetSnapshot(0, 0, 0, 500, 499, true);

        var blackout = FuelPowerForecaster.Evaluate([empty], [grid], [new FuelStockSnapshot("Wood", 24)]);
        var covered = FuelPowerForecaster.Evaluate([empty], [grid with { StoredBatteryWd = 500 }], []);

        Require(blackout.Consumers.Single() is { IsCriticalThreat: true, Urgency: DispatchUrgency.Critical },
            "An empty sole source must surface recovery as critical even when refuel stock is ready.");
        Require(!covered.Consumers.Single().IsCriticalThreat,
            "An empty generator is not a critical threat when batteries sustain the load through hour 24.");
    }

    internal static void DryTorchesCannotShareOneWholeFuelItem()
    {
        var first = Consumer(1, 0) with { DailyBurnRate = 0.5 };
        var second = first with { ThingId = 2 };
        var forecast = FuelPowerForecaster.Evaluate([second, first], [], [new FuelStockSnapshot("Wood", 1)]);

        Require(forecast.Consumers[0] is { ThingId: 1, HorizonFuelDeficit: 0.5, AllocatedStock: 1, UncoveredShortfall: 0 } &&
            forecast.Consumers[1] is { ThingId: 2, HorizonFuelDeficit: 0.5, AllocatedStock: 0, UncoveredShortfall: 1 } &&
            forecast.TotalShortfallByFuel["Wood"] == 1,
            "One indivisible log must cover only the first torch.");
    }

    internal static void FuelPerItemConvertsReserveDemandBeforeRounding()
    {
        var consumer = Consumer(1, 19) with { FuelPerItem = 2 };
        var forecast = FuelPowerForecaster.Evaluate([consumer], [], [new FuelStockSnapshot("Wood", 2)]);

        Require(forecast.Consumers.Single() is { HorizonFuelDeficit: 5, AllocatedStock: 2, UncoveredShortfall: 1 },
            "A five-unit deficit with two units per log requires three logs.");
    }

    internal static void ExactHorizonFuelIsRoutineEvenWhenReadyToRefuel()
    {
        var consumer = Consumer(1, 24) with { AutoRefuelThresholdFuel = 24 };
        var forecast = FuelPowerForecaster.Evaluate([consumer], [], []);

        Require(forecast.Consumers.Single() is
            { HoursRemaining: 24, ReadyForRefuelNow: true, UncoveredShortfall: 0, Urgency: DispatchUrgency.Routine },
            "A consumer that reaches the horizon exactly has routine reserve urgency even when ready for refueling.");
    }

    internal static void SubHorizonFuelIsHighOnlyWhenStockCannotCoverTheDeficit()
    {
        var consumer = Consumer(1, 6);
        var covered = FuelPowerForecaster.Evaluate([consumer], [], [new FuelStockSnapshot("Wood", 18)]);
        var shortStock = FuelPowerForecaster.Evaluate([consumer], [], [new FuelStockSnapshot("Wood", 17)]);

        Require(covered.Consumers.Single() is { ReadyForRefuelNow: true, Urgency: DispatchUrgency.Routine } &&
            shortStock.Consumers.Single() is { ReadyForRefuelNow: true, UncoveredShortfall: 1, Urgency: DispatchUrgency.High },
            "The post-allocation shortage changes reserve urgency independently of refill readiness.");
    }

    internal static void BrokenGeneratorStillNeedsFuelButRefuelingCannotRestorePower()
    {
        var broken = Generator(1, 0, 0) with { RatedPowerOutputWatts = 1000, DailyBurnRate = 22, IsBrokenDown = true };
        var grid = new PowerNetSnapshot(0, 0, 0, 800, 0, true);
        var forecast = FuelPowerForecaster.Evaluate([broken], [grid], []);

        Require(forecast.Consumers.Single() is { HorizonFuelDeficit: 22, IsCriticalThreat: false },
            "A switched-on broken generator still has fuel demand, but fuel alone cannot restore critical power.");
    }

    private static FuelConsumerSnapshot Generator(int id, double fuel, double watts) =>
        Consumer(id, fuel) with { PowerNetId = 0, RatedPowerOutputWatts = watts, LivePowerOutputWatts = watts };

    private static FuelConsumerSnapshot Consumer(int id, double fuel) => new(
        id, $"Consumer {id}", "Wood", 0, 0, fuel, 48, 24, 6,
        true, true, FuelConsumptionKind.Continuous, 1, false, 0, false, -1, 0);
}
