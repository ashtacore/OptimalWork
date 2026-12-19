using System;
using System.Collections.Generic;
using System.Linq;
using OptimalWork.Core;
using RimWorld;
using Verse;

namespace OptimalWork.RimWorld;

internal sealed class FuelPowerCollector
{
    private Dictionary<int, FuelSample> useSamples = new();

    internal FuelPowerForecast Collect(Map map, int tick)
    {
        var buildings = map.listerBuildings.allBuildingsColonist;
        var medicalRooms = new HashSet<Room>();
        foreach (var building in buildings)
        {
            if (building is Building_Bed { Spawned: true, Medical: true } &&
                building.GetRoom() is { TouchesMapEdge: false } room)
            {
                medicalRooms.Add(room);
            }
        }

        var liveNets = map.powerNetManager.AllNetsListForReading;
        var netIds = new Dictionary<PowerNet, int>(liveNets.Count);
        for (int i = 0; i < liveNets.Count; i++)
            netIds.Add(liveNets[i], i);

        var criticalNets = new HashSet<int>();
        var consumers = new List<FuelConsumerSnapshot>();
        var stocks = new Dictionary<ThingDef, double>();
        var reserved = new HashSet<Thing>(map.reservationManager.AllReservedThings());
        var readinessVetoes = new HashSet<int>();
        var nextSamples = new Dictionary<int, FuelSample>(useSamples.Count);
        bool raining = map.weatherManager.RainRate > 0.4f;

        foreach (var building in buildings)
        {
            if (!building.Spawned || !IsEnabled(building))
                continue;

            var power = building.GetComp<CompPowerTrader>();
            int netId = power?.PowerNet is { } net && netIds.TryGetValue(net, out int id) ? id : -1;
            var refuelable = building.GetComp<CompRefuelable>();
            bool medicalService = medicalRooms.Count > 0 && (power is not null || refuelable is not null) &&
                ProvidesMedicalRoomService(building) &&
                building.GetRoom() is { } room && medicalRooms.Contains(room);
            if (medicalService && netId >= 0 && power is not null && power is not CompPowerPlant &&
                power.Props.PowerConsumption > 0)
            {
                criticalNets.Add(netId);
            }

            if (refuelable is null || refuelable.Props.fuelFilter is not { } filter)
                continue;

            var props = refuelable.Props;
            if (props.consumeFuelOnlyWhenPowered && power?.PowerOn != true)
                continue;

            var fuelDef = SelectFuel(map, filter, stocks, reserved);
            if (fuelDef is null)
                continue;

            int thingId = building.thingIDNumber;
            double threshold = refuelable.TargetFuelLevel * props.autoRefuelPercent;
            if (refuelable.allowAutoRefuel && refuelable.Fuel <= threshold && !refuelable.ShouldAutoRefuelNow)
                readinessVetoes.Add(thingId);

            double duty = props.consumeFuelOnlyWhenUsed
                ? SampleDutyCycle(thingId, refuelable.Fuel, props.fuelConsumptionRate, tick, nextSamples)
                : 1.0;
            double ratedWatts = power is CompPowerPlant
                ? Math.Max(power.PowerOutput, -power.Props.PowerConsumption)
                : 0;

            consumers.Add(new FuelConsumerSnapshot(
                thingId, building.LabelCap.ToString(), fuelDef.defName, building.Position.x, building.Position.z,
                refuelable.Fuel, props.fuelCapacity, props.fuelConsumptionRate, threshold,
                refuelable.allowAutoRefuel, true,
                props.consumeFuelOnlyWhenUsed ? FuelConsumptionKind.UseDependent : FuelConsumptionKind.Continuous,
                duty, raining && props.fuelConsumptionPerTickInRain > 0 && !map.roofGrid.Roofed(building.Position),
                props.fuelConsumptionPerTickInRain * (double)GenDate.TicksPerDay,
                medicalService, netId, ratedWatts));
        }

        useSamples = nextSamples;
        var nets = new List<PowerNetSnapshot>(liveNets.Count);
        for (int i = 0; i < liveNets.Count; i++)
            nets.Add(CollectNet(liveNets[i], i, criticalNets.Contains(i)));

        var stockSnapshots = new List<FuelStockSnapshot>(stocks.Count);
        foreach (var (def, units) in stocks)
            stockSnapshots.Add(new FuelStockSnapshot(def.defName, units));

        var forecast = FuelPowerForecaster.Evaluate(consumers, nets, stockSnapshots);
        if (readinessVetoes.Count == 0)
            return forecast;

        return forecast with
        {
            Consumers = forecast.Consumers.Select(projection => readinessVetoes.Contains(projection.ThingId)
                ? projection with { ReadyForRefuelNow = false }
                : projection).ToArray()
        };
    }

