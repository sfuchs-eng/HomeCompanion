using HomeCompanion.Abstractions;
using HomeCompanion.Core.Mcp;
using HomeCompanion.Server.MemoryDiagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Quartz;

namespace HomeCompanion.Tests;

[TestFixture]
public class McpMemoryDiagnosticsTests
{
    [Test]
    public void SnapshotInfo_SumsHeapBytesAndEntryCount()
    {
        var capturedAt = new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
        var process = new McpMemoryStatus(
            capturedAt,
            123,
            10,
            20,
            30,
            40,
            50,
            0,
            5,
            25,
            3,
            2,
            1,
            0);
        var snapshot = new McpMemorySnapshot(
            "startup",
            "startup",
            "completed",
            capturedAt,
            process,
            [
                new McpMemoryHeapEntry("System.String", 100, 4000),
                new McpMemoryHeapEntry("System.Object", 50, 2000),
            ],
            123456,
            "abc",
            null);

        var info = snapshot.ToInfo();

        Assert.That(info.HeapEntryCount, Is.EqualTo(2));
        Assert.That(info.HeapEntryBytes, Is.EqualTo(6000));
        Assert.That(info.RawDumpBytes, Is.EqualTo(123456));
        Assert.That(info.DumpSha256, Is.EqualTo("abc"));
    }

    [Test]
    public void ParseHeapStat_HandlesCommaSeparatedCountsAndBytes()
    {
        const string output = """
            Statistics:
                      MT  Count TotalSize Class Name
            7fbff6311570      68,553 6,213,170 System.String
            7fbff63151c8       9,900 5,537,805 System.Byte[]
            7fbff63147c8       7,778   944,788 HomeCompanion.Core.Mcp.McpMemoryStatus
            7fbff63155c8       4,073    61,444 Free
            """;

        var entries = MemoryDiagnosticsService.ParseHeapStat(output);

        Assert.That(entries, Has.Length.EqualTo(3));
        Assert.That(entries[0].Type, Is.EqualTo("System.String"));
        Assert.That(entries[0].Count, Is.EqualTo(68553));
        Assert.That(entries[0].TotalBytes, Is.EqualTo(6213170));
        Assert.That(entries.Any(entry => entry.Type == "Free"), Is.False);
    }

    [Test]
    public async Task StartAsync_AwaitsValidationAndDisablesRelativeStorageDirectory()
    {
        var lifetime = new Mock<IHostApplicationLifetime>();
        var environment = new Mock<IHostEnvironment>();
        var lifeCycle = new Mock<IHomeCompanionLifeCycleSynchronization>();
        var schedulerFactory = new Mock<ISchedulerFactory>();
        environment.SetupGet(value => value.EnvironmentName).Returns("Production");

        var options = Options.Create(new MemoryDiagnosticsOptions
        {
            Enabled = true,
            StorageDirectory = "relative-storage",
            DotnetDumpPath = "/definitely/missing/dotnet-dump",
            CaptureTimeout = TimeSpan.FromMinutes(1),
            LongRunningSnapshotDelay = TimeSpan.FromHours(48),
        });

        var service = new MemoryDiagnosticsService(
            lifetime.Object,
            environment.Object,
            NullLogger<MemoryDiagnosticsService>.Instance,
            TimeProvider.System,
            lifeCycle.Object,
            schedulerFactory.Object,
            options);

        await service.StartAsync(CancellationToken.None);

        var availability = service.GetAvailability();
        Assert.That(availability.Enabled, Is.False);
        Assert.That(availability.Reason, Does.Contain("absolute path"));
    }

    [Test]
    public async Task CaptureStartupAndScheduleAsync_WaitsForInitLogics()
    {
        var storageDirectory = Path.Combine(Path.GetTempPath(), $"hc-memory-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(storageDirectory);

        try
        {
            var lifetime = new Mock<IHostApplicationLifetime>();
            var environment = new Mock<IHostEnvironment>();
            var lifeCycle = new Mock<IHomeCompanionLifeCycleSynchronization>();
            var schedulerFactory = new Mock<ISchedulerFactory>();
            var scheduler = new Mock<IScheduler>();

            schedulerFactory
                .Setup(value => value.GetScheduler(It.IsAny<CancellationToken>()))
                .ReturnsAsync(scheduler.Object);

            scheduler
                .Setup(value => value.CheckExists(It.IsAny<JobKey>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(false);

            scheduler
                .Setup(value => value.ScheduleJob(It.IsAny<IJobDetail>(), It.IsAny<ITrigger>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(DateTimeOffset.UtcNow);

            lifeCycle
                .Setup(value => value.WaitForInitializationStageCompletedAsync(
                    AppLifeCycleStage.InitLogics,
                    It.IsAny<TimeSpan>(),
                    It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var options = Options.Create(new MemoryDiagnosticsOptions
            {
                Enabled = true,
                StorageDirectory = storageDirectory,
                DotnetDumpPath = "/definitely/missing/dotnet-dump",
                CaptureTimeout = TimeSpan.FromSeconds(1),
                LongRunningSnapshotDelay = TimeSpan.FromMilliseconds(1),
                FiveDaySnapshotDelay = TimeSpan.FromMilliseconds(2),
            });

            var service = new MemoryDiagnosticsService(
                lifetime.Object,
                environment.Object,
                NullLogger<MemoryDiagnosticsService>.Instance,
                TimeProvider.System,
                lifeCycle.Object,
                schedulerFactory.Object,
                options);

            // Bypass startup validation to focus this test on scheduling flow.
            typeof(MemoryDiagnosticsService)
                .GetField("_availability", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?.SetValue(service, new McpMemoryDiagnosticsAvailability(true, null));

            await service.CaptureStartupAndScheduleAsync();

            lifeCycle.Verify(value => value.WaitForInitializationStageCompletedAsync(
                AppLifeCycleStage.InitLogics,
                It.IsAny<TimeSpan>(),
                It.IsAny<CancellationToken>()), Times.Once);

            scheduler.Verify(value => value.ScheduleJob(
                It.Is<IJobDetail>(job => job.Key.Name == "memory-snapshot-48h"),
                It.IsAny<ITrigger>(),
                It.IsAny<CancellationToken>()), Times.Once);

            scheduler.Verify(value => value.ScheduleJob(
                It.Is<IJobDetail>(job => job.Key.Name == "memory-snapshot-5d"),
                It.IsAny<ITrigger>(),
                It.IsAny<CancellationToken>()), Times.Once);
        }
        finally
        {
            if (Directory.Exists(storageDirectory))
                Directory.Delete(storageDirectory, recursive: true);
        }
    }
}
