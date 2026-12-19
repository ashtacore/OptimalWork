using System;
using System.Collections.Generic;

namespace OptimalWork.Core;

public static class FuelPowerForecaster
{
    private const double HoursPerDay = 24.0;

    public static FuelPowerForecast Evaluate(
        IReadOnlyList<FuelConsumerSnapshot> consumers,
        IReadOnlyList<PowerNetSnapshot> nets,
        IReadOnlyList<FuelStockSnapshot> stocks,
        double horizonHours = 24.0)
    {
        var netsById = new Dictionary<int, PowerNetSnapshot>(nets.Count);
        foreach (var net in nets)
            netsById.Add(net.NetId, net);

        var availableStock = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var stock in stocks)
            AddFuel(availableStock, stock.FuelDefName, Math.Max(0, stock.AvailableUnits));

        var projections = new List<ConsumerFuelProjection>(consumers.Count);
        double horizonDays = horizonHours / HoursPerDay;
        foreach (var consumer in consumers)
        {
            if (!consumer.IsActive)
                continue;

            double burn = consumer.ConsumptionKind == FuelConsumptionKind.UseDependent
                ? consumer.DailyBurnRate * Math.Clamp(consumer.EstimatedDutyCycle, 0.0, 1.0)
                : consumer.DailyBurnRate + (consumer.IsExposedToRain ? consumer.ExtraDailyRainBurn : 0);
            double hours = burn > 0 ? consumer.CurrentFuel / burn * HoursPerDay : double.PositiveInfinity;
            double deficit = Math.Max(0, burn * horizonDays - consumer.CurrentFuel);
            bool critical = hours < horizonHours && ThreatensCriticalLoad(consumer, netsById, (horizonHours - hours) / HoursPerDay);
            var urgency = critical && hours <= 12.0 ? DispatchUrgency.Critical
                : critical || hours <= horizonHours ? DispatchUrgency.High
                : DispatchUrgency.Routine;
            string reason = critical
                ? "Fuel will run out within the forecast horizon and jeopardize medical room service."
                : urgency == DispatchUrgency.High
                    ? "Fuel will run out within the forecast horizon."
                    : "Onboard fuel covers the forecast horizon.";

            projections.Add(new ConsumerFuelProjection(
                consumer.ThingId, consumer.Label, consumer.FuelDefName, consumer.CellX, consumer.CellZ,
                hours, burn, deficit, 0, deficit, critical, !consumer.AutoRefuelEnabled,
                consumer.AutoRefuelEnabled && consumer.CurrentFuel <= consumer.AutoRefuelThresholdFuel,
                urgency, reason));
        }

        projections.Sort(static (left, right) =>
        {
            int criticalOrder = right.IsCriticalThreat.CompareTo(left.IsCriticalThreat);
            if (criticalOrder != 0)
                return criticalOrder;
            int timeOrder = left.HoursRemaining.CompareTo(right.HoursRemaining);
            return timeOrder != 0 ? timeOrder : left.ThingId.CompareTo(right.ThingId);
        });

        var totalShortfall = new Dictionary<string, double>(StringComparer.Ordinal);
        var criticalShortfall = new Dictionary<string, double>(StringComparer.Ordinal);
        for (int i = 0; i < projections.Count; i++)
        {
            var projection = projections[i];
            var fuel = projection.FuelDefName;
            double available = availableStock.GetValueOrDefault(fuel);
            double allocated = Math.Min(available, projection.HorizonFuelDeficit);
            double uncovered = projection.HorizonFuelDeficit - allocated;

            if (allocated > 0)
            {
                availableStock[fuel] = available - allocated;
                projections[i] = projection with { AllocatedStock = allocated, UncoveredShortfall = uncovered };
            }

            if (uncovered > 0)
            {
                AddFuel(totalShortfall, fuel, uncovered);
                if (projection.IsCriticalThreat)
                    AddFuel(criticalShortfall, fuel, uncovered);
            }
        }

        return new FuelPowerForecast(projections, totalShortfall, criticalShortfall);
    }

    private static bool ThreatensCriticalLoad(
        FuelConsumerSnapshot consumer,
        Dictionary<int, PowerNetSnapshot> nets,
        double remainingDays)
    {
        if (consumer.PowerNetId < 0)
            return consumer.IsCriticalLoad;

        if (consumer.RatedPowerOutputWatts <= 0 ||
            !nets.TryGetValue(consumer.PowerNetId, out var net) || !net.ServesCriticalLoad)
        {
            return false;
        }

        double alternateGeneration = net.NonFueledGenerationWatts +
            Math.Max(0, net.FueledGenerationWatts - consumer.RatedPowerOutputWatts);
        double missingWatts = net.TotalDemandWatts - alternateGeneration;
        return missingWatts > 0 && net.StoredBatteryWd < missingWatts * remainingDays;
    }

    private static void AddFuel(Dictionary<string, double> totals, string fuel, double units) =>
        totals[fuel] = totals.GetValueOrDefault(fuel) + units;
}
