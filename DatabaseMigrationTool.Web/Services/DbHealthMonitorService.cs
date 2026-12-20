using Microsoft.Data.SqlClient;

namespace DatabaseMigrationTool.Web.Services;

public sealed class DbHealthSnapshot
{
    public bool Reachable { get; set; }
    public int ActiveRequests { get; set; }
    public int RunnableTasks { get; set; }
    public int BlockedSessions { get; set; }
    public string LoadLevel { get; set; } = "Unknown"; // Low | Moderate | High
    public int RecommendedWorkers { get; set; } = 2;
    public string? Note { get; set; }
}

public sealed class DbHealthMonitorService(ConnectionConfigService configService)
{
    public async Task<DbHealthSnapshot> CheckDestinationHealthAsync(int maxWorkers, CancellationToken ct = default)
    {
        var snap = new DbHealthSnapshot();
        try
        {
            await using var conn = new SqlConnection(configService.Destination.ToConnectionString("master"));
            await conn.OpenAsync(ct);

            const string sql = @"
SELECT
    (SELECT COUNT(*) FROM sys.dm_exec_requests WHERE session_id > 50 AND status IN ('running', 'runnable', 'suspended')) AS ActiveRequests,
    (SELECT ISNULL(SUM(runnable_tasks_count), 0) FROM sys.dm_os_schedulers WHERE status = 'VISIBLE ONLINE') AS RunnableTasks,
    (SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id <> 0 AND session_id > 50) AS BlockedSessions;";

            await using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 5 };
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                snap.Reachable = true;
                snap.ActiveRequests = reader.GetInt32(0);
                snap.RunnableTasks = reader.GetInt32(1);
                snap.BlockedSessions = reader.GetInt32(2);
            }

            if (snap.BlockedSessions > 0 || snap.RunnableTasks >= 8 || snap.ActiveRequests >= 20)
            {
                snap.LoadLevel = "High";
                snap.RecommendedWorkers = 1;
            }
            else if (snap.RunnableTasks >= 3 || snap.ActiveRequests >= 8)
            {
                snap.LoadLevel = "Moderate";
                snap.RecommendedWorkers = Math.Max(1, maxWorkers / 2);
            }
            else
            {
                snap.LoadLevel = "Low";
                snap.RecommendedWorkers = maxWorkers;
            }
        }
        catch (Exception ex)
        {
            snap.Reachable = false;
            snap.LoadLevel = "Unknown";
            snap.RecommendedWorkers = Math.Min(2, maxWorkers);
            snap.Note = ex.Message;
        }

        return snap;
    }
}
