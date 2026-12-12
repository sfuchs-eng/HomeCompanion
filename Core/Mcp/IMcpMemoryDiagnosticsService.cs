namespace HomeCompanion.Core.Mcp;

/// <summary>
/// Provides lightweight memory status and managed heap snapshots for MCP diagnostics.
/// </summary>
public interface IMcpMemoryDiagnosticsService
{
    /// <summary>
    /// Gets the present process and garbage collector memory status.
    /// </summary>
    McpMemoryStatus GetPresentMemoryStatus();

    /// <summary>
    /// Lists available memory snapshots.
    /// </summary>
    IReadOnlyList<McpMemorySnapshotInfo> ListMemorySnapshots();

    /// <summary>
    /// Gets one memory snapshot by identifier.
    /// </summary>
    McpMemorySnapshot? GetMemorySnapshot(string id);

    /// <summary>
    /// Captures a new managed heap snapshot.
    /// </summary>
    Task<McpMemorySnapshot> CaptureMemorySnapshotAsync(string role, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the local raw dump path for an available snapshot.
    /// </summary>
    string? GetRawDumpPath(string id);

    /// <summary>
    /// Reports whether memory snapshot collection is available and why it may be disabled.
    /// </summary>
    McpMemoryDiagnosticsAvailability GetAvailability();
}

/// <summary>
/// Reports memory diagnostics availability.
/// </summary>
/// <param name="Enabled">Whether snapshot collection is available.</param>
/// <param name="Reason">Human-readable startup validation or configuration reason.</param>
public sealed record McpMemoryDiagnosticsAvailability(bool Enabled, string? Reason);

/// <summary>
/// Describes present process and garbage collector memory usage.
/// </summary>
public sealed record McpMemoryStatus(
    DateTimeOffset CapturedAtUtc,
    int ProcessId,
    long WorkingSetBytes,
    long PrivateMemoryBytes,
    long VirtualMemoryBytes,
    long GCHeapSizeBytes,
    long CommittedBytes,
    long HeapHardLimitBytes,
    long FragmentedBytes,
    double HeapLoadPercent,
    int TotalCollections,
    int Generation0Collections,
    int Generation1Collections,
    int Generation2Collections);

/// <summary>
/// Describes a memory snapshot without embedding the complete heap table.
/// </summary>
public sealed record McpMemorySnapshotInfo(
    string Id,
    string Role,
    string Status,
    DateTimeOffset CapturedAtUtc,
    McpMemoryStatus Process,
    int HeapEntryCount,
    long HeapEntryBytes,
    long RawDumpBytes,
    string? DumpSha256,
    string? Error);

/// <summary>
/// Describes one managed object type in a heap snapshot.
/// </summary>
public sealed record McpMemoryHeapEntry(string Type, long Count, long TotalBytes);

/// <summary>
/// Contains a complete memory snapshot and its managed heap statistics.
/// </summary>
public sealed record McpMemorySnapshot(
    string Id,
    string Role,
    string Status,
    DateTimeOffset CapturedAtUtc,
    McpMemoryStatus Process,
    IReadOnlyList<McpMemoryHeapEntry> HeapEntries,
    long RawDumpBytes,
    string? DumpSha256,
    string? Error)
{
    /// <summary>
    /// Gets this snapshot as list metadata.
    /// </summary>
    public McpMemorySnapshotInfo ToInfo()
    {
        return new McpMemorySnapshotInfo(
            Id,
            Role,
            Status,
            CapturedAtUtc,
            Process,
            HeapEntries.Count,
            HeapEntries.Sum(entry => entry.TotalBytes),
            RawDumpBytes,
            DumpSha256,
            Error);
    }
}
