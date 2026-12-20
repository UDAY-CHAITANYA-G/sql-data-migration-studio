using Microsoft.Data.SqlClient;

namespace DatabaseMigrationTool.Web.Services;

public sealed class TableSummary
{
    public string Schema { get; set; } = "";
    public string Name { get; set; } = "";
    public string FullName => $"{Schema}.{Name}";
    public long RowCount { get; set; }
    public bool IsTemporal { get; set; }
}

public sealed class DetailedColumnInfo
{
    public string Name { get; set; } = "";
    public string DataType { get; set; } = "";
    public string BaseType { get; set; } = "";
    public bool IsNullable { get; set; }
    public bool IsIdentity { get; set; }
    public bool IsComputed { get; set; }
    public bool IsGeneratedAlways { get; set; }
    public bool HasDefault { get; set; }
    public bool IsPrimaryKey { get; set; }

    public bool IsReadOnlyTarget =>
        IsComputed || IsGeneratedAlways || BaseType.Equals("timestamp", StringComparison.OrdinalIgnoreCase) || BaseType.Equals("rowversion", StringComparison.OrdinalIgnoreCase);

    public string DisplayName =>
        $"{Name} ({DataType})" +
        (IsPrimaryKey ? " [PK]" : "") +
        (IsIdentity ? " [ID]" : "") +
        (IsNullable ? " NULL" : " NOT NULL") +
        (HasDefault ? " [DEFAULT]" : "") +
        (IsReadOnlyTarget ? " [AUTO/COMPUTED]" : "");
}

public sealed class MappingValidationIssue
{
    public string Severity { get; set; } = "warning"; // "error" | "warning"
    public string Message { get; set; } = "";
}

