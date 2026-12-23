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
        var criticalNets = new Dictionary<int, PowerNetSnapshot>();
        foreach (var net in nets)
        {
            if (net.ServesCriticalLoad)
                criticalNets.Add(net.NetId, net);
        }

        var remainingStock = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var stock in stocks)
            AddFuel(remainingStock, stock.FuelDefName, Math.Max(0, stock.AvailableUnits));

        var initialStock = new Dictionary<string, int>(remainingStock, StringComparer.Ordinal);
        var lossesByNet = new Dictionary<int, List<GeneratorLoss>>();
        var forecasts = new List<ConsumerForecast>(consumers.Count);
        foreach (var consumer in consumers)
        {
            if (!consumer.IsActive)
                continue;

            double burn = consumer.ConsumptionKind == FuelConsumptionKind.UseDependent
                ? consumer.DailyBurnRate * Math.Clamp(consumer.EstimatedDutyCycle, 0.0, 1.0)
                : consumer.DailyBurnRate + (consumer.IsExposedToRain ? consumer.ExtraDailyRainBurn : 0);
            bool emptyGenerator = consumer.CurrentFuel <= 0 && consumer.RatedPowerOutputWatts > 0 &&
                !consumer.IsBrokenDown;
            double hours = emptyGenerator ? 0
                : burn > 0 ? consumer.CurrentFuel / burn * HoursPerDay
                : double.PositiveInfinity;
            double deficit = Math.Max(0, burn * (horizonHours / HoursPerDay) - consumer.CurrentFuel);
            forecasts.Add(new ConsumerForecast(consumer, hours, burn, deficit,
                consumer.IsCriticalLoad && hours < horizonHours));

            if (hours >= horizonHours || !criticalNets.TryGetValue(consumer.PowerNetId, out var net))
                continue;

            // An empty generator can help an existing deficit, but has no live output to lose.
            bool canRecoverPower = emptyGenerator &&
                net.NonFueledGenerationWatts + net.FueledGenerationWatts < net.TotalDemandWatts;
            if (consumer.LivePowerOutputWatts <= 0 && !canRecoverPower)
                continue;

            if (!lossesByNet.TryGetValue(net.NetId, out var losses))
                lossesByNet.Add(net.NetId, losses = new List<GeneratorLoss>());

            losses.Add(new GeneratorLoss(consumer.ThingId, hours, consumer.LivePowerOutputWatts));
        }

        var powerThreats = new HashSet<int>();
        foreach (var (netId, losses) in lossesByNet)
            FindPowerThreats(criticalNets[netId], losses, horizonHours, powerThreats);

        for (int i = 0; i < forecasts.Count; i++)
        {
            var forecast = forecasts[i];
            if (!forecast.IsCritical && powerThreats.Contains(forecast.Consumer.ThingId))
                forecasts[i] = forecast with { IsCritical = true };
        }

        forecasts.Sort(static (left, right) =>
        {
            int criticalOrder = right.IsCritical.CompareTo(left.IsCritical);
            if (criticalOrder != 0)
                return criticalOrder;
            int timeOrder = left.HoursRemaining.CompareTo(right.HoursRemaining);
            return timeOrder != 0 ? timeOrder : left.Consumer.ThingId.CompareTo(right.Consumer.ThingId);
        });

        var projections = new List<ConsumerFuelProjection>(forecasts.Count);
        var totalShortfall = new Dictionary<string, int>(StringComparer.Ordinal);
        var criticalShortfall = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var forecast in forecasts)
        {
            var consumer = forecast.Consumer;
            bool critical = forecast.IsCritical;
            double fuelPerItem = consumer.FuelPerItem > 0 ? consumer.FuelPerItem : 1.0;
            int required = (int)Math.Ceiling(forecast.Deficit / fuelPerItem);
            var (fuel, available) = SelectFuel(consumer, remainingStock);
            int allocated = Math.Min(available, required);
            int uncovered = required - allocated;

            if (allocated > 0)
                remainingStock[fuel] = available - allocated;

            if (uncovered > 0)
            {
                AddFuel(totalShortfall, fuel, uncovered);
                if (critical)
                    AddFuel(criticalShortfall, fuel, uncovered);
            }

            double hours = forecast.HoursRemaining;
            var urgency = critical && hours <= 12.0 ? DispatchUrgency.Critical
                : critical || (hours < horizonHours && uncovered > 0) ? DispatchUrgency.High
                : DispatchUrgency.Routine;
            string reason = critical
                ? "Fuel is needed to maintain critical service within the forecast horizon."
                : uncovered > 0
                    ? "Available fuel stock cannot cover the forecast horizon."
                    : allocated > 0
                        ? "Available fuel stock covers the forecast horizon."
                        : "Onboard fuel covers the forecast horizon.";

            projections.Add(new ConsumerFuelProjection(
                consumer.ThingId, consumer.Label, fuel, consumer.CellX, consumer.CellZ,
                hours, forecast.DailyBurn, forecast.Deficit, allocated, uncovered, critical, !consumer.AutoRefuelEnabled,
                consumer.AutoRefuelEnabled && consumer.CurrentFuel <= consumer.AutoRefuelThresholdFuel,
                urgency, reason, consumer.FullRefillItems, CompatibleFuelDefNames: consumer.CompatibleFuelDefNames));
        }

        return new FuelPowerForecast(projections, totalShortfall, criticalShortfall) { AvailableStock = initialStock };
    }

    private static (string Fuel, int Available) SelectFuel(
        FuelConsumerSnapshot consumer, Dictionary<string, int> remainingStock)
    {
        if (consumer.CompatibleFuelDefNames is not { Count: > 0 } compatible)
            return (consumer.FuelDefName, remainingStock.GetValueOrDefault(consumer.FuelDefName));

        string fuel = compatible[0];
        int available = remainingStock.GetValueOrDefault(fuel);
        for (int i = 1; i < compatible.Count; i++)
        {
            string candidate = compatible[i];
            int stock = remainingStock.GetValueOrDefault(candidate);
            if (stock > available || (stock == available &&
                (candidate == consumer.FuelDefName ||
                 (fuel != consumer.FuelDefName && StringComparer.Ordinal.Compare(candidate, fuel) < 0))))
            {
                fuel = candidate;
                available = stock;
            }
        }

        return (fuel, available);
    }

    private static void FindPowerThreats(
        PowerNetSnapshot net, List<GeneratorLoss> losses, double horizonHours, HashSet<int> threats)
    {
        losses.Sort(static (left, right) => left.Hour.CompareTo(right.Hour));
        double generation = net.NonFueledGenerationWatts + net.FueledGenerationWatts;
        double battery = net.StoredBatteryWd;
        double hour = 0;
        for (int i = 0; i <= losses.Count; i++)
        {
            double nextHour = i < losses.Count ? losses[i].Hour : horizonHours;
            double missingWatts = Math.Max(0, net.TotalDemandWatts - generation);
            double drained = missingWatts * ((nextHour - hour) / HoursPerDay);
            if (drained > battery || (drained > 0 && drained == battery && nextHour < horizonHours))
            {
                for (int j = 0; j < i; j++)
                    threats.Add(losses[j].ThingId);
                return;
            }

            battery -= drained;
            hour = nextHour;
            if (i < losses.Count)
                generation -= losses[i].LiveWatts;
        }
    }

    private static void AddFuel(Dictionary<string, int> totals, string fuel, int units) =>
        totals[fuel] = totals.GetValueOrDefault(fuel) + units;

    private readonly record struct ConsumerForecast(
        FuelConsumerSnapshot Consumer, double HoursRemaining, double DailyBurn, double Deficit, bool IsCritical);

    private readonly record struct GeneratorLoss(int ThingId, double Hour, double LiveWatts);
}
