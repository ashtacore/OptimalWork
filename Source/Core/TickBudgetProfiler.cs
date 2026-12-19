using System;
using System.Diagnostics;

namespace OptimalWork.Core;

public readonly record struct TickCycleStatistics(int SampleCount, double AverageMicroseconds, double MaxMicroseconds)
{
    public long MaxAllocatedBytes { get; init; }
}

public sealed class TickBudgetProfiler
{
    public const int UrgentIntervalTicks = 120;
    public const int ForecastIntervalTicks = 600;
    public const int WindowSize = 16;

    private readonly SampleWindow urgent = new();
    private readonly SampleWindow forecast = new();

    public TickCycleStatistics Urgent => urgent.GetStatistics();
    public TickCycleStatistics Forecast => forecast.GetStatistics();
    public double AmortizedMicrosecondsPerTick =>
        Urgent.AverageMicroseconds / UrgentIntervalTicks + Forecast.AverageMicroseconds / ForecastIntervalTicks;

    public void RecordUrgent(double microseconds, long allocatedBytes = 0) => urgent.Add(microseconds, allocatedBytes);
    public void RecordForecast(double microseconds, long allocatedBytes = 0) => forecast.Add(microseconds, allocatedBytes);

    public static double ToMicroseconds(long elapsedTimestampTicks) =>
        elapsedTimestampTicks * (1_000_000.0 / Stopwatch.Frequency);

    public void Reset()
    {
        urgent.Reset();
        forecast.Reset();
    }

    private sealed class SampleWindow
    {
        private readonly (double Microseconds, long AllocatedBytes)[] samples = new (double, long)[WindowSize];
        private int next;
        private int count;

        public void Add(double microseconds, long allocatedBytes)
        {
            samples[next] = (microseconds, allocatedBytes);
            next = (next + 1) % samples.Length;
            if (count < samples.Length)
                count++;
        }

        public TickCycleStatistics GetStatistics()
        {
            double sum = 0;
            double max = 0;
            long maxAllocatedBytes = 0;
            for (int i = 0; i < count; i++)
            {
                var sample = samples[i];
                sum += sample.Microseconds;
                max = Math.Max(max, sample.Microseconds);
                maxAllocatedBytes = Math.Max(maxAllocatedBytes, sample.AllocatedBytes);
            }

            return new(count, count == 0 ? 0 : sum / count, max) { MaxAllocatedBytes = maxAllocatedBytes };
        }

        public void Reset()
        {
            next = 0;
            count = 0;
        }
    }
}