public sealed class SchemaService
{
    public async Task<List<string>> GetDatabasesAsync(ConnectionProfile profile, CancellationToken ct = default)
    {
        await using var conn = new SqlConnection(profile.ToConnectionString("master"));
        await conn.OpenAsync(ct);

        await using var cmd = new SqlCommand(
            "SELECT name FROM sys.databases WHERE state_desc = 'ONLINE' AND database_id > 4 ORDER BY name;",
            conn);

        var list = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(reader.GetString(0));
        }
        return list;
    }

    public async Task<List<TableSummary>> GetTablesAsync(ConnectionProfile profile, string database, CancellationToken ct = default)
    {
        await using var conn = new SqlConnection(profile.ToConnectionString(database));
        await conn.OpenAsync(ct);

        const string sql = @"
SELECT
    s.name AS SchemaName,
    t.name AS TableName,
    ISNULL(SUM(CASE WHEN ps.index_id IN (0, 1) THEN ps.row_count ELSE 0 END), 0) AS [RowCount],
    CAST(CASE WHEN t.temporal_type = 2 THEN 1 ELSE 0 END AS BIT) AS IsTemporal
FROM sys.tables t
INNER JOIN sys.schemas s ON t.schema_id = s.schema_id
LEFT JOIN sys.dm_db_partition_stats ps ON t.object_id = ps.object_id
WHERE t.is_ms_shipped = 0
  AND t.temporal_type <> 1 -- Exclude system-versioned history tables
GROUP BY s.name, t.name, t.temporal_type
ORDER BY s.name, t.name;";

        await using var cmd = new SqlCommand(sql, conn);
        var list = new List<TableSummary>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new TableSummary
            {
                Schema = reader.GetString(0),
                Name = reader.GetString(1),
                RowCount = reader.GetInt64(2),
                IsTemporal = reader.GetBoolean(3)
            });
        }
        return list;
    }

    public async Task<List<DetailedColumnInfo>> GetColumnsAsync(
        ConnectionProfile profile,
        string database,
        string schemaTable,
        CancellationToken ct = default)
    {
        var (schema, table) = SplitTable(schemaTable);
        await using var conn = new SqlConnection(profile.ToConnectionString(database));
        await conn.OpenAsync(ct);

        const string sql = @"
SELECT
    c.name AS ColumnName,
    CASE
        WHEN t.name IN ('varchar', 'char', 'varbinary', 'binary')
            THEN t.name + '(' + CASE WHEN c.max_length = -1 THEN 'MAX' ELSE CAST(c.max_length AS VARCHAR(10)) END + ')'
        WHEN t.name IN ('nvarchar', 'nchar')
            THEN t.name + '(' + CASE WHEN c.max_length = -1 THEN 'MAX' ELSE CAST(c.max_length / 2 AS VARCHAR(10)) END + ')'
        WHEN t.name IN ('decimal', 'numeric')
            THEN t.name + '(' + CAST(c.precision AS VARCHAR(10)) + ',' + CAST(c.scale AS VARCHAR(10)) + ')'
        WHEN t.name IN ('datetime2', 'datetimeoffset', 'time')
            THEN t.name + '(' + CAST(c.scale AS VARCHAR(10)) + ')'
        ELSE t.name
    END AS DataType,
    t.name AS BaseType,
    c.is_nullable,
    c.is_identity,
    c.is_computed,
    CAST(CASE WHEN c.generated_always_type > 0 THEN 1 ELSE 0 END AS BIT) AS IsGeneratedAlways,
    CAST(CASE WHEN c.default_object_id > 0 THEN 1 ELSE 0 END AS BIT) AS HasDefault,
    CAST(CASE WHEN pk.column_id IS NOT NULL THEN 1 ELSE 0 END AS BIT) AS IsPrimaryKey
FROM sys.columns c
INNER JOIN sys.tables tb ON c.object_id = tb.object_id
INNER JOIN sys.schemas s ON tb.schema_id = s.schema_id
INNER JOIN sys.types t ON c.user_type_id = t.user_type_id
LEFT JOIN (
    SELECT ic.object_id, ic.column_id
    FROM sys.indexes i
    INNER JOIN sys.index_columns ic ON i.object_id = ic.object_id AND i.index_id = ic.index_id
    WHERE i.is_primary_key = 1
) pk ON pk.object_id = c.object_id AND pk.column_id = c.column_id
WHERE s.name = @schema
  AND tb.name = @table
ORDER BY c.column_id;";

        await using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@schema", schema);
        cmd.Parameters.AddWithValue("@table", table);

        var columns = new List<DetailedColumnInfo>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            columns.Add(new DetailedColumnInfo
            {
                Name = reader.GetString(0),
                DataType = reader.GetString(1),
                BaseType = reader.GetString(2),
                IsNullable = reader.GetBoolean(3),
                IsIdentity = reader.GetBoolean(4),
                IsComputed = reader.GetBoolean(5),
                IsGeneratedAlways = reader.GetBoolean(6),
                HasDefault = reader.GetBoolean(7),
                IsPrimaryKey = reader.GetBoolean(8)
            });
        }
        return columns;
    }

    public async Task<List<string>> SortByForeignKeysAsync(
        ConnectionProfile profile,
        string database,
        IEnumerable<string> destinationTables,
        CancellationToken ct = default)
    {
        var tableList = destinationTables.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var tableSet = new HashSet<string>(tableList, StringComparer.OrdinalIgnoreCase);

        await using var conn = new SqlConnection(profile.ToConnectionString(database));
        await conn.OpenAsync(ct);

        const string sql = @"
SELECT
    cs.name + '.' + ct.name AS ChildTable,
    ps.name + '.' + pt.name AS ParentTable
FROM sys.foreign_keys fk
INNER JOIN sys.tables ct ON fk.parent_object_id = ct.object_id
INNER JOIN sys.schemas cs ON ct.schema_id = cs.schema_id
INNER JOIN sys.tables pt ON fk.referenced_object_id = pt.object_id
INNER JOIN sys.schemas ps ON pt.schema_id = ps.schema_id
WHERE ct.object_id <> pt.object_id;";

        var deps = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tableList) deps[t] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await using var cmd = new SqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var child = reader.GetString(0);
            var parent = reader.GetString(1);
            if (tableSet.Contains(child) && tableSet.Contains(parent))
            {
                deps[child].Add(parent);
            }
        }

        // Kahn's topological sort preserving original order on ties
        var sorted = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(string node)
        {
            if (visited.Contains(node) || visiting.Contains(node)) return;
            visiting.Add(node);
            foreach (var parent in deps[node])
            {
                Visit(parent);
            }
            visiting.Remove(node);
            visited.Add(node);
            sorted.Add(node);
        }

        foreach (var t in tableList) Visit(t);
        return sorted;
    }

    public async Task<List<List<string>>> GetForeignKeyWavesAsync(
        ConnectionProfile profile,
        string database,
        IEnumerable<string> destinationTables,
        CancellationToken ct = default)
    {
        var tableList = destinationTables.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var tableSet = new HashSet<string>(tableList, StringComparer.OrdinalIgnoreCase);

        await using var conn = new SqlConnection(profile.ToConnectionString(database));
        await conn.OpenAsync(ct);

        const string sql = @"
SELECT
    cs.name + '.' + ct.name AS ChildTable,
    ps.name + '.' + pt.name AS ParentTable
FROM sys.foreign_keys fk
INNER JOIN sys.tables ct ON fk.parent_object_id = ct.object_id
INNER JOIN sys.schemas cs ON ct.schema_id = cs.schema_id
INNER JOIN sys.tables pt ON fk.referenced_object_id = pt.object_id
INNER JOIN sys.schemas ps ON pt.schema_id = ps.schema_id
WHERE ct.object_id <> pt.object_id;";

        var deps = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tableList) deps[t] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await using var cmd = new SqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var child = reader.GetString(0);
            var parent = reader.GetString(1);
            if (tableSet.Contains(child) && tableSet.Contains(parent))
                deps[child].Add(parent);
        }

        var waves = new List<List<string>>();
        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var remaining = new List<string>(tableList);

        while (remaining.Count > 0)
        {
            var wave = remaining
                .Where(t => deps[t].All(p => placed.Contains(p)))
                .ToList();

            if (wave.Count == 0)
            {
                // Cycle detected: place remaining in final sequential wave
                waves.Add(new List<string>(remaining));
                break;
            }

            waves.Add(wave);
            foreach (var t in wave)
            {
                placed.Add(t);
                remaining.Remove(t);
            }
        }

        return waves;
    }

    public static List<MappingValidationIssue> ValidateMappings(
        string mode,
        List<DetailedColumnInfo> sourceColumns,
        List<DetailedColumnInfo> destColumns,
        List<(string SourceColumn, string DestinationColumn, bool Include)> mappings)
    {
        var issues = new List<MappingValidationIssue>();
        var included = mappings.Where(m => m.Include).ToList();

        if (included.Count == 0)
        {
            issues.Add(new MappingValidationIssue { Severity = "error", Message = "No columns are included for migration." });
            return issues;
        }

        var missingDest = included.Where(m => string.IsNullOrWhiteSpace(m.DestinationColumn)).ToList();
        if (missingDest.Count > 0)
        {
            issues.Add(new MappingValidationIssue
            {
                Severity = "error",
                Message = $"{missingDest.Count} included column(s) have no destination column selected."
            });
        }

        var mappedDestNames = included
            .Select(m => m.DestinationColumn)
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Check duplicate destination mappings
        var dupDest = included
            .Where(m => !string.IsNullOrWhiteSpace(m.DestinationColumn))
            .GroupBy(m => m.DestinationColumn, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        if (dupDest.Count > 0)
        {
            issues.Add(new MappingValidationIssue
            {
                Severity = "error",
                Message = $"Duplicate destination column mapping(s): {string.Join(", ", dupDest)}"
            });
        }

        // Check duplicate source mappings (allowed, but warn user)
        var dupSrc = included
            .Where(m => !string.IsNullOrWhiteSpace(m.SourceColumn))
            .GroupBy(m => m.SourceColumn, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key} -> ({string.Join(", ", g.Select(x => x.DestinationColumn))})")
            .ToList();
        if (dupSrc.Count > 0)
        {
            issues.Add(new MappingValidationIssue
            {
                Severity = "warning",
                Message = $"Same source column mapped multiple times: {string.Join("; ", dupSrc)}"
            });
        }

        // PK check for SkipDuplicates / Upsert
        var pkCols = destColumns.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToList();
        if (mode is "SkipDuplicates" or "Upsert")
        {
            if (pkCols.Count == 0)
            {
                issues.Add(new MappingValidationIssue
                {
                    Severity = "error",
                    Message = $"Destination table has no primary key; '{mode}' requires a primary key."
                });
            }
            else
            {
                var unmappedPks = pkCols.Where(pk => !mappedDestNames.Contains(pk)).ToList();
                if (unmappedPks.Count > 0)
                {
                    issues.Add(new MappingValidationIssue
                    {
                        Severity = "error",
                        Message = $"Primary key column(s) must be mapped for '{mode}': {string.Join(", ", unmappedPks)}"
                    });
                }
            }
        }

        // Unmapped NOT NULL without DEFAULT (excluding identity/computed/generated-always)
        var unmappedRequired = destColumns
            .Where(c => !c.IsNullable && !c.HasDefault && !c.IsIdentity && !c.IsReadOnlyTarget && !mappedDestNames.Contains(c.Name))
            .Select(c => c.Name)
            .ToList();
        if (unmappedRequired.Count > 0)
        {
            issues.Add(new MappingValidationIssue
            {
                Severity = "warning",
                Message = $"Unmapped NOT NULL destination column(s) without DEFAULT: {string.Join(", ", unmappedRequired)}"
            });
        }

        // Read-only destination columns mapped
        foreach (var m in included)
        {
            var dst = destColumns.FirstOrDefault(c => c.Name.Equals(m.DestinationColumn, StringComparison.OrdinalIgnoreCase));
            var src = sourceColumns.FirstOrDefault(c => c.Name.Equals(m.SourceColumn, StringComparison.OrdinalIgnoreCase));
            if (dst == null) continue;

            if (dst.IsReadOnlyTarget)
            {
                issues.Add(new MappingValidationIssue
                {
                    Severity = "error",
                    Message = $"Destination column '{dst.Name}' is computed/temporal/rowversion and cannot be directly inserted."
                });
            }

            if (src != null && !src.BaseType.Equals(dst.BaseType, StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new MappingValidationIssue
                {
                    Severity = "warning",
                    Message = $"Type difference: '{src.Name}' ({src.DataType}) -> '{dst.Name}' ({dst.DataType})."
                });
            }
        }

        return issues;
    }

    public static (string Schema, string Table) SplitTable(string value)
    {
        var parts = value.Split('.', 2);
        if (parts.Length != 2 || parts.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException($"Invalid table name '{value}'. Expected schema.table.");
        return (parts[0], parts[1]);
    }
}
