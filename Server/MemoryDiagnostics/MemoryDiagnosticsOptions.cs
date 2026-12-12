namespace HomeCompanion.Server.MemoryDiagnostics;

/// <summary>
/// Configures production memory snapshot collection.
/// </summary>
public sealed class MemoryDiagnosticsOptions
{
    /// <summary>
    /// Configuration section name.
    /// </summary>
    public const string SectionName = "HomeCompanion:MemoryDiagnostics";

    /// <summary>
    /// Directory used for raw dumps and heap summaries.
    /// </summary>
    public string StorageDirectory { get; set; } = "/var/lib/homecompanion/memory-diagnostics";

    /// <summary>
    /// Absolute path to the dotnet-dump executable.
    /// </summary>
    public string DotnetDumpPath { get; set; } = "/opt/dotnet-tools/dotnet-dump";

    /// <summary>
    /// Delay after application startup before the 48-hour snapshot is conceptually due.
    /// </summary>
    public TimeSpan LongRunningSnapshotDelay { get; set; } = TimeSpan.FromHours(48);

    /// <summary>
    /// Maximum time allowed for dump collection and heap analysis.
    /// </summary>
    public TimeSpan CaptureTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Enables automatic and on-demand memory snapshot collection.
    /// </summary>
    public bool Enabled { get; set; } = true;
}
