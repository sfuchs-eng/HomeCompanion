using HomeCompanion.Diagnostics;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace HomeCompanion.Logics.Diagnostics;

public sealed class ResourceConsumption(
    TimeProvider timeProvider,
    ISignalStore signalStore,
    ILogger<ResourceConsumption> logger
) : LogicBase(logger), IDiagnosable
{
    public enum MemoryMetric
    {
        WorkingSet, // The amount of physical memory currently used by the process.
        PeakWorkingSet, // The maximum amount of physical memory used by the process since it started.
        PrivateMemorySize, // The amount of memory allocated for the process that cannot be shared with other processes.
        VirtualMemorySize, // The amount of virtual memory used by the process.
        PagedMemorySize, // The amount of memory allocated for the process that can be paged to disk.
        PagedSystemMemorySize, // The amount of pageable system memory used by the process.
        NonpagedSystemMemorySize, // The amount of non-pageable system memory used by the process.
        GarbageCollectorMemory // The amount of memory used by the garbage collector.
    }

    public static readonly Dictionary<MemoryMetric, string> MemoryMetricDescriptions = new()
    {
        { MemoryMetric.WorkingSet, "The amount of physical memory currently used by the process." },
        { MemoryMetric.PeakWorkingSet, "The maximum amount of physical memory used by the process since it started." },
        { MemoryMetric.PrivateMemorySize, "The amount of memory allocated for the process that cannot be shared with other processes." },
        { MemoryMetric.VirtualMemorySize, "The amount of virtual memory used by the process." },
        { MemoryMetric.PagedMemorySize, "The amount of memory allocated for the process that can be paged to disk." },
        { MemoryMetric.PagedSystemMemorySize, "The amount of pageable system memory used by the process." },
        { MemoryMetric.NonpagedSystemMemorySize, "The amount of non-pageable system memory used by the process." },
        { MemoryMetric.GarbageCollectorMemory, "The amount of memory used by the garbage collector." }
    };

    public record MemoryConsumptionEntry(MemoryMetric Metric, double ValueMB);

    MemoryConsumptionEntry[]? _lastMemoryConsumptionEntries;

    DateTimeOffset _lastCpuSampleTime = timeProvider.GetUtcNow();
    double _lastCpuTime = 0.0;
    double _lastCpuUsage;

    protected override Task InitializeLatchedAsync(CancellationToken cancellationToken = default)
    {
        var avgWindow = TimeSpan.FromHours(24);
        var sampleInterval = TimeSpan.FromSeconds(60);
        var maxSamples = (int)(avgWindow.TotalSeconds / sampleInterval.TotalSeconds);
        var memoryAverageWindow = new SlidingMetricAverageWindow(maxSamples);
        var cpuAverageWindow = new SlidingAverageWindow(maxSamples);

        // Memory consumption monitoring
        var memStream = Observable.Timer(TimeSpan.Zero, sampleInterval)
            .Subscribe(__ =>
            {
                var process = Process.GetCurrentProcess();
                process.Refresh(); // Ensures counters are updated (especially on Windows)

                memoryAverageWindow.AddSample(
                    process.WorkingSet64 / (1024.0 * 1024.0),
                    process.PeakWorkingSet64 / (1024.0 * 1024.0),
                    process.PrivateMemorySize64 / (1024.0 * 1024.0),
                    process.VirtualMemorySize64 / (1024.0 * 1024.0 * 1024.0),
                    process.PagedMemorySize64 / (1024.0 * 1024.0),
                    process.PagedSystemMemorySize64 / (1024.0 * 1024.0),
                    process.NonpagedSystemMemorySize64 / (1024.0 * 1024.0),
                    GC.GetTotalMemory(false) / (1024.0 * 1024.0));

                var avgValues = memoryAverageWindow.GetAverages();
                _lastMemoryConsumptionEntries = avgValues;

                try
                {
                    _ = signalStore.EnqueueAsync(new InternalSignalMeasurement()
                    {
                        Measurement = "HomeCompanionMemoryConsumption",
                        Fields = avgValues.ToDictionary(x => x.Metric.ToString(), x => (object)x.ValueMB),
                        Timestamp = timeProvider.GetUtcNow()
                    });
                }
                catch (Exception)
                {
                    logger.LogTrace("Failed to enqueue memory consumption measurement.");
                }
            });
        Disposables.Add(memStream);

        // CPU usage monitoring
        _lastCpuSampleTime = timeProvider.GetUtcNow();
        _lastCpuTime = Process.GetCurrentProcess().TotalProcessorTime.TotalMilliseconds;

        var cpuStream = Observable.Timer(TimeSpan.Zero, sampleInterval)
            .Select(_ =>
            {
                var process = Process.GetCurrentProcess();
                process.Refresh(); // Ensures counters are updated (especially on Windows)

                var currentCpuTime = process.TotalProcessorTime.TotalMilliseconds;
                var presentTime = timeProvider.GetUtcNow();
                var elapsedCpuTime = currentCpuTime - _lastCpuTime;
                var elapsedTime = (presentTime - _lastCpuSampleTime).TotalMilliseconds;
                var cpuUsage = elapsedCpuTime / (elapsedTime * Environment.ProcessorCount);
                _lastCpuSampleTime = presentTime;
                _lastCpuTime = currentCpuTime;
                return cpuUsage;
            })
            .Subscribe(cpuUsage => {
                cpuAverageWindow.Add(cpuUsage);
                _lastCpuUsage = cpuAverageWindow.Average;

                try
                {
                    _ = signalStore.EnqueueAsync(new InternalSignalMeasurement()
                    {
                        Measurement = "HomeCompanionCpuUsage",
                        Fields = new Dictionary<string, object> { { "CpuUsage", _lastCpuUsage } },
                        Timestamp = timeProvider.GetUtcNow()
                    });
                }
                catch (Exception)
                {
                    logger.LogTrace("Failed to enqueue CPU usage measurement.");
                }
            });
        Disposables.Add(cpuStream);

        return Task.CompletedTask;
    }

    protected override async Task<DiagnosticResultNode> PopulateDiagnosticResultsAsync(DiagnosticResultNode parentNode, CancellationToken cancellationToken)
    {
        var n = await base.PopulateDiagnosticResultsAsync(parentNode, cancellationToken);
        foreach (var entry in _lastMemoryConsumptionEntries ?? Array.Empty<MemoryConsumptionEntry>())
        {
            n.AddRecord(entry.Metric.ToString(), $"{entry.ValueMB:F2} MB", MemoryMetricDescriptions[entry.Metric]);
        }
        n.AddRecord("CPU Usage", $"{_lastCpuUsage * 100:F1} %", "The average CPU usage of the process over the last 24 hours, including all CPUs.");
        return n;
    }

    private sealed class SlidingAverageWindow
    {
        private readonly double[] _values;
        private int _count;
        private int _nextIndex;
        private double _sum;

        public SlidingAverageWindow(int capacity)
        {
            _values = new double[Math.Max(1, capacity)];
        }

        public void Add(double value)
        {
            if (_count == _values.Length)
            {
                _sum -= _values[_nextIndex];
            }
            else
            {
                _count++;
            }

            _values[_nextIndex] = value;
            _sum += value;
            _nextIndex = (_nextIndex + 1) % _values.Length;
        }

        public double Average => _count == 0 ? 0.0 : _sum / _count;
    }

    private sealed class SlidingMetricAverageWindow
    {
        private readonly double[][] _historyByMetric;
        private readonly double[] _sumByMetric;
        private int _count;
        private int _nextIndex;

        public SlidingMetricAverageWindow(int capacity)
        {
            var boundedCapacity = Math.Max(1, capacity);
            var metricCount = Enum.GetValues<MemoryMetric>().Length;
            _historyByMetric = Enumerable.Range(0, metricCount)
                .Select(_ => new double[boundedCapacity])
                .ToArray();
            _sumByMetric = new double[metricCount];
        }

        public void AddSample(
            double workingSet,
            double peakWorkingSet,
            double privateMemorySize,
            double virtualMemorySize,
            double pagedMemorySize,
            double pagedSystemMemorySize,
            double nonpagedSystemMemorySize,
            double garbageCollectorMemory)
        {
            var sample = new[]
            {
                workingSet,
                peakWorkingSet,
                privateMemorySize,
                virtualMemorySize,
                pagedMemorySize,
                pagedSystemMemorySize,
                nonpagedSystemMemorySize,
                garbageCollectorMemory,
            };

            var sampleCapacity = _historyByMetric[0].Length;
            for (var i = 0; i < _historyByMetric.Length; i++)
            {
                if (_count == sampleCapacity)
                {
                    _sumByMetric[i] -= _historyByMetric[i][_nextIndex];
                }

                _historyByMetric[i][_nextIndex] = sample[i];
                _sumByMetric[i] += sample[i];
            }

            if (_count < sampleCapacity)
                _count++;

            _nextIndex = (_nextIndex + 1) % sampleCapacity;
        }

        public MemoryConsumptionEntry[] GetAverages()
        {
            var result = new MemoryConsumptionEntry[_historyByMetric.Length];
            for (var i = 0; i < _historyByMetric.Length; i++)
            {
                var avg = _count == 0 ? 0.0 : _sumByMetric[i] / _count;
                result[i] = new MemoryConsumptionEntry((MemoryMetric)i, avg);
            }

            return result;
        }
    }
}