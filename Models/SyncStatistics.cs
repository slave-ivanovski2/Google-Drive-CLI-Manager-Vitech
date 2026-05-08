using System.Threading;

namespace Google_Drive_CLI_Manager.Models;

/// <summary>
/// Thread-safe container for sync operation statistics.
/// All mutation methods use Interlocked to avoid race conditions
/// when multiple download tasks update counters concurrently.
/// </summary>
public sealed class SyncStatistics
{
    private int _successCount;
    private int _failureCount;
    private long _bytesDownloaded;

    public int TotalFiles { get; set; }

    public int SuccessCount => Volatile.Read(ref _successCount);
    public int FailureCount => Volatile.Read(ref _failureCount);
    public long BytesDownloaded => Volatile.Read(ref _bytesDownloaded);

    public void RecordSuccess(long bytes = 0)
    {
        Interlocked.Increment(ref _successCount);
        if (bytes > 0)
            Interlocked.Add(ref _bytesDownloaded, bytes);
    }

    public void RecordFailure()
    {
        Interlocked.Increment(ref _failureCount);
    }

    public string FormatBytes()
    {
        double b = BytesDownloaded;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int i = 0;
        while (b >= 1024 && i < units.Length - 1) { b /= 1024; i++; }
        return $"{b:F2} {units[i]}";
    }
}
