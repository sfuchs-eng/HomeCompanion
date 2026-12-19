using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using HomeCompanion.Abstractions;
using HomeCompanion.Core.Mcp;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quartz;

namespace HomeCompanion.Server.MemoryDiagnostics;

/// <summary>
/// Collects process, GC, and managed heap diagnostics and retains snapshots on disk.
/// </summary>
public sealed class MemoryDiagnosticsService : IMcpMemoryDiagnosticsService, IHostedService
{
    private readonly SemaphoreSlim _captureLock = new(1, 1);
    private readonly IHostApplicationLifetime _applicationLifetime;
    private readonly ILogger<MemoryDiagnosticsService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly MemoryDiagnosticsOptions _options;
    private readonly CancellationTokenSource _hostStopping = new();
    private readonly IHostEnvironment _environment;
    private readonly IHomeCompanionLifeCycleSynchronization _lifeCycleSynchronization;
    private readonly ISchedulerFactory _schedulerFactory;
    private McpMemoryDiagnosticsAvailability _availability = new(false, "Startup validation has not completed.");

    internal const string StartupRole = "startup";
    internal const string LongRunningRole = "48h";
    internal const string FiveDayRole = "5d";
    private const string PresentRole = "present";
    private const string SnapshotJobGroup = "homecompanion.memory-diagnostics";

    public MemoryDiagnosticsService(
        IHostApplicationLifetime applicationLifetime,
        IHostEnvironment environment,
        ILogger<MemoryDiagnosticsService> logger,
        TimeProvider timeProvider,
        IHomeCompanionLifeCycleSynchronization lifeCycleSynchronization,
        ISchedulerFactory schedulerFactory,
        IOptions<MemoryDiagnosticsOptions> options)
    {
        _applicationLifetime = applicationLifetime;
        _environment = environment;
        _logger = logger;
        _timeProvider = timeProvider;
        _lifeCycleSynchronization = lifeCycleSynchronization;
        _schedulerFactory = schedulerFactory;
        _options = options.Value;
    }

    public McpMemoryDiagnosticsAvailability GetAvailability() => _availability;

    public McpMemoryStatus GetPresentMemoryStatus()
    {
        return CaptureProcessStatus(_timeProvider.GetUtcNow());
    }

    public IReadOnlyList<McpMemorySnapshotInfo> ListMemorySnapshots()
    {
        if (!_availability.Enabled || !Directory.Exists(_options.StorageDirectory))
            return [];

        var snapshots = new List<McpMemorySnapshot>();
        foreach (var path in Directory.GetFiles(_options.StorageDirectory, "*.json"))
        {
            var snapshot = ReadSnapshot(path);
            if (snapshot is not null)
                snapshots.Add(snapshot);
        }

        return [.. snapshots
            .OrderByDescending(snapshot => snapshot.CapturedAtUtc)
            .Select(snapshot => snapshot.ToInfo())];
    }

    public McpMemorySnapshot? GetMemorySnapshot(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || !_availability.Enabled)
            return null;

