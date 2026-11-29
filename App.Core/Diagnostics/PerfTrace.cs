using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace App.Core.Diagnostics;

/// <summary>
/// Low-volume performance trace for diagnosing UI stalls (the Windows "Not Responding" freeze).
/// Disabled until a host sets <see cref="LogFilePath"/>; MAUI points it at the app data folder at
/// startup. Only slow operations and dispatcher gaps are written, so the file stays small.
/// Writing happens on the thread pool: a trace call never adds disk I/O to the caller's thread.
/// </summary>
public static class PerfTrace
{
    /// <summary>Operations at or above this duration are logged.</summary>
    public const int DefaultSlowMs = 150;

    private static readonly object FileGate = new();
    private static readonly ConcurrentQueue<string> Pending = new();
    private static int _flushing;
    private static string? _logFilePath;

    /// <summary>Path of the trace file. Null/empty keeps the trace disabled.</summary>
    public static string? LogFilePath
    {
        get => Volatile.Read(ref _logFilePath);
        set
        {
            Volatile.Write(ref _logFilePath, string.IsNullOrWhiteSpace(value) ? null : value);
            var path = LogFilePath;
            if (path is null)
                return;

            // Keep the previous run's tail for comparison, but cap how much history accumulates.
            TryTrim(path, 2 * 1024 * 1024);
            Write("[perf] trace started");
        }
    }

    public static bool Enabled => LogFilePath is not null;

    public static int SlowThresholdMs { get; set; } = DefaultSlowMs;

    /// <summary>Timer/measurement scope. Logs on dispose when the operation took longer than the threshold.</summary>
    public static Scope Begin(string label)
    {
        return Enabled ? new Scope(label) : default;
    }

    public static void Slow(string label, double elapsedMs)
    {
        if (Enabled && elapsedMs >= SlowThresholdMs)
            Write($"[slow] {elapsedMs:0} ms  {label}");
    }

    /// <summary>A gap between a scheduled dispatcher probe and its execution.</summary>
    public static void UiStall(long elapsedMs, string detail)
    {
        if (Enabled)
            Write($"[ui] blocked ~{elapsedMs} ms {detail}");
    }

    public static void Write(string message)
    {
        if (LogFilePath is null)
            return;

        Pending.Enqueue($"{DateTime.Now:HH:mm:ss.fff}  {message}");
        if (Pending.Count > 5000)
        {
            // The UI is badly stalled; keep the newest lines and drop history.
            while (Pending.Count > 2500 && Pending.TryDequeue(out _)) { }
        }

        Flush();
    }

    public readonly struct Scope : IDisposable
    {
        private readonly string? _label;
        private readonly long _started;

        internal Scope(string label)
        {
            _label = label;
            _started = Stopwatch.GetTimestamp();
        }

        public void Dispose()
        {
            if (_label is null)
                return;
            Slow(_label, Stopwatch.GetElapsedTime(_started).TotalMilliseconds);
        }
    }

    private static void Flush()
    {
        if (Interlocked.CompareExchange(ref _flushing, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                var path = LogFilePath;
                if (path is null)
                    return;

                var sb = new StringBuilder();
                while (Pending.TryDequeue(out var line))
                    sb.AppendLine(line);
                if (sb.Length == 0)
                    return;

                lock (FileGate)
                {
                    var dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);
                    File.AppendAllText(path, sb.ToString());
                }
            }
            catch
            {
                // Diagnostics must never affect the app.
            }
            finally
            {
                Interlocked.Exchange(ref _flushing, 0);
                if (!Pending.IsEmpty)
                    Flush();
            }
        });
    }

    private static void TryTrim(string path, long maxBytes)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= maxBytes)
                return;
            File.Move(path, path + ".old", overwrite: true);
        }
        catch
        {
            // ignore
        }
    }
}
