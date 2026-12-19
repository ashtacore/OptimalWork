using System.Collections.Generic;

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
    double RatedPowerOutputWatts);

public sealed record PowerNetSnapshot(
    int NetId,
    double NonFueledGenerationWatts,
    double FueledGenerationWatts,
    double TotalDemandWatts,
    double StoredBatteryWd,
    bool ServesCriticalLoad);

public sealed record FuelStockSnapshot(string FuelDefName, double AvailableUnits);

public sealed record ConsumerFuelProjection(
    int ThingId,
    string Label,
    string FuelDefName,
    int CellX,
    int CellZ,
    double HoursRemaining,
    double EffectiveDailyBurn,
    double HorizonFuelDeficit,
    double AllocatedStock,
    double UncoveredShortfall,
    bool IsCriticalThreat,
    bool AutoRefuelBlocked,
    bool ReadyForRefuelNow,
    DispatchUrgency Urgency,
    string Reason);

public sealed record FuelPowerForecast(
    IReadOnlyList<ConsumerFuelProjection> Consumers,
    IReadOnlyDictionary<string, double> TotalShortfallByFuel,
    IReadOnlyDictionary<string, double> CriticalShortfallByFuel);