    internal void Clear() => useSamples.Clear();

    private static bool IsEnabled(Thing building) =>
        FlickUtility.WantsToBeOn(building) && building.TryGetComp<CompBreakdownable>()?.BrokenDown != true;

    private static bool ProvidesMedicalRoomService(Building building)
    {
        if (building is Building_Bed { Medical: true } ||
            building.GetComp<CompGlower>() is not null ||
            building.GetComp<CompHeatPusher>() is not null ||
            building.GetComp<CompTempControl>() is not null)
        {
            return true;
        }

        var offsets = building.GetComp<CompFacility>()?.Props.statOffsets;
        if (offsets is not null)
        {
            foreach (var offset in offsets)
            {
                if (offset.stat == StatDefOf.MedicalTendQualityOffset ||
                    offset.stat == StatDefOf.SurgerySuccessChanceFactor ||
                    offset.stat == StatDefOf.ImmunityGainSpeedFactor)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static PowerNetSnapshot CollectNet(PowerNet net, int id, bool critical)
    {
        double nonFueled = 0;
        double fueled = 0;
        double demand = 0;
        foreach (var trader in net.powerComps)
        {
            if (!trader.parent.Spawned || !IsEnabled(trader.parent))
                continue;

            double watts = trader.PowerOutput;
            if (watts > 0 && trader.PowerOn)
            {
                var fuel = trader.parent.GetComp<CompRefuelable>();
                if (fuel is null)
                    nonFueled += watts;
                else if (fuel.HasFuel)
                    fueled += watts;
            }
            else if (watts < 0)
            {
                // Keep the demand of enabled devices even when a brownout has turned them off.
                demand -= watts;
            }
        }

        return new PowerNetSnapshot(id, nonFueled, fueled, demand, net.CurrentStoredEnergy(), critical);
    }

    private static ThingDef? SelectFuel(
        Map map,
        ThingFilter filter,
        Dictionary<ThingDef, double> stocks,
        HashSet<Thing> reserved)
    {
        ThingDef? selected = null;
        double bestStock = -1;
        // A snapshot models one fuel type. Prefer the stocked alternative, with a stable tie-break.
        foreach (var def in filter.AllowedThingDefs)
        {
            if (filter.IsAlwaysDisallowedDueToSpecialFilters(def))
                continue;

            if (!stocks.TryGetValue(def, out double units))
            {
                units = 0;
                foreach (var stack in map.listerThings.ThingsOfDef(def))
                {
                    if (stack.Spawned && !stack.IsForbidden(Faction.OfPlayer) && !reserved.Contains(stack))
                        units += stack.stackCount;
                }

                stocks.Add(def, units);
            }

            if (selected is null || units > bestStock ||
                (units == bestStock && StringComparer.Ordinal.Compare(def.defName, selected.defName) < 0))
            {
                selected = def;
                bestStock = units;
            }
        }

        return selected;
    }

    private double SampleDutyCycle(
        int thingId, double fuel, double dailyBurn, int tick, Dictionary<int, FuelSample> nextSamples)
    {
        double duty = 0;
        if (useSamples.TryGetValue(thingId, out var previous))
        {
            duty = previous.DutyCycle;
            // A refill obscures usage in this interval. Keep the last estimate until another sample.
            if (dailyBurn > 0 && previous.Fuel > 0 && fuel <= previous.Fuel && tick > previous.Tick)
            {
                double fullUseBurn = dailyBurn * (tick - previous.Tick) / GenDate.TicksPerDay;
                duty = Math.Clamp((previous.Fuel - fuel) / fullUseBurn, 0, 1);
            }
        }

        nextSamples.Add(thingId, new FuelSample(fuel, tick, duty));
        return duty;
    }

    private readonly record struct FuelSample(double Fuel, int Tick, double DutyCycle);
}
