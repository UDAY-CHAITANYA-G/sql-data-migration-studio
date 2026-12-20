using DatabaseMigrationTool.Models;
using Microsoft.Data.SqlClient;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace DatabaseMigrationTool.Web.Services;

public sealed class WebTransferResult
{
    public string SourceTable { get; set; } = "";
    public string DestinationTable { get; set; } = "";
    public bool Success { get; set; }
    public long Read { get; set; }
    public long Inserted { get; set; }
    public long Updated { get; set; }
    public long Skipped { get; set; }
    public int ChunksProcessed { get; set; }
    public long DurationMs { get; set; }
    public string? Error { get; set; }
}

public sealed class MigrationJobPairInput
{
    public string SourceTable { get; set; } = "";
    public string DestinationTable { get; set; } = "";
    public List<ColumnMapping> Mappings { get; set; } = [];
}

public sealed class MigrationJobStatus
{
    public string JobId { get; set; } = "";
    public bool IsRunning { get; set; }
    public bool IsCancelled { get; set; }
    public string Phase { get; set; } = "Idle";
    public string LogFileName { get; set; } = "";
    public int TotalTables { get; set; }
    public int CompletedTables { get; set; }
    public int ActiveWorkers { get; set; }
    public int TargetWorkers { get; set; }
    public List<string> ActiveTableNames { get; set; } = [];
    public DbHealthSnapshot? LastHealth { get; set; }
    public long TotalRead { get; set; }
    public long TotalInserted { get; set; }
    public long TotalUpdated { get; set; }
    public long TotalSkipped { get; set; }
    public int SuccessCount { get; set; }
    public int FailedCount { get; set; }
    public List<WebTransferResult> Results { get; set; } = [];
}

