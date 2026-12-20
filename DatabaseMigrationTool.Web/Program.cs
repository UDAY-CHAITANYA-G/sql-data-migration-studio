using System.Text.Json;
using DatabaseMigrationTool.Models;
using DatabaseMigrationTool.Web.Services;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:5055");

builder.Services.AddSingleton<ConnectionConfigService>();
builder.Services.AddSingleton<EngineConfigService>();
builder.Services.AddSingleton<MigrationLogger>();
builder.Services.AddSingleton<DbHealthMonitorService>();
builder.Services.AddSingleton<AuditHistoryService>();
builder.Services.AddSingleton<SchemaService>();
builder.Services.AddSingleton<WebMigrationService>();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

string GetMappingFolder() => Path.Combine(AppContext.BaseDirectory, "ColumnMapingsjson");

// --- Connection Configuration ---
app.MapGet("/api/config", (ConnectionConfigService config) =>
{
    return Results.Ok(new
    {
        source = new
        {
            server = config.Source.Server,
            integratedSecurity = config.Source.IntegratedSecurity,
            userId = config.Source.UserId,
            hasPassword = !string.IsNullOrEmpty(config.Source.Password),
            trustServerCertificate = config.Source.TrustServerCertificate
        },
        destination = new
        {
            server = config.Destination.Server,
            integratedSecurity = config.Destination.IntegratedSecurity,
            userId = config.Destination.UserId,
            hasPassword = !string.IsNullOrEmpty(config.Destination.Password),
            trustServerCertificate = config.Destination.TrustServerCertificate
        },
        rawJson = config.GetRawConnectionStringsJson()
    });
});

app.MapPost("/api/config/test", async (ConnectionProfileDto dto, ConnectionConfigService config, CancellationToken ct) =>
{
    var profile = new ConnectionProfile
    {
        Server = dto.Server.Trim(),
        IntegratedSecurity = dto.IntegratedSecurity,
        UserId = dto.UserId?.Trim() ?? "",
        Password = string.IsNullOrEmpty(dto.Password)
            ? (dto.Role == "source" ? config.Source.Password : config.Destination.Password)
            : dto.Password,
        TrustServerCertificate = dto.TrustServerCertificate
    };

    var (ok, message) = await config.TestConnectionAsync(profile, ct);
    return ok ? Results.Ok(new { ok, message }) : Results.BadRequest(new { ok, message });
});

app.MapPost("/api/config/update", (UpdateConfigRequest request, ConnectionConfigService config) =>
{
    var src = new ConnectionProfile
    {
        Server = request.Source.Server.Trim(),
        IntegratedSecurity = request.Source.IntegratedSecurity,
        UserId = request.Source.UserId?.Trim() ?? "",
        Password = string.IsNullOrEmpty(request.Source.Password) ? config.Source.Password : request.Source.Password,
        TrustServerCertificate = request.Source.TrustServerCertificate
    };

    var dst = new ConnectionProfile
    {
        Server = request.Destination.Server.Trim(),
        IntegratedSecurity = request.Destination.IntegratedSecurity,
        UserId = request.Destination.UserId?.Trim() ?? "",
        Password = string.IsNullOrEmpty(request.Destination.Password) ? config.Destination.Password : request.Destination.Password,
        TrustServerCertificate = request.Destination.TrustServerCertificate
    };

    config.UpdateProfiles(src, dst, request.PersistToDisk);
    return Results.Ok(new { saved = true, persistedToDisk = request.PersistToDisk, rawJson = config.GetRawConnectionStringsJson() });
});

