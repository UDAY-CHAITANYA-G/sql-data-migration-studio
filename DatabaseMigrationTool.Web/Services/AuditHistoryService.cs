using System.Text.Json;

namespace DatabaseMigrationTool.Web.Services;

public sealed class AuditRunRecord
{
    public string JobId { get; set; } = "";
    public string Status { get; set; } = "Running"; // Running | Completed | Cancelled | Failed
    public string StartedAt { get; set; } = "";
    public string? CompletedAt { get; set; }
    public long DurationMs { get; set; }
    public string SourceServer { get; set; } = "";
    public string SourceDb { get; set; } = "";
    public string DestinationServer { get; set; } = "";
    public string DestinationDb { get; set; } = "";
    public string Mode { get; set; } = "";
    public int ChunkSize { get; set; }
    public int MaxWorkers { get; set; }
    public int TotalTables { get; set; }
    public int SuccessCount { get; set; }
    public int FailedCount { get; set; }
    public long TotalRead { get; set; }
    public long TotalInserted { get; set; }
    public long TotalUpdated { get; set; }
    public long TotalSkipped { get; set; }
    public string LogFileName { get; set; } = "";
    public List<WebTransferResult> TableResults { get; set; } = [];
}

public sealed class AuditHistoryService
{
    private readonly string _historyFile;
    private readonly object _lock = new();
    private readonly List<AuditRunRecord> _records;

    public AuditHistoryService()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "AuditHistory");
        Directory.CreateDirectory(folder);
        _historyFile = Path.Combine(folder, "audit_history.json");

        if (File.Exists(_historyFile))
        {
            try
            {
                var json = File.ReadAllText(_historyFile);
                _records = JsonSerializer.Deserialize<List<AuditRunRecord>>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                }) ?? [];
            }
            catch
            {
                _records = [];
            }
        }
        else
        {
            _records = [];
        }
    }

    public void SaveOrUpdate(AuditRunRecord record)
    {
        lock (_lock)
        {
            var idx = _records.FindIndex(r => r.JobId == record.JobId);
            if (idx >= 0) _records[idx] = record;
            else _records.Insert(0, record);

            if (_records.Count > 200) _records.RemoveRange(200, _records.Count - 200);

            var json = JsonSerializer.Serialize(_records, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_historyFile, json);
        }
    }

    public List<object> GetSummaries()
    {
        lock (_lock)
        {
            return _records.Select(r => (object)new
            {
                r.JobId,
                r.Status,
                r.StartedAt,
                r.CompletedAt,
                r.DurationMs,
                r.SourceServer,
                r.SourceDb,
                r.DestinationServer,
                r.DestinationDb,
                r.Mode,
                r.TotalTables,
                r.SuccessCount,
                r.FailedCount,
                r.TotalRead,
                r.TotalInserted,
                r.TotalUpdated,
                r.TotalSkipped,
                r.LogFileName
            }).ToList();
        }
    }

    public AuditRunRecord? GetById(string jobId)
    {
        lock (_lock)
        {
            return _records.FirstOrDefault(r => r.JobId == jobId);
        }
    }
}
