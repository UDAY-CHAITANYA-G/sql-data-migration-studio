using System.Collections.Concurrent;

namespace DatabaseMigrationTool.Web.Services;

public sealed class LogEntry
{
    public string Timestamp { get; set; } = "";
    public string Level { get; set; } = "INFO";
    public string Message { get; set; } = "";
}

public sealed class MigrationLogger
{
    private readonly string _logFolder;
    private readonly ConcurrentQueue<LogEntry> _recentLogs = new();
    private readonly object _fileLock = new();
    private string _currentLogFile;
    private const int MaxInMemory = 500;

    public MigrationLogger()
    {
        _logFolder = Path.Combine(AppContext.BaseDirectory, "Logs");
        Directory.CreateDirectory(_logFolder);
        _currentLogFile = Path.Combine(_logFolder, $"migration_{DateTime.Now:yyyyMMdd}.log");
    }

    public string StartNewRunLog()
    {
        _currentLogFile = Path.Combine(_logFolder, $"migration_{DateTime.Now:yyyyMMdd_HHmmss}.log");
        Log("INFO", $"=== Started new migration log: {Path.GetFileName(_currentLogFile)} ===");
        return Path.GetFileName(_currentLogFile);
    }

    public void Log(string level, string message)
    {
        var entry = new LogEntry
        {
            Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"),
            Level = level.ToUpperInvariant(),
            Message = message
        };

        _recentLogs.Enqueue(entry);
        while (_recentLogs.Count > MaxInMemory && _recentLogs.TryDequeue(out _)) { }

        var line = $"[{entry.Timestamp}] [{entry.Level}] {entry.Message}{Environment.NewLine}";
        lock (_fileLock)
        {
            File.AppendAllText(_currentLogFile, line);
        }
    }

    public List<LogEntry> GetRecentLogs(int count = 200)
    {
        return _recentLogs.TakeLast(count).ToList();
    }

    public List<object> GetLogFiles()
    {
        if (!Directory.Exists(_logFolder)) return [];
        return Directory.GetFiles(_logFolder, "*.log")
            .Select(f => new FileInfo(f))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => (object)new
            {
                name = f.Name,
                sizeBytes = f.Length,
                modifiedAt = f.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss")
            })
            .ToList();
    }

    public string? ReadLogFile(string fileName)
    {
        var safeName = Path.GetFileName(fileName);
        var fullPath = Path.Combine(_logFolder, safeName);
        if (!File.Exists(fullPath)) return null;
        lock (_fileLock)
        {
            return File.ReadAllText(fullPath);
        }
    }
}
