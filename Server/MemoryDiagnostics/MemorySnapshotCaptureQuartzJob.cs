using HomeCompanion.Core.Mcp;
using Microsoft.Extensions.Logging;
using Quartz;

namespace HomeCompanion.Server.MemoryDiagnostics;

internal sealed class MemorySnapshotCaptureQuartzJob(
    IMcpMemoryDiagnosticsService memoryDiagnostics,
    ILogger<MemorySnapshotCaptureQuartzJob> logger) : IJob
{
    private readonly IMcpMemoryDiagnosticsService _memoryDiagnostics = memoryDiagnostics;
    private readonly ILogger<MemorySnapshotCaptureQuartzJob> _logger = logger;

    public async Task Execute(IJobExecutionContext context)
    {
        var role = context.MergedJobDataMap.GetString("role") ?? "present";
        var snapshot = await _memoryDiagnostics.CaptureMemorySnapshotAsync(role, context.CancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Captured scheduled memory snapshot {SnapshotId} for role {Role} with status {Status}.", snapshot.Id, snapshot.Role, snapshot.Status);
    }
}
