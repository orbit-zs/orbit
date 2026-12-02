using System.Globalization;
using System.Text;
using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Domain;

namespace VpnZapretTray.Core.Diagnostics;

/// <summary>
/// Thread-safe size-rotating file logger with an in-memory ring buffer for live UI diagnostics.
/// Rotates active log file into .1 .. .N once MaxFileSizeBytes is exceeded.
/// </summary>
public sealed class RollingFileLogger : IAppLogger
{
    private readonly object _sync = new();
    private readonly string _logDirectory;
    private readonly string _baseFileName;
    private readonly long _maxFileSizeBytes;
    private readonly int _maxRetainedFiles;
    private readonly int _ringBufferCapacity;
    private readonly Queue<AppLogEntry> _ringBuffer;
    private readonly IClock _clock;

    public RollingFileLogger(
        string logDirectory,
        string baseFileName = "app.log",
        long maxFileSizeBytes = 2 * 1024 * 1024,
        int maxRetainedFiles = 5,
        int ringBufferCapacity = 500,
        IClock? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseFileName);

        _logDirectory = logDirectory;
        _baseFileName = baseFileName;
        _maxFileSizeBytes = Math.Max(1024, maxFileSizeBytes);
        _maxRetainedFiles = Math.Max(1, maxRetainedFiles);
        _ringBufferCapacity = Math.Max(10, ringBufferCapacity);
        _ringBuffer = new Queue<AppLogEntry>(_ringBufferCapacity);
        _clock = clock ?? SystemClock.Instance;

        Directory.CreateDirectory(_logDirectory);
    }

    public string CurrentLogPath => Path.Combine(_logDirectory, _baseFileName);
    public string LogDirectory => _logDirectory;

    public event Action<AppLogEntry>? EntryLogged;

    public void Log(AppLogLevel level, string category, string message, Exception? exception = null)
    {
        AppLogEntry entry = new(
            _clock.UtcNow,
            level,
            string.IsNullOrWhiteSpace(category) ? "App" : category,
            message ?? string.Empty,
            exception?.ToString());

        lock (_sync)
        {
            if (_ringBuffer.Count >= _ringBufferCapacity)
            {
                _ringBuffer.Dequeue();
            }

            _ringBuffer.Enqueue(entry);
            WriteToDiskLocked(entry.FormattedLine);
        }

        EntryLogged?.Invoke(entry);
    }

    public IReadOnlyList<AppLogEntry> GetRecentEntries()
    {
        lock (_sync)
        {
            return _ringBuffer.ToArray();
        }
    }

    public IReadOnlyList<string> GetAllLogFilePaths()
    {
        List<string> files = [];
        if (File.Exists(CurrentLogPath))
        {
            files.Add(CurrentLogPath);
        }

        for (int i = 1; i <= _maxRetainedFiles; i++)
        {
            string rotated = GetRotatedPath(i);
            if (File.Exists(rotated))
            {
                files.Add(rotated);
            }
        }

        return files;
    }

    private void WriteToDiskLocked(string line)
    {
        try
        {
            Directory.CreateDirectory(_logDirectory);
            string payload = line + Environment.NewLine;
            long incomingBytes = Encoding.UTF8.GetByteCount(payload);

            FileInfo currentInfo = new(CurrentLogPath);
            if (currentInfo.Exists && currentInfo.Length + incomingBytes > _maxFileSizeBytes)
            {
                RotateFilesLocked();
            }

            File.AppendAllText(CurrentLogPath, payload, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch
        {
            // Never crash application due to file I/O contention
        }
    }

    private void RotateFilesLocked()
    {
        try
        {
            string oldest = GetRotatedPath(_maxRetainedFiles);
            if (File.Exists(oldest))
            {
                File.Delete(oldest);
            }

            for (int i = _maxRetainedFiles - 1; i >= 1; i--)
            {
                string src = GetRotatedPath(i);
                string dst = GetRotatedPath(i + 1);
                if (File.Exists(src))
                {
                    File.Move(src, dst, overwrite: true);
                }
            }

            if (File.Exists(CurrentLogPath))
            {
                File.Move(CurrentLogPath, GetRotatedPath(1), overwrite: true);
            }
        }
        catch
        {
            // Ignore rotation failure
        }
    }

    private string GetRotatedPath(int index) =>
        Path.Combine(_logDirectory, string.Create(CultureInfo.InvariantCulture, $"{_baseFileName}.{index}"));
}
