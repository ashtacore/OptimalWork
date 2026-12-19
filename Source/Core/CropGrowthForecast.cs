using System;

namespace OptimalWork.Core;

internal static class CropGrowthForecast
{
    // Vanilla crops rest outside local day fractions 0.25 through 0.80.
    internal static bool ReachesMaturityWithinDay(double growth, double growDays, double fertility,
        double temperature, bool roofed, double artificialLight, double daylight)
    {
        if (growth >= 0.9999)
            return true;

        double light = roofed ? artificialLight : Math.Max(artificialLight, daylight);
        return growDays > 0 && 1 - growth <= fertility * temperature * light * 0.55 / growDays;
    }
}