        var path = Path.Combine(_options.StorageDirectory, $"{SanitizeId(id)}.json");
        return ReadSnapshot(path);
    }

    public string? GetRawDumpPath(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || !_availability.Enabled)
            return null;

        var snapshot = GetMemorySnapshot(id);
        if (snapshot is null)
            return null;

        IEnumerable<string> matchingDumps = Directory.Exists(_options.StorageDirectory)
            ? Directory.GetFiles(_options.StorageDirectory, "*.dump")
                .Where(path => path.EndsWith($"-{snapshot.Id}.dump", StringComparison.Ordinal))
                .OrderByDescending(File.GetLastWriteTimeUtc)
            : Array.Empty<string>();

        var dump = matchingDumps.FirstOrDefault();
        return dump is not null && File.Exists(dump) ? dump : null;
    }

    public async Task<McpMemorySnapshot> CaptureMemorySnapshotAsync(string role, CancellationToken cancellationToken = default)
    {
        if (!_availability.Enabled)
            throw new InvalidOperationException(_availability.Reason ?? "Memory snapshot collection is disabled.");

        await _captureLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await CaptureLockedAsync(NormalizeRole(role), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _captureLock.Release();
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!CleanStorageAtStartup())
            return;

        if (!_options.Enabled)
        {
            Disable("Memory snapshot collection is disabled by HomeCompanion:MemoryDiagnostics:Enabled=false.");
            return;
        }

        if (_environment.IsDevelopment() ||
            string.Equals(_environment.EnvironmentName, "Offline", StringComparison.OrdinalIgnoreCase))
        {
            Disable($"Memory snapshot collection is disabled in the {_environment.EnvironmentName} environment.");
            return;
        }

        await ValidateStartupAsync(cancellationToken).ConfigureAwait(false);
        if (!_availability.Enabled)
            return;

        _applicationLifetime.ApplicationStopping.Register(() => _hostStopping.Cancel());
        _ = CaptureStartupAndScheduleAsync();
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _hostStopping.Cancel();
        return Task.CompletedTask;
    }

    internal async Task CaptureStartupAndScheduleAsync()
    {
        try
        {
            await _lifeCycleSynchronization
                .WaitForInitializationStageCompletedAsync(
                    AppLifeCycleStage.InitLogics,
                    TimeSpan.FromMinutes(10),
                    _hostStopping.Token)
                .ConfigureAwait(false);

            await CaptureMemorySnapshotAsync(StartupRole, _hostStopping.Token).ConfigureAwait(false);
            await ScheduleDelayedSnapshotAsync(LongRunningRole, _options.LongRunningSnapshotDelay, _hostStopping.Token).ConfigureAwait(false);
            await ScheduleDelayedSnapshotAsync(FiveDayRole, _options.FiveDaySnapshotDelay, _hostStopping.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Memory snapshot scheduler failed.");
        }
    }

    private async Task<McpMemorySnapshot> CaptureLockedAsync(string role, CancellationToken cancellationToken)
    {
        var capturedAt = _timeProvider.GetUtcNow();
        var status = "completed";
        var error = (string?)null;
        var heapEntries = Array.Empty<McpMemoryHeapEntry>();
        var rawDumpBytes = 0L;
        string? dumpSha256 = null;
        string? rawDumpPath = null;

        var id = role switch
        {
            StartupRole => StartupRole,
            LongRunningRole => LongRunningRole,
            FiveDayRole => FiveDayRole,
            _ => $"present-{capturedAt:yyyyMMddTHHmmssfffZ}-{Guid.NewGuid():N}".Replace(".dump", string.Empty, StringComparison.Ordinal),
        };

        var process = CaptureProcessStatus(capturedAt);

        try
        {
            if (string.IsNullOrWhiteSpace(_options.DotnetDumpPath) || !File.Exists(_options.DotnetDumpPath))
                throw new FileNotFoundException("dotnet-dump executable was not found.", _options.DotnetDumpPath);

            Directory.CreateDirectory(_options.StorageDirectory);
            var timestamp = capturedAt.ToString("yyyy-MM-dd'T'HH_mm_ss'Z'");
            rawDumpPath = Path.Combine(_options.StorageDirectory, $"{role}-{timestamp}-{id}.dump");

            using var collectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            collectCts.CancelAfter(_options.CaptureTimeout);

            var collectResult = await RunProcessAsync(
                _options.DotnetDumpPath,
                ["collect", "-p", Process.GetCurrentProcess().Id.ToString(), "-o", rawDumpPath],
                collectCts.Token).ConfigureAwait(false);

            if (collectResult.ExitCode != 0)
                throw new InvalidOperationException($"dotnet-dump collect failed with exit code {collectResult.ExitCode}: {collectResult.Error}");

            rawDumpBytes = new FileInfo(rawDumpPath).Length;
            dumpSha256 = await ComputeSha256Async(rawDumpPath, collectCts.Token).ConfigureAwait(false);

            using var analyzeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            analyzeCts.CancelAfter(_options.CaptureTimeout);
            var analyzeResult = await RunProcessAsync(
                _options.DotnetDumpPath,
                ["analyze", rawDumpPath, "-c", "dumpheap -stat"],
                analyzeCts.Token).ConfigureAwait(false);

            if (analyzeResult.ExitCode != 0)
                throw new InvalidOperationException($"dotnet-dump analyze failed with exit code {analyzeResult.ExitCode}: {analyzeResult.Error}");

            heapEntries = ParseHeapStat(analyzeResult.Output);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            status = "failed";
            error = "Memory snapshot capture timed out.";
        }
        catch (Exception ex)
        {
            status = "failed";
            error = ex.Message;
            _logger.LogWarning(ex, "Memory snapshot capture failed for role {Role}.", role);
        }

        var snapshot = new McpMemorySnapshot(
            id,
            role,
            status,
            capturedAt,
            process,
            heapEntries,
            rawDumpBytes,
            dumpSha256,
            error);

        await SaveSnapshotAsync(snapshot, cancellationToken).ConfigureAwait(false);
        return snapshot;
    }

    private static McpMemoryStatus CaptureProcessStatus(DateTimeOffset capturedAt)
    {
        using var process = Process.GetCurrentProcess();
        process.Refresh();

        var gcInfo = GC.GetGCMemoryInfo();
        var heapLoadPercent = gcInfo.HighMemoryLoadThresholdBytes > 0
            ? gcInfo.MemoryLoadBytes * 100.0 / gcInfo.HighMemoryLoadThresholdBytes
            : 0;

        return new McpMemoryStatus(
            capturedAt,
            process.Id,
            process.WorkingSet64,
            process.PrivateMemorySize64,
            process.VirtualMemorySize64,
            gcInfo.HeapSizeBytes,
            gcInfo.TotalCommittedBytes,
            0L,
            gcInfo.FragmentedBytes,
            heapLoadPercent,
            GC.CollectionCount(0) + GC.CollectionCount(1) + GC.CollectionCount(2),
            GC.CollectionCount(0),
            GC.CollectionCount(1),
            GC.CollectionCount(2));
    }

    internal static McpMemoryHeapEntry[] ParseHeapStat(string output)
    {
        var entries = new List<McpMemoryHeapEntry>();
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Regex.Match(
                line.Trim(),
                @"^(?:[0-9a-f]+\s+)?([\d,]+)\s+([\d,]+)\s+(.+?)\s*$",
                RegexOptions.CultureInvariant);
            if (!match.Success)
                continue;

            var countText = match.Groups[1].Value.Replace(",", string.Empty, StringComparison.Ordinal);
            var totalBytesText = match.Groups[2].Value.Replace(",", string.Empty, StringComparison.Ordinal);

            if (!long.TryParse(countText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)
                || !long.TryParse(totalBytesText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var totalBytes))
                continue;

            var type = match.Groups[3].Value.Trim();
            if (type.Length == 0
                || type.Equals("Class Name", StringComparison.OrdinalIgnoreCase)
                || type.Equals("Free", StringComparison.OrdinalIgnoreCase))
                continue;

            entries.Add(new McpMemoryHeapEntry(type, count, totalBytes));
        }

        return [.. entries
            .OrderByDescending(entry => entry.TotalBytes)
            .ThenBy(entry => entry.Type, StringComparer.Ordinal)];
    }

    private async Task SaveSnapshotAsync(McpMemorySnapshot snapshot, CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(_options.StorageDirectory);
            var finalPath = Path.Combine(_options.StorageDirectory, $"{SanitizeId(snapshot.Id)}.json");
            var temporaryPath = $"{finalPath}.{Guid.NewGuid():N}.tmp";
            await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(snapshot, JsonOptions), cancellationToken).ConfigureAwait(false);
            File.Move(temporaryPath, finalPath, true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not persist memory snapshot {SnapshotId}.", snapshot.Id);
        }
    }

    private bool CleanStorageAtStartup()
    {
        if (string.IsNullOrWhiteSpace(_options.StorageDirectory)
            || !Path.IsPathRooted(_options.StorageDirectory))
        {
            Disable("Memory snapshot storage directory must be configured as an absolute path.");
            return false;
        }

        if (!TryEnsureStorageDirectory(isWritableCheckRequired: false))
            return false;

        try
        {
            foreach (var file in Directory.GetFiles(_options.StorageDirectory, "*", SearchOption.AllDirectories))
            {
                File.Delete(file);
            }
            foreach (var directory in Directory.GetDirectories(_options.StorageDirectory, "*", SearchOption.AllDirectories)
                .OrderByDescending(path => path.Length))
            {
                Directory.Delete(directory, false);
            }
            _logger.LogInformation("Cleaned memory diagnostics storage for the present process execution: {StorageDirectory}", _options.StorageDirectory);
            return true;
        }
        catch (Exception ex)
        {
            Disable($"Memory snapshot storage could not be cleaned or configured: {ex.Message}");
            return false;
        }
    }

    private async Task ValidateStartupAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.StorageDirectory) || !Path.IsPathRooted(_options.StorageDirectory))
        {
            Disable("Memory snapshot storage directory must be configured as an absolute path.");
            return;
        }

        if (string.IsNullOrWhiteSpace(_options.DotnetDumpPath))
        {
            Disable("dotnet-dump tool path is not configured.");
            return;
        }

        if (!File.Exists(_options.DotnetDumpPath))
        {
            Disable($"dotnet-dump tool was not found at '{_options.DotnetDumpPath}'.");
            return;
        }

        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(_options.DotnetDumpPath);
            if ((mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0)
            {
                Disable($"dotnet-dump tool at '{_options.DotnetDumpPath}' is not executable.");
                return;
            }
        }

        if (!TryEnsureStorageDirectory(isWritableCheckRequired: true, cancellationToken))
            return;

        if (_options.CaptureTimeout <= TimeSpan.Zero)
        {
            Disable("Memory snapshot CaptureTimeout must be greater than zero.");
            return;
        }

        if (_options.LongRunningSnapshotDelay <= TimeSpan.Zero)
        {
            Disable("Memory snapshot LongRunningSnapshotDelay must be greater than zero.");
            return;
        }

        if (_options.FiveDaySnapshotDelay <= TimeSpan.Zero)
        {
            Disable("Memory snapshot FiveDaySnapshotDelay must be greater than zero.");
            return;
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            var result = await RunProcessAsync(_options.DotnetDumpPath, ["--help"], cts.Token).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                Disable($"dotnet-dump tool validation failed with exit code {result.ExitCode}: {result.Error}");
                return;
            }
        }
        catch (Exception ex)
        {
            Disable($"dotnet-dump tool could not be executed: {ex.Message}");
            return;
        }

        _availability = new McpMemoryDiagnosticsAvailability(true, null);
        _logger.LogInformation("Memory snapshot collection enabled. Storage={StorageDirectory}, Tool={DotnetDumpPath}", _options.StorageDirectory, _options.DotnetDumpPath);
    }

    private void Disable(string reason)
    {
        _availability = new McpMemoryDiagnosticsAvailability(false, reason);
        _logger.LogWarning("Memory snapshot collection disabled. Reason: {Reason}", reason);
    }

    private bool TryEnsureStorageDirectory(bool isWritableCheckRequired, CancellationToken cancellationToken = default)
    {
        try
        {
            Directory.CreateDirectory(_options.StorageDirectory);

            if (!isWritableCheckRequired)
                return true;

            var testPath = Path.Combine(_options.StorageDirectory, $".write-test-{Guid.NewGuid():N}");
            File.WriteAllText(testPath, "ok");
            File.Delete(testPath);
            return true;
        }
        catch (Exception ex)
        {
            Disable($"Memory snapshot storage directory '{_options.StorageDirectory}' could not be created or written: {ex.Message}");
            return false;
        }
    }

    private McpMemorySnapshot? ReadSnapshot(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            return JsonSerializer.Deserialize<McpMemorySnapshot>(File.ReadAllText(path), JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(ex, "Could not read persisted memory snapshot {SnapshotPath}.", path);
            return null;
        }
    }

    private static string SanitizeId(string id)
    {
        var invalidChars = Path.GetInvalidFileNameChars();
        var sanitized = new string(id.Select(character => invalidChars.Contains(character) ? '_' : character).ToArray());
        return string.IsNullOrWhiteSpace(sanitized) ? "unknown" : sanitized;
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task<ProcessResult> RunProcessAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            },
        };

        foreach (var argument in arguments)
            process.StartInfo.ArgumentList.Add(argument);

        process.Start();
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return new ProcessResult(process.ExitCode, await outputTask.ConfigureAwait(false), await errorTask.ConfigureAwait(false));
    }

    private static string NormalizeRole(string role)
    {
        return role switch
        {
            StartupRole => StartupRole,
            LongRunningRole => LongRunningRole,
            FiveDayRole => FiveDayRole,
            _ => PresentRole,
        };
    }

    private async Task ScheduleDelayedSnapshotAsync(string role, TimeSpan delay, CancellationToken cancellationToken)
    {
        var scheduler = await _schedulerFactory.GetScheduler(cancellationToken).ConfigureAwait(false);
        var jobKey = new JobKey($"memory-snapshot-{role}", SnapshotJobGroup);
        var triggerKey = new TriggerKey($"memory-snapshot-{role}-trigger", SnapshotJobGroup);

        if (await scheduler.CheckExists(jobKey, cancellationToken).ConfigureAwait(false))
            await scheduler.DeleteJob(jobKey, cancellationToken).ConfigureAwait(false);

        var scheduledAtUtc = _timeProvider.GetUtcNow().Add(delay);

        var job = JobBuilder.Create<MemorySnapshotCaptureQuartzJob>()
            .WithIdentity(jobKey)
            .UsingJobData("role", role)
            .Build();

        var trigger = TriggerBuilder.Create()
            .WithIdentity(triggerKey)
            .ForJob(job)
            .StartAt(scheduledAtUtc)
            .WithSimpleSchedule(schedule => schedule.WithMisfireHandlingInstructionFireNow())
            .Build();

        await scheduler.ScheduleJob(job, trigger, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Scheduled memory snapshot role {Role} at {ScheduledAtUtc}.", role, scheduledAtUtc);
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed record ProcessResult(int ExitCode, string Output, string Error);
}
