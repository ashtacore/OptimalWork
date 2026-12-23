using System.Collections.Generic;
using System.Linq;

namespace OptimalWork.Core;

public enum FuelConsumptionKind { Continuous = 0, UseDependent = 1 }

public sealed record FuelConsumerSnapshot(
    int ThingId,
    string Label,
    string FuelDefName,
    int CellX,
    int CellZ,
    double CurrentFuel,
    double FuelCapacity,
    double DailyBurnRate,
    double AutoRefuelThresholdFuel,
    bool AutoRefuelEnabled,
    bool IsActive,
    FuelConsumptionKind ConsumptionKind,
    double EstimatedDutyCycle,
    bool IsExposedToRain,
    double ExtraDailyRainBurn,
    bool IsCriticalLoad,
    int PowerNetId,
    double RatedPowerOutputWatts,
    double LivePowerOutputWatts = 0,
    double FuelPerItem = 1.0,
    bool IsBrokenDown = false,
    int FullRefillItems = 0,
    IReadOnlyList<string>? CompatibleFuelDefNames = null);

public sealed record PowerNetSnapshot(
    int NetId,
    double NonFueledGenerationWatts,
    double FueledGenerationWatts,
    double TotalDemandWatts,
    double StoredBatteryWd,
    bool ServesCriticalLoad);

public sealed record FuelStockSnapshot(string FuelDefName, int AvailableUnits);

public sealed record ConsumerFuelProjection(
    int ThingId,
    string Label,
    string FuelDefName,
    int CellX,
    int CellZ,
    double HoursRemaining,
    double EffectiveDailyBurn,
    double HorizonFuelDeficit,
    int AllocatedStock,
    int UncoveredShortfall,
    bool IsCriticalThreat,
    bool AutoRefuelBlocked,
    bool ReadyForRefuelNow,
    DispatchUrgency Urgency,
    string Reason,
    int FullRefillItems = 0,
    TaskEnvironmentStress EnvironmentStress = default,
    IReadOnlyList<string>? CompatibleFuelDefNames = null)
{
    internal bool AcceptsFuel(string fuel) =>
        fuel == FuelDefName || CompatibleFuelDefNames?.Contains(fuel) == true;
}

public sealed record FuelPowerForecast(
    IReadOnlyList<ConsumerFuelProjection> Consumers,
    IReadOnlyDictionary<string, int> TotalShortfallByFuel,
    IReadOnlyDictionary<string, int> CriticalShortfallByFuel)
{
    internal IReadOnlyDictionary<string, int>? AvailableStock { get; init; }
}
