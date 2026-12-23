using System;
using System.Collections.Generic;
using System.Linq;
using OptimalWork.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

internal sealed class FuelPowerCollector
{
    private Dictionary<int, FuelSample> useSamples = new();

    internal FuelPowerForecast Collect(Map map, OptimalWorkMapComponent component, int tick)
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
        var liveFueledOutput = new Dictionary<CompPowerTrader, double>();
        var nets = new PowerNetSnapshot[liveNets.Count];
        for (int i = 0; i < liveNets.Count; i++)
        {
            netIds.Add(liveNets[i], i);
            nets[i] = CollectNet(liveNets[i], i, liveFueledOutput);
        }

        var criticalNets = new HashSet<int>();
        var consumers = new List<FuelConsumerSnapshot>();
        var stocks = new Dictionary<ThingDef, int>();
        var reserved = new HashSet<Thing>(map.reservationManager.AllReservedThings());
        var refuelers = CollectRefuelers(map);
        var readinessVetoes = new HashSet<int>();
        var nextSamples = new Dictionary<int, FuelSample>(useSamples.Count);
        bool raining = map.weatherManager.RainRate > 0.4f;

        foreach (var building in buildings)
        {
            if (!building.Spawned || !FlickUtility.WantsToBeOn(building))
                continue;

            var power = building.GetComp<CompPowerTrader>();
            int netId = power?.PowerNet is { } net && netIds.TryGetValue(net, out int id) ? id : -1;
            var refuelable = building.GetComp<CompRefuelable>();
            int thingId = building.thingIDNumber;
            bool markedCritical = component.IsMarkedCriticalLoad(thingId);
            bool brokenDown = building.GetComp<CompBreakdownable>()?.BrokenDown == true;
            bool medicalService = medicalRooms.Count > 0 && (power is not null || refuelable is not null) &&
                ProvidesMedicalRoomService(building) &&
                building.GetRoom() is { } room && medicalRooms.Contains(room);
            if (!brokenDown && netId >= 0 && (markedCritical ||
                (medicalService && power is not null && power is not CompPowerPlant && power.Props.PowerConsumption > 0)))
            {
                criticalNets.Add(netId);
            }

            if (refuelable is null || refuelable.Props.fuelFilter is not { } filter)
                continue;

            var props = refuelable.Props;
            if (props.consumeFuelOnlyWhenPowered && (brokenDown || power?.PowerOn != true))
                continue;

            var (fuelDefName, compatibleFuelDefNames) = CollectCompatibleFuels(map, filter, stocks, reserved, refuelers);
            if (fuelDefName is null)
                continue;

            double threshold = refuelable.TargetFuelLevel * props.autoRefuelPercent;
            if (refuelable.allowAutoRefuel && refuelable.Fuel <= threshold && !refuelable.ShouldAutoRefuelNow)
                readinessVetoes.Add(thingId);

            bool intermittent = props.consumeFuelOnlyWhenUsed || props.externalTicking;
            double duty = intermittent
                ? SampleDutyCycle(thingId, refuelable.Fuel, props.fuelConsumptionRate, tick, nextSamples)
                : 1.0;
            double liveWatts = power is not null ? liveFueledOutput.GetValueOrDefault(power) : 0;
            double ratedWatts = power is CompPowerPlant ? Math.Max(0, -power.Props.PowerConsumption) : liveWatts;
            bool directCritical = !brokenDown &&
                (markedCritical || (medicalService && (netId < 0 || power is not CompPowerPlant)));

            consumers.Add(new FuelConsumerSnapshot(
                thingId, building.LabelCap.ToString(), fuelDefName, building.Position.x, building.Position.z,
                refuelable.Fuel, props.fuelCapacity, props.fuelConsumptionRate, threshold,
                refuelable.allowAutoRefuel, true,
                intermittent ? FuelConsumptionKind.UseDependent : FuelConsumptionKind.Continuous,
                duty, raining && props.fuelConsumptionPerTickInRain > 0 && !map.roofGrid.Roofed(building.Position),
                props.fuelConsumptionPerTickInRain * (double)GenDate.TicksPerDay,
                directCritical, netId, ratedWatts, liveWatts, props.FuelMultiplierCurrentDifficulty, brokenDown,
                refuelable.GetFuelCountToFullyRefuel(), compatibleFuelDefNames));
        }

        useSamples = nextSamples;
        foreach (int netId in criticalNets)
            nets[netId] = nets[netId] with { ServesCriticalLoad = true };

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

