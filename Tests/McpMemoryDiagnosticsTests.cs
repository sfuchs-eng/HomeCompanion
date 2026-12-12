using HomeCompanion.Core.Mcp;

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
}