public sealed class WebMigrationService(
    ConnectionConfigService configService,
    SchemaService schemaService,
    EngineConfigService engineConfig,
    MigrationLogger logger,
    DbHealthMonitorService healthMonitor,
    AuditHistoryService auditHistory)
{
    private readonly object _jobLock = new();
    private CancellationTokenSource? _jobCts;
    private MigrationJobStatus _status = new();

    public MigrationJobStatus GetJobStatus()
    {
        lock (_jobLock)
        {
            return new MigrationJobStatus
            {
                JobId = _status.JobId,
                IsRunning = _status.IsRunning,
                IsCancelled = _status.IsCancelled,
                Phase = _status.Phase,
                LogFileName = _status.LogFileName,
                TotalTables = _status.TotalTables,
                CompletedTables = _status.CompletedTables,
                ActiveWorkers = _status.ActiveWorkers,
                TargetWorkers = _status.TargetWorkers,
                ActiveTableNames = [.. _status.ActiveTableNames],
                LastHealth = _status.LastHealth,
                TotalRead = _status.TotalRead,
                TotalInserted = _status.TotalInserted,
                TotalUpdated = _status.TotalUpdated,
                TotalSkipped = _status.TotalSkipped,
                SuccessCount = _status.SuccessCount,
                FailedCount = _status.FailedCount,
                Results = [.. _status.Results]
            };
        }
    }

    public bool CancelCurrentJob()
    {
        lock (_jobLock)
        {
            if (!_status.IsRunning || _jobCts == null) return false;
            _status.IsCancelled = true;
            _status.Phase = "Cancelling...";
            _jobCts.Cancel();
            logger.Log("WARN", $"Cancellation requested for job {_status.JobId}");
            return true;
        }
    }

    public string StartMigrationJob(
        string sourceDb,
        string destinationDb,
        string mode,
        bool sortByForeignKeys,
        List<MigrationJobPairInput> pairs)
    {
        lock (_jobLock)
        {
            if (_status.IsRunning)
                throw new InvalidOperationException("A migration job is already running.");

            _jobCts = new CancellationTokenSource();
            var logFile = logger.StartNewRunLog();
            var jobId = Guid.NewGuid().ToString("N")[..8];

            _status = new MigrationJobStatus
            {
                JobId = jobId,
                IsRunning = true,
                Phase = "Initializing...",
                LogFileName = logFile,
                TotalTables = pairs.Count,
                TargetWorkers = engineConfig.Settings.MaxParallelWorkers
            };

            var ct = _jobCts.Token;
            _ = Task.Run(() => RunJobAsync(jobId, sourceDb, destinationDb, mode, sortByForeignKeys, pairs, ct), CancellationToken.None);
            return jobId;
        }
    }

    private async Task RunJobAsync(
        string jobId,
        string sourceDb,
        string destinationDb,
        string mode,
        bool sortByForeignKeys,
        List<MigrationJobPairInput> pairs,
        CancellationToken ct)
    {
        var jobSw = Stopwatch.StartNew();
        var startedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        var settings = engineConfig.Settings;
        logger.Log("INFO", $"Job {jobId} started: {sourceDb} -> {destinationDb} | Mode={mode} | Tables={pairs.Count} | ChunkSize={settings.ChunkSize} | MaxWorkers={settings.MaxParallelWorkers} | Adaptive={settings.AdaptiveParallelism}");

        var auditRecord = new AuditRunRecord
        {
            JobId = jobId,
            Status = "Running",
            StartedAt = startedAt,
            SourceServer = configService.Source.Server,
            SourceDb = sourceDb,
            DestinationServer = configService.Destination.Server,
            DestinationDb = destinationDb,
            Mode = mode,
            ChunkSize = settings.ChunkSize,
            MaxWorkers = settings.MaxParallelWorkers,
            TotalTables = pairs.Count,
            LogFileName = _status.LogFileName
        };
        auditHistory.SaveOrUpdate(auditRecord);

        try
        {
            List<List<MigrationJobPairInput>> waves;
            if (sortByForeignKeys && pairs.Count > 1)
            {
                UpdatePhase("Analyzing FK dependency waves...");
                var fkWaves = await schemaService.GetForeignKeyWavesAsync(
                    configService.Destination,
                    destinationDb,
                    pairs.Select(p => p.DestinationTable),
                    ct);

                waves = fkWaves
                    .Select(w => w.SelectMany(d => pairs.Where(p => p.DestinationTable.Equals(d, StringComparison.OrdinalIgnoreCase))).ToList())
                    .Where(w => w.Count > 0)
                    .ToList();

                logger.Log("INFO", $"Grouped {pairs.Count} tables into {waves.Count} FK dependency wave(s).");
            }
            else
            {
                waves = [pairs];
            }

            for (int w = 0; w < waves.Count; w++)
            {
                ct.ThrowIfCancellationRequested();
                var wave = waves[w];
                UpdatePhase($"Executing Wave {w + 1}/{waves.Count} ({wave.Count} tables)...");

                var queue = new ConcurrentQueue<MigrationJobPairInput>(wave);
                var runningTasks = new List<Task>();
                int waveMax = Math.Min(settings.MaxParallelWorkers, wave.Count);

                while (!queue.IsEmpty || runningTasks.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();

                    int allowedWorkers = waveMax;
                    if (settings.AdaptiveParallelism)
                    {
                        var health = await healthMonitor.CheckDestinationHealthAsync(waveMax, ct);
                        allowedWorkers = Math.Max(1, Math.Min(waveMax, health.RecommendedWorkers));
                        lock (_jobLock)
                        {
                            _status.LastHealth = health;
                            _status.TargetWorkers = allowedWorkers;
                        }
                    }

                    while (runningTasks.Count < allowedWorkers && queue.TryDequeue(out var nextPair))
                    {
                        var task = ExecutePairWithTrackingAsync(sourceDb, destinationDb, mode, nextPair, ct);
                        runningTasks.Add(task);
                    }

                    if (runningTasks.Count > 0)
                    {
                        var completed = await Task.WhenAny(runningTasks);
                        runningTasks.Remove(completed);
                        await completed;
                    }
                    else
                    {
                        await Task.Delay(250, ct);
                    }
                }
            }

            UpdatePhase("Completed");
            logger.Log("INFO", $"Job {jobId} completed. Success={_status.SuccessCount}, Failed={_status.FailedCount}, Inserted={_status.TotalInserted:N0}, Updated={_status.TotalUpdated:N0}");
        }
        catch (OperationCanceledException)
        {
            UpdatePhase("Cancelled");
            logger.Log("WARN", $"Job {jobId} was cancelled by user.");
        }
        catch (Exception ex)
        {
            UpdatePhase($"Failed: {ex.Message}");
            logger.Log("ERROR", $"Job {jobId} failed: {ex}");
        }
        finally
        {
            jobSw.Stop();
            lock (_jobLock)
            {
                _status.IsRunning = false;
                _status.ActiveWorkers = 0;
                _status.ActiveTableNames.Clear();

                auditRecord.Status = _status.IsCancelled ? "Cancelled" : (_status.Phase.StartsWith("Failed") ? "Failed" : "Completed");
                auditRecord.CompletedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                auditRecord.DurationMs = jobSw.ElapsedMilliseconds;
                auditRecord.SuccessCount = _status.SuccessCount;
                auditRecord.FailedCount = _status.FailedCount;
                auditRecord.TotalRead = _status.TotalRead;
                auditRecord.TotalInserted = _status.TotalInserted;
                auditRecord.TotalUpdated = _status.TotalUpdated;
                auditRecord.TotalSkipped = _status.TotalSkipped;
                auditRecord.TableResults = [.. _status.Results];
            }
            auditHistory.SaveOrUpdate(auditRecord);
        }
    }

    private async Task ExecutePairWithTrackingAsync(
        string sourceDb,
        string destinationDb,
        string mode,
        MigrationJobPairInput pair,
        CancellationToken ct)
    {
        lock (_jobLock)
        {
            _status.ActiveWorkers++;
            _status.ActiveTableNames.Add($"{pair.SourceTable} -> {pair.DestinationTable}");
        }

        try
        {
            var res = await TransferTableAsync(sourceDb, pair.SourceTable, destinationDb, pair.DestinationTable, pair.Mappings, mode, ct);
            lock (_jobLock)
            {
                _status.CompletedTables++;
                _status.TotalRead += res.Read;
                _status.TotalInserted += res.Inserted;
                _status.TotalUpdated += res.Updated;
                _status.TotalSkipped += res.Skipped;
                if (res.Success) _status.SuccessCount++;
                else _status.FailedCount++;
                _status.Results.Insert(0, res);
            }
        }
        finally
        {
            lock (_jobLock)
            {
                _status.ActiveWorkers = Math.Max(0, _status.ActiveWorkers - 1);
                _status.ActiveTableNames.Remove($"{pair.SourceTable} -> {pair.DestinationTable}");
            }
        }
    }

    private void UpdatePhase(string phase)
    {
        lock (_jobLock) _status.Phase = phase;
    }

    public async Task<WebTransferResult> TransferTableAsync(
        string sourceDb,
        string sourceTable,
        string destinationDb,
        string destinationTable,
        List<ColumnMapping> mappings,
        string mode,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var settings = engineConfig.Settings;
        var chunkSize = settings.ChunkSize;
        var timeout = settings.CommandTimeoutSeconds;
        var result = new WebTransferResult
        {
            SourceTable = sourceTable,
            DestinationTable = destinationTable
        };

        logger.Log("INFO", $"[{sourceTable} -> {destinationTable}] Starting transfer (Mode={mode}, ChunkSize={chunkSize}, CommitPerChunk={settings.CommitPerChunk})");

        try
        {
            var (sourceSchema, sourceName) = SchemaService.SplitTable(sourceTable);
            var (destSchema, destName) = SchemaService.SplitTable(destinationTable);

            var srcColumns = await schemaService.GetColumnsAsync(configService.Source, sourceDb, sourceTable, ct);
            var destColumns = await schemaService.GetColumnsAsync(configService.Destination, destinationDb, destinationTable, ct);
            var selectedMappings = mappings.Where(m => m.Include && !string.IsNullOrWhiteSpace(m.DestinationColumn)).ToList();
            if (selectedMappings.Count == 0)
                throw new InvalidOperationException($"No included column mappings for {sourceTable}.");

            var keyColumns = destColumns.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToList();
            var mappedDestColumns = selectedMappings.Select(m => m.DestinationColumn).ToList();

            if (mode is "SkipDuplicates" or "Upsert")
            {
                if (keyColumns.Count == 0)
                    throw new InvalidOperationException($"No primary key found for {destinationTable}. {mode} requires a destination primary key.");

                foreach (var key in keyColumns)
                {
                    if (!mappedDestColumns.Contains(key, StringComparer.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"Primary key column '{key}' must be included in the mapping for {destinationTable}.");
                }
            }
            else if (mode is not ("Append" or "TruncateAndReload"))
            {
                throw new InvalidOperationException($"Unsupported migration mode '{mode}'.");
            }

            var identityCol = destColumns.FirstOrDefault(c => c.IsIdentity)?.Name;
            bool preserveIdentity = identityCol != null &&
                mappedDestColumns.Contains(identityCol, StringComparer.OrdinalIgnoreCase);

            // Pick best source pagination key (single PK or single Identity column)
            var srcPks = srcColumns.Where(c => c.IsPrimaryKey).ToList();
            var keysetCol = srcPks.Count == 1
                ? srcPks[0]
                : srcColumns.FirstOrDefault(c => c.IsIdentity);

            await using var sourceConn = new SqlConnection(configService.Source.ToConnectionString(sourceDb));
            await using var destConn = new SqlConnection(configService.Destination.ToConnectionString(destinationDb));
            await sourceConn.OpenAsync(ct);
            await destConn.OpenAsync(ct);

            var target = $"{Q(destSchema)}.{Q(destName)}";
            const string stageTable = "#MigrationStage";

            // Create #MigrationStage once on destination connection
            var stageColumnDefs = new List<string>();
            foreach (var mappedName in mappedDestColumns)
            {
                var colMeta = destColumns.FirstOrDefault(c => c.Name.Equals(mappedName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"Destination column '{mappedName}' not found on {destinationTable}.");
                stageColumnDefs.Add($"{Q(colMeta.Name)} {colMeta.DataType} NULL");
            }
            await ExecuteAsync(destConn, null, $"CREATE TABLE {stageTable} ({string.Join(", ", stageColumnDefs)});", timeout, ct);

            SqlTransaction? tableTx = null;
            if (!settings.CommitPerChunk)
            {
                tableTx = (SqlTransaction)await destConn.BeginTransactionAsync(ct);
            }

            try
            {
                if (mode == "TruncateAndReload")
                {
                    await ExecuteAsync(destConn, tableTx, $"TRUNCATE TABLE {target};", timeout, ct);
                }

                var sourceColumnsList = selectedMappings
                    .Select(m => m.SourceColumn)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var keysetIncluded = keysetCol != null && sourceColumnsList.Contains(keysetCol.Name, StringComparer.OrdinalIgnoreCase);
                var selectCols = keysetCol != null && !keysetIncluded
                    ? $"{string.Join(", ", sourceColumnsList.Select(Q))}, {Q(keysetCol.Name)} AS [__PaginationKey]"
                    : string.Join(", ", sourceColumnsList.Select(Q));

                var insertColumns = string.Join(", ", mappedDestColumns.Select(Q));
                var sourceValues = string.Join(", ", mappedDestColumns.Select(c => $"s.{Q(c)}"));
                var join = mode is "SkipDuplicates" or "Upsert"
                    ? string.Join(" AND ", keyColumns.Select(k => $"t.{Q(k)} = s.{Q(k)}"))
                    : "";
                var nonKeyColumns = mappedDestColumns
                    .Where(c => !keyColumns.Contains(c, StringComparer.OrdinalIgnoreCase))
                    .ToList();

                object? lastKey = null;
                long offset = 0;
                int chunkIndex = 0;

                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    chunkIndex++;

                    string chunkSql;
                    await using var selectCmd = new SqlCommand { Connection = sourceConn, CommandTimeout = timeout };

                    if (keysetCol != null)
                    {
                        var keyName = Q(keysetCol.Name);
                        if (lastKey == null)
                        {
                            chunkSql = $"SELECT TOP ({chunkSize}) {selectCols} FROM {Q(sourceSchema)}.{Q(sourceName)} ORDER BY {keyName} ASC;";
                        }
                        else
                        {
                            chunkSql = $"SELECT TOP ({chunkSize}) {selectCols} FROM {Q(sourceSchema)}.{Q(sourceName)} WHERE {keyName} > @LastKey ORDER BY {keyName} ASC;";
                            selectCmd.Parameters.AddWithValue("@LastKey", lastKey);
                        }
                    }
                    else
                    {
                        chunkSql = $"SELECT {selectCols} FROM {Q(sourceSchema)}.{Q(sourceName)} ORDER BY (SELECT NULL) OFFSET {offset} ROWS FETCH NEXT {chunkSize} ROWS ONLY;";
                    }

                    selectCmd.CommandText = chunkSql;

                    var dt = new System.Data.DataTable();
                    await using (var reader = await selectCmd.ExecuteReaderAsync(ct))
                    {
                        dt.Load(reader);
                    }

                    if (dt.Rows.Count == 0) break;

                    if (keysetCol != null)
                    {
                        var keyColName = keysetIncluded ? keysetCol.Name : "__PaginationKey";
                        lastKey = dt.Rows[^1][keyColName];
                    }
                    else
                    {
                        offset += dt.Rows.Count;
                    }

                    result.Read += dt.Rows.Count;
                    result.ChunksProcessed++;

                    var chunkTx = tableTx ?? (SqlTransaction)await destConn.BeginTransactionAsync(ct);
                    try
                    {
                        await ExecuteAsync(destConn, chunkTx, $"TRUNCATE TABLE {stageTable};", timeout, ct);

                        var bulkOptions = SqlBulkCopyOptions.TableLock |
                            (preserveIdentity ? SqlBulkCopyOptions.KeepIdentity : SqlBulkCopyOptions.Default);

                        using (var bulkCopy = new SqlBulkCopy(destConn, bulkOptions, chunkTx)
                        {
                            DestinationTableName = stageTable,
                            BatchSize = chunkSize,
                            BulkCopyTimeout = timeout
                        })
                        {
                            foreach (var mapping in selectedMappings)
                                bulkCopy.ColumnMappings.Add(mapping.SourceColumn, mapping.DestinationColumn);

                            await bulkCopy.WriteToServerAsync(dt, ct);
                        }

                        if (mode is "TruncateAndReload" or "Append")
                        {
                            string insertSql = $"INSERT INTO {target} ({insertColumns}) SELECT {sourceValues} FROM {stageTable} s;";
                            result.Inserted += await ExecuteWithIdentityInsertAsync(destConn, chunkTx, target, insertSql, preserveIdentity, timeout, ct);
                        }
                        else if (mode == "SkipDuplicates")
                        {
                            string sql = $"INSERT INTO {target} ({insertColumns}) SELECT {sourceValues} FROM {stageTable} s WHERE NOT EXISTS (SELECT 1 FROM {target} t WHERE {join});";
                            result.Inserted += await ExecuteWithIdentityInsertAsync(destConn, chunkTx, target, sql, preserveIdentity, timeout, ct);
                        }
                        else if (mode == "Upsert")
                        {
                            if (nonKeyColumns.Count > 0)
                            {
                                var setClause = string.Join(", ", nonKeyColumns.Select(c => $"t.{Q(c)} = s.{Q(c)}"));
                                var srcCmp = string.Join(", ", nonKeyColumns.Select(c => $"s.{Q(c)}"));
                                var tgtCmp = string.Join(", ", nonKeyColumns.Select(c => $"t.{Q(c)}"));

                                string updateSql =
                                    $"UPDATE t SET {setClause} FROM {target} t " +
                                    $"INNER JOIN {stageTable} s ON {join} " +
                                    $"WHERE EXISTS (SELECT {srcCmp} EXCEPT SELECT {tgtCmp});";

                                result.Updated += await ExecuteAsync(destConn, chunkTx, updateSql, timeout, ct);
                            }

                            string insertSql = $"INSERT INTO {target} ({insertColumns}) SELECT {sourceValues} FROM {stageTable} s WHERE NOT EXISTS (SELECT 1 FROM {target} t WHERE {join});";
                            result.Inserted += await ExecuteWithIdentityInsertAsync(destConn, chunkTx, target, insertSql, preserveIdentity, timeout, ct);
                        }

                        if (tableTx == null)
                        {
                            await chunkTx.CommitAsync(ct);
                        }

                        logger.Log("INFO", $"[{sourceTable}] Chunk {chunkIndex}: {dt.Rows.Count:N0} rows processed (Total Read={result.Read:N0}, Inserted={result.Inserted:N0}, Updated={result.Updated:N0})");
                    }
                    catch
                    {
                        if (tableTx == null) await chunkTx.RollbackAsync(CancellationToken.None);
                        throw;
                    }

                    if (dt.Rows.Count < chunkSize) break;
                }

                if (mode == "SkipDuplicates")
                {
                    result.Skipped = result.Read - result.Inserted;
                }

                if (tableTx != null)
                {
                    await tableTx.CommitAsync(ct);
                }

                result.Success = true;
                logger.Log("INFO", $"[{sourceTable} -> {destinationTable}] Completed in {sw.ElapsedMilliseconds}ms. Read={result.Read:N0}, Inserted={result.Inserted:N0}, Updated={result.Updated:N0}, Skipped={result.Skipped:N0}");
            }
            catch
            {
                if (tableTx != null) await tableTx.RollbackAsync(CancellationToken.None);
                throw;
            }
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Error = ex.Message;
            logger.Log("ERROR", $"[{sourceTable} -> {destinationTable}] Failed: {ex.Message}");
        }
        finally
        {
            sw.Stop();
            result.DurationMs = sw.ElapsedMilliseconds;
        }

        return result;
    }

    private static async Task<int> ExecuteAsync(SqlConnection conn, SqlTransaction? tx, string sql, int timeout, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(sql, conn, tx) { CommandTimeout = timeout };
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<int> ExecuteWithIdentityInsertAsync(
        SqlConnection conn, SqlTransaction? tx, string target, string sql, bool preserveIdentity, int timeout, CancellationToken ct)
    {
        if (!preserveIdentity)
            return await ExecuteAsync(conn, tx, sql, timeout, ct);

        await ExecuteAsync(conn, tx, $"SET IDENTITY_INSERT {target} ON;", timeout, ct);
        try
        {
            return await ExecuteAsync(conn, tx, sql, timeout, ct);
        }
        finally
        {
            await ExecuteAsync(conn, tx, $"SET IDENTITY_INSERT {target} OFF;", timeout, CancellationToken.None);
        }
    }

    private static string Q(string identifier) => "[" + identifier.Replace("]", "]]") + "]";
}