    internal static Pawn[] CollectRefuelers(Map map)
    {
        using var colonists = SnapshotListPool<Pawn>.RentCopy(map.mapPawns.FreeColonistsSpawned);
        using var refuelers = SnapshotListPool<Pawn>.RentCopy(null);
        foreach (var pawn in colonists)
        {
            if (!WorkDispatchHook.CanSelectWork(pawn) || pawn.CurJob?.playerForced == true ||
                pawn.workSettings is not { EverWork: true, Initialized: true } work)
                continue;

            foreach (var giver in work.WorkGiversInOrderNormal)
            {
                if (giver is WorkGiver_Refuel scanner &&
                    giver.def.workType is { } workType && work.GetPriority(workType) > 0 &&
                    !pawn.WorkTypeIsDisabled(workType) && !pawn.WorkTagIsDisabled(giver.def.workTags) &&
                    scanner.MissingRequiredCapacity(pawn) is null)
                {
                    refuelers.Items.Add(pawn);
                    break;
                }
            }
        }

        return refuelers.Items.ToArray();
    }

    internal static IReadOnlyList<FuelStockStack> CollectReachableStock(
        Map map, Thing consumer, string fuel, Pawn[] refuelers, HashSet<Thing> reserved)
    {
        if (consumer.IsForbidden(Faction.OfPlayer) ||
            consumer.TryGetComp<CompRefuelable>()?.Props.fuelFilter is not { } filter ||
            DefDatabase<ThingDef>.GetNamedSilentFail(fuel) is not { } def)
            return [];

        var workers = refuelers.Where(pawn => CanReachRefuelTarget(pawn, consumer)).ToArray();
        if (workers.Length == 0)
            return [];

        var stock = new List<FuelStockStack>();
        foreach (var stack in map.listerThings.ThingsOfDef(def))
            if (filter.Allows(stack) && IsUnreservedFuel(stack, reserved) &&
                workers.Any(pawn => pawn.CanReserve(stack) && CanReachFuel(pawn, stack)))
                stock.Add(new(stack.thingIDNumber, stack.stackCount));
        return stock;
    }

    internal static bool CanReachRefuelTarget(Pawn pawn, Thing target) =>
        !target.IsForbidden(pawn) && !target.Position.IsForbidden(pawn) &&
        pawn.CanReach(target, PathEndMode.Touch, Danger.Some);

    private static bool IsUnreservedFuel(Thing stack, HashSet<Thing> reserved) =>
        stack.Spawned && !stack.IsForbidden(Faction.OfPlayer) && !reserved.Contains(stack);

    internal static bool CanReachFuel(Pawn pawn, Thing stack) =>
        !stack.IsForbidden(pawn) && !stack.Position.IsForbidden(pawn) &&
        pawn.CanReach(stack, PathEndMode.ClosestTouch, Danger.Some);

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

    private static PowerNetSnapshot CollectNet(
        PowerNet net, int id, Dictionary<CompPowerTrader, double> liveFueledOutput)
    {
        double nonFueled = 0;
        double fueled = 0;
        double demand = 0;
        foreach (var trader in net.powerComps)
        {
            if (!trader.parent.Spawned || !FlickUtility.WantsToBeOn(trader.parent) ||
                trader.parent.GetComp<CompBreakdownable>()?.BrokenDown == true)
                continue;

            double watts = trader.PowerOutput;
            if (watts > 0 && trader.PowerOn)
            {
                var fuel = trader.parent.GetComp<CompRefuelable>();
                if (fuel is null)
                    nonFueled += watts;
                else if (fuel.HasFuel)
                {
                    fueled += watts;
                    liveFueledOutput.Add(trader, watts);
                }
            }
            else if (watts < 0)
            {
                // Keep the demand of enabled devices even when a brownout has turned them off.
                demand -= watts;
            }
        }

        return new PowerNetSnapshot(id, nonFueled, fueled, demand, net.CurrentStoredEnergy(), false);
    }

    private static (string? Primary, IReadOnlyList<string> Compatible) CollectCompatibleFuels(
        Map map,
        ThingFilter filter,
        Dictionary<ThingDef, int> stocks,
        HashSet<Thing> reserved, Pawn[] refuelers)
    {
        var compatible = new List<string>();
        string? primary = null;
        int bestStock = -1;
        foreach (var def in filter.AllowedThingDefs)
        {
            if (filter.IsAlwaysDisallowedDueToSpecialFilters(def))
                continue;

            if (!stocks.TryGetValue(def, out int units))
            {
                units = 0;
                foreach (var stack in map.listerThings.ThingsOfDef(def))
                {
                    if (IsUnreservedFuel(stack, reserved) && refuelers.Any(pawn => CanReachFuel(pawn, stack)))
                        units += stack.stackCount;
                }

                stocks.Add(def, units);
            }

            string name = def.defName;
            if (!compatible.Contains(name))
                compatible.Add(name);

            if (primary is null || units > bestStock ||
                (units == bestStock && StringComparer.Ordinal.Compare(name, primary) < 0))
            {
                primary = name;
                bestStock = units;
            }
        }

        if (primary is not null && compatible.Count > 1)
        {
            compatible.Remove(primary);
            compatible.Sort(StringComparer.Ordinal);
            compatible.Insert(0, primary);
        }

        return (primary, compatible);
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
