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

    internal static void HospitalGeneratorSuppressedWhenAlternatePowerAndBatteriesCoverLoad()
    {
        var generator = Consumer(1, 6) with { PowerNetId = 0, RatedPowerOutputWatts = 300 };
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
        var generator = Consumer(2, 12) with { PowerNetId = 0, RatedPowerOutputWatts = 300 };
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

    private static FuelConsumerSnapshot Consumer(int id, double fuel) => new(
        id, $"Consumer {id}", "Wood", 0, 0, fuel, 48, 24, 6,
        true, true, FuelConsumptionKind.Continuous, 1, false, 0, false, -1, 0);
}