app.MapPost("/api/config/update-raw", (UpdateRawConfigRequest request, ConnectionConfigService config) =>
{
    try
    {
        config.UpdateFromRawJson(request.RawJson, request.PersistToDisk);
        return Results.Ok(new
        {
            saved = true,
            persistedToDisk = request.PersistToDisk,
            source = new
            {
                server = config.Source.Server,
                integratedSecurity = config.Source.IntegratedSecurity,
                userId = config.Source.UserId,
                hasPassword = !string.IsNullOrEmpty(config.Source.Password),
                trustServerCertificate = config.Source.TrustServerCertificate
            },
            destination = new
            {
                server = config.Destination.Server,
                integratedSecurity = config.Destination.IntegratedSecurity,
                userId = config.Destination.UserId,
                hasPassword = !string.IsNullOrEmpty(config.Destination.Password),
                trustServerCertificate = config.Destination.TrustServerCertificate
            },
            rawJson = config.GetRawConnectionStringsJson()
        });
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

// --- Engine / Performance Configuration ---
app.MapGet("/api/engine-config", (EngineConfigService engineConfig) => Results.Ok(engineConfig.Settings));

app.MapPost("/api/engine-config", (EngineSettings settings, EngineConfigService engineConfig) =>
{
    engineConfig.Update(settings);
    return Results.Ok(engineConfig.Settings);
});

// --- DB Health Monitor ---
app.MapGet("/api/health/db", async (DbHealthMonitorService health, EngineConfigService engineConfig, CancellationToken ct) =>
{
    var snap = await health.CheckDestinationHealthAsync(engineConfig.Settings.MaxParallelWorkers, ct);
    return Results.Ok(snap);
});

// --- Database & Table Discovery ---
app.MapPost("/api/connect", async (ConnectionConfigService config, SchemaService schema, MigrationLogger logger, CancellationToken ct) =>
{
    try
    {
        var sourceDatabases = await schema.GetDatabasesAsync(config.Source, ct);
        var destinationDatabases = await schema.GetDatabasesAsync(config.Destination, ct);
        logger.Log("INFO", $"Connected to servers. Source DBs={sourceDatabases.Count}, Destination DBs={destinationDatabases.Count}");
        return Results.Ok(new { sourceDatabases, destinationDatabases });
    }
    catch (Exception ex)
    {
        logger.Log("ERROR", $"Connection failed: {ex.Message}");
        return Results.Problem(detail: ex.Message, statusCode: 500, title: "Connection failed");
    }
});

app.MapGet("/api/tables/source", async (string database, ConnectionConfigService config, SchemaService schema, CancellationToken ct) =>
{
    try
    {
        var tables = await schema.GetTablesAsync(config.Source, database, ct);
        return Results.Ok(tables);
    }
    catch (Exception ex)
    {
        return Results.Problem(detail: ex.Message, statusCode: 500, title: "Failed to load source tables");
    }
});

app.MapGet("/api/tables/destination", async (string database, ConnectionConfigService config, SchemaService schema, CancellationToken ct) =>
{
    try
    {
        var tables = await schema.GetTablesAsync(config.Destination, database, ct);
        return Results.Ok(tables);
    }
    catch (Exception ex)
    {
        return Results.Problem(detail: ex.Message, statusCode: 500, title: "Failed to load destination tables");
    }
});

app.MapPost("/api/tables/sort-fk", async (SortFkRequest request, ConnectionConfigService config, SchemaService schema, CancellationToken ct) =>
{
    try
    {
        var orderedDest = await schema.SortByForeignKeysAsync(
            config.Destination,
            request.DestinationDb,
            request.Pairs.Select(p => p.DestinationTable),
            ct);

        var orderedPairs = orderedDest
            .SelectMany(d => request.Pairs.Where(p => p.DestinationTable.Equals(d, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        return Results.Ok(new { pairs = orderedPairs });
    }
    catch (Exception ex)
    {
        return Results.Problem(detail: ex.Message, statusCode: 500, title: "Failed to sort by foreign keys");
    }
});

// --- Column Mappings & Saved JSON Profiles ---
app.MapPost("/api/mappings/load", async (LoadMappingsRequest request, ConnectionConfigService config, SchemaService schema, CancellationToken ct) =>
{
    try
    {
        if (string.IsNullOrWhiteSpace(request.SourceDb) || string.IsNullOrWhiteSpace(request.DestinationDb))
            return Results.BadRequest(new { error = "Select both source and destination databases." });

        if (request.Pairs is null || request.Pairs.Count == 0)
            return Results.BadRequest(new { error = "Provide at least one table pair." });

        var mappingFolder = GetMappingFolder();
        var results = new List<object>();
        int restoredCount = 0;

        foreach (var pair in request.Pairs)
        {
            if (string.IsNullOrWhiteSpace(pair.SourceTable) || string.IsNullOrWhiteSpace(pair.DestinationTable))
                continue;

            var sourceColumns = await schema.GetColumnsAsync(config.Source, request.SourceDb, pair.SourceTable, ct);
            var destinationColumns = await schema.GetColumnsAsync(config.Destination, request.DestinationDb, pair.DestinationTable, ct);

            var mappings = new List<ColumnMapping>();
            foreach (var srcCol in sourceColumns)
            {
                var match = destinationColumns.FirstOrDefault(c =>
                    !c.IsReadOnlyTarget &&
                    string.Equals(c.Name, srcCol.Name, StringComparison.OrdinalIgnoreCase));

                mappings.Add(new ColumnMapping
                {
                    SourceColumn = srcCol.Name,
                    DestinationColumn = match?.Name ?? "",
                    Include = match != null
                });
            }

            bool restored = false;
            object? savedProfile = null;
            var pairFileName = $"{pair.SourceTable.Replace(".", "_")}__to__{pair.DestinationTable.Replace(".", "_")}.json";
            var legacyFileName = $"{pair.DestinationTable.Replace(".", "_")}.json";
            string? matchedFilePath = null;
            SavedTablePairDto? savedPair = null;

            if (File.Exists(Path.Combine(mappingFolder, pairFileName)))
                matchedFilePath = Path.Combine(mappingFolder, pairFileName);
            else if (File.Exists(Path.Combine(mappingFolder, legacyFileName)))
                matchedFilePath = Path.Combine(mappingFolder, legacyFileName);
            else if (Directory.Exists(mappingFolder))
            {
                // Also check custom-named JSON files matching SourceTable + DestinationTable
                foreach (var candidate in Directory.GetFiles(mappingFolder, "*.json").OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    try
                    {
                        var txt = await File.ReadAllTextAsync(candidate, ct);
                        var parsed = JsonSerializer.Deserialize<SavedTablePairDto>(txt, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                        if (parsed != null &&
                            string.Equals(parsed.SourceTable, pair.SourceTable, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(parsed.DestinationTable, pair.DestinationTable, StringComparison.OrdinalIgnoreCase))
                        {
                            matchedFilePath = candidate;
                            savedPair = parsed;
                            break;
                        }
                    }
                    catch { /* skip invalid json */ }
                }
            }

            if (matchedFilePath != null)
            {
                if (savedPair == null)
                {
                    var savedJson = await File.ReadAllTextAsync(matchedFilePath, ct);
                    savedPair = JsonSerializer.Deserialize<SavedTablePairDto>(savedJson, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    });
                }

                if (savedPair != null &&
                    string.Equals(savedPair.SourceTable, pair.SourceTable, StringComparison.OrdinalIgnoreCase) &&
                    savedPair.Mappings != null)
                {
                    var savedMappings = new List<ColumnMapping>();
                    foreach (var saved in savedPair.Mappings)
                    {
                        bool srcExists = sourceColumns.Any(c =>
                            string.Equals(c.Name, saved.SourceColumn, StringComparison.OrdinalIgnoreCase));
                        if (!srcExists) continue;

                        var destCol = destinationColumns.FirstOrDefault(c =>
                            string.Equals(c.Name, saved.DestinationColumn, StringComparison.OrdinalIgnoreCase));
                        bool destValid = string.IsNullOrWhiteSpace(saved.DestinationColumn) || (destCol != null && !destCol.IsReadOnlyTarget);

                        savedMappings.Add(new ColumnMapping
                        {
                            SourceColumn = saved.SourceColumn,
                            DestinationColumn = destValid ? saved.DestinationColumn : "",
                            Include = saved.Include && destCol != null && !destCol.IsReadOnlyTarget
                        });
                    }

                    foreach (var srcCol in sourceColumns)
                    {
                        if (!savedMappings.Any(m => string.Equals(m.SourceColumn, srcCol.Name, StringComparison.OrdinalIgnoreCase)))
                        {
                            var match = destinationColumns.FirstOrDefault(c =>
                                !c.IsReadOnlyTarget &&
                                string.Equals(c.Name, srcCol.Name, StringComparison.OrdinalIgnoreCase));

                            savedMappings.Add(new ColumnMapping
                            {
                                SourceColumn = srcCol.Name,
                                DestinationColumn = match?.Name ?? "",
                                Include = match != null
                            });
                        }
                    }

                    var fi = new FileInfo(matchedFilePath);
                    savedProfile = new
                    {
                        exists = true,
                        fileName = fi.Name,
                        modifiedAt = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"),
                        includedCount = savedMappings.Count(m => m.Include && !string.IsNullOrWhiteSpace(m.DestinationColumn)),
                        totalCount = savedMappings.Count,
                        mappings = savedMappings
                    };

                    if (request.ApplySaved)
                    {
                        mappings = savedMappings;
                        restored = true;
                    }
                    restoredCount++;
                }
            }

            var validation = SchemaService.ValidateMappings(
                request.Mode ?? "Append",
                sourceColumns,
                destinationColumns,
                mappings.Select(m => (m.SourceColumn, m.DestinationColumn, m.Include)).ToList());

            results.Add(new
            {
                sourceTable = pair.SourceTable,
                destinationTable = pair.DestinationTable,
                restored,
                savedProfile,
                sourceColumns,
                destinationColumns,
                mappings,
                validation
            });
        }

        return Results.Ok(new { pairs = results, restoredCount });
    }
    catch (Exception ex)
    {
        return Results.Problem(detail: ex.Message, statusCode: 500, title: "Failed to load mappings");
    }
});

app.MapPost("/api/mappings/validate", (ValidateMappingsRequest request) =>
{
    var validation = SchemaService.ValidateMappings(
        request.Mode ?? "Append",
        request.SourceColumns,
        request.DestinationColumns,
        request.Mappings.Select(m => (m.SourceColumn, m.DestinationColumn, m.Include)).ToList());

    return Results.Ok(new { validation });
});

app.MapPost("/api/mappings/save", async (SaveMappingsRequest request, MigrationLogger logger, CancellationToken ct) =>
{
    try
    {
        if (request.Pairs is null || request.Pairs.Count == 0)
            return Results.BadRequest(new { error = "No table mappings to save." });

        var mappingFolder = GetMappingFolder();
        Directory.CreateDirectory(mappingFolder);
        var saveMode = (request.SaveMode ?? "overwrite").ToLowerInvariant();
        var savedFiles = new List<string>();

        foreach (var pair in request.Pairs)
        {
            if (string.IsNullOrWhiteSpace(pair.DestinationTable)) continue;

            string rawName = !string.IsNullOrWhiteSpace(pair.CustomName)
                ? pair.CustomName.Trim()
                : $"{pair.SourceTable.Replace(".", "_")}__to__{pair.DestinationTable.Replace(".", "_")}";

            foreach (var ch in Path.GetInvalidFileNameChars())
                rawName = rawName.Replace(ch, '_');

            var fileName = rawName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? rawName : rawName + ".json";
            var filePath = Path.Combine(mappingFolder, fileName);

            if (saveMode == "new" && File.Exists(filePath))
            {
                return Results.Conflict(new { error = $"Saved JSON '{fileName}' already exists. Please choose a unique name." });
            }

            var configObj = new
            {
                SourceTable = pair.SourceTable,
                DestinationTable = pair.DestinationTable,
                Mappings = pair.Mappings.Select(m => new
                {
                    SourceColumn = m.SourceColumn,
                    DestinationColumn = m.DestinationColumn,
                    Include = m.Include
                }).ToList()
            };

            var json = JsonSerializer.Serialize(configObj, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(filePath, json, ct);
            savedFiles.Add(fileName);
        }

        logger.Log("INFO", $"Saved {savedFiles.Count} mapping profile(s) ({saveMode}) to {mappingFolder}");
        return Results.Ok(new { folder = mappingFolder, count = savedFiles.Count, files = savedFiles });
    }
    catch (Exception ex)
    {
        return Results.Problem(detail: ex.Message, statusCode: 500, title: "Failed to save mappings");
    }
});

app.MapGet("/api/mappings/saved", async (CancellationToken ct) =>
{
    var mappingFolder = GetMappingFolder();
    if (!Directory.Exists(mappingFolder)) return Results.Ok(Array.Empty<object>());

    var files = Directory.GetFiles(mappingFolder, "*.json")
        .Select(f => new FileInfo(f))
        .OrderByDescending(f => f.LastWriteTimeUtc)
        .ToList();

    var list = new List<object>();
    foreach (var f in files)
    {
        try
        {
            var text = await File.ReadAllTextAsync(f.FullName, ct);
            var parsed = JsonSerializer.Deserialize<SavedTablePairDto>(text, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            list.Add(new
            {
                fileName = f.Name,
                sourceTable = parsed?.SourceTable ?? "",
                destinationTable = parsed?.DestinationTable ?? "",
                totalColumns = parsed?.Mappings?.Count ?? 0,
                includedColumns = parsed?.Mappings?.Count(m => m.Include) ?? 0,
                modifiedAt = f.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss")
            });
        }
        catch
        {
            list.Add(new { fileName = f.Name, sourceTable = "(invalid)", destinationTable = "", totalColumns = 0, includedColumns = 0, modifiedAt = f.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss") });
        }
    }

    return Results.Ok(list);
});

app.MapGet("/api/mappings/saved/content", async (string fileName, CancellationToken ct) =>
{
    var safeName = Path.GetFileName(fileName);
    var fullPath = Path.Combine(GetMappingFolder(), safeName);
    if (!File.Exists(fullPath)) return Results.NotFound(new { error = "Mapping file not found." });
    var raw = await File.ReadAllTextAsync(fullPath, ct);
    var parsed = JsonSerializer.Deserialize<SavedTablePairDto>(raw, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    return Results.Ok(new { fileName = safeName, rawJson = raw, parsed });
});

app.MapDelete("/api/mappings/saved", (string fileName) =>
{
    var safeName = Path.GetFileName(fileName);
    var fullPath = Path.Combine(GetMappingFolder(), safeName);
    if (!File.Exists(fullPath)) return Results.NotFound(new { error = "Mapping file not found." });
    File.Delete(fullPath);
    return Results.Ok(new { deleted = safeName });
});

// --- Process Logs & Audit History ---
app.MapGet("/api/logs/live", (int? count, MigrationLogger logger) => Results.Ok(logger.GetRecentLogs(count ?? 200)));
app.MapGet("/api/logs/files", (MigrationLogger logger) => Results.Ok(logger.GetLogFiles()));
app.MapGet("/api/logs/file", (string name, MigrationLogger logger) =>
{
    var content = logger.ReadLogFile(name);
    return content is null ? Results.NotFound(new { error = "Log file not found." }) : Results.Ok(new { name, content });
});

app.MapGet("/api/audit-history", (AuditHistoryService audit) => Results.Ok(audit.GetSummaries()));
app.MapGet("/api/audit-history/{jobId}", (string jobId, AuditHistoryService audit) =>
{
    var rec = audit.GetById(jobId);
    return rec is null ? Results.NotFound(new { error = "Audit record not found." }) : Results.Ok(rec);
});

// --- Migration Job Execution (Chunked + Adaptive Parallelism) ---
app.MapPost("/api/transfer/start", (TransferRequest request, WebMigrationService migration) =>
{
    if (string.IsNullOrWhiteSpace(request.SourceDb) || string.IsNullOrWhiteSpace(request.DestinationDb))
        return Results.BadRequest(new { error = "Select both source and destination databases." });

    if (request.Pairs is null || request.Pairs.Count == 0)
        return Results.BadRequest(new { error = "No table pairs provided." });

    try
    {
        var jobPairs = request.Pairs.Select(p => new MigrationJobPairInput
        {
            SourceTable = p.SourceTable,
            DestinationTable = p.DestinationTable,
            Mappings = p.Mappings
        }).ToList();

        var jobId = migration.StartMigrationJob(
            request.SourceDb,
            request.DestinationDb,
            request.Mode,
            request.SortByForeignKeys,
            jobPairs);

        return Results.Ok(new { jobId });
    }
    catch (InvalidOperationException ex)
    {
        return Results.Conflict(new { error = ex.Message });
    }
});

app.MapGet("/api/transfer/status", (WebMigrationService migration) => Results.Ok(migration.GetJobStatus()));
app.MapPost("/api/transfer/cancel", (WebMigrationService migration) => Results.Ok(new { cancelled = migration.CancelCurrentJob() }));

if (!args.Contains("--no-browser", StringComparer.OrdinalIgnoreCase))
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "http://localhost:5055",
                UseShellExecute = true
            });
        }
        catch { /* ignore if headless */ }
    });
}

app.Run();

record ConnectionProfileDto(string Role, string Server, bool IntegratedSecurity, string? UserId, string? Password, bool TrustServerCertificate);
record UpdateConfigRequest(ConnectionProfileDto Source, ConnectionProfileDto Destination, bool PersistToDisk);
record UpdateRawConfigRequest(string RawJson, bool PersistToDisk);
record TablePairDto(string SourceTable, string DestinationTable);
record SortFkRequest(string DestinationDb, List<TablePairDto> Pairs);
record LoadMappingsRequest(string SourceDb, string DestinationDb, string? Mode, List<TablePairDto> Pairs, bool ApplySaved = false);
record ValidateMappingsRequest(string? Mode, List<DetailedColumnInfo> SourceColumns, List<DetailedColumnInfo> DestinationColumns, List<ColumnMapping> Mappings);
record SaveTablePairDto(string SourceTable, string DestinationTable, List<ColumnMapping> Mappings, string? CustomName = null);
record SaveMappingsRequest(List<SaveTablePairDto> Pairs, string? SaveMode = "overwrite");
record TransferRequest(string SourceDb, string DestinationDb, string Mode, bool SortByForeignKeys, List<SaveTablePairDto> Pairs);

sealed class SavedTablePairDto
{
    public string SourceTable { get; set; } = "";
    public string? DestinationTable { get; set; }
    public List<ColumnMapping> Mappings { get; set; } = [];
}
