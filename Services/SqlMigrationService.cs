using DatabaseMigrationTool.Configuration;
using DatabaseMigrationTool.Models;
using Microsoft.Data.SqlClient;
using System.Data;

namespace DatabaseMigrationTool.Services;

public sealed class MigrationResult
{
    public long Read { get; set; }
    public long Inserted { get; set; }
    public long Updated { get; set; }
    public long Skipped { get; set; }
}

public sealed class SqlMigrationService
{
    private const int MigrationBatchSize = 10000;
    private readonly AppConfiguration _configuration = new();

    private string GetSourceConnectionString(string database)
    {
        var builder = new SqlConnectionStringBuilder(
            _configuration.SourceConnectionString)
        {
            InitialCatalog = database,
            ConnectTimeout = 15,
            ApplicationName = "DatabaseMigrationTool"
        };

        return builder.ConnectionString;
    }

    private string GetDestinationConnectionString(string database)
    {
        var builder = new SqlConnectionStringBuilder(
            _configuration.DestinationConnectionString)
        {
            InitialCatalog = database,
            ConnectTimeout = 15,
            ApplicationName = "DatabaseMigrationTool"
        };

        return builder.ConnectionString;
    }

    public async Task<List<string>> GetSourceDatabasesAsync()
    {
        await using var connection =
            new SqlConnection(GetSourceConnectionString("master"));

        await connection.OpenAsync();

        await using var command = new SqlCommand(
            "SELECT name FROM sys.databases WHERE state_desc = 'ONLINE' AND database_id > 4 ORDER BY name;",
            connection);

        var list = new List<string>();

        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
            list.Add(reader.GetString(0));

        return list;
    }

    public async Task<List<string>> GetDestinationDatabasesAsync()
    {
        await using var connection =
            new SqlConnection(GetDestinationConnectionString("master"));

        await connection.OpenAsync();

        await using var command = new SqlCommand(
            "SELECT name FROM sys.databases WHERE state_desc = 'ONLINE' AND database_id > 4 ORDER BY name;",
            connection);

        var list = new List<string>();

        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
            list.Add(reader.GetString(0));

        return list;
    }

    public async Task<List<string>> GetSourceTablesAsync(string database)
    {
        return await GetTablesAsync(
            GetSourceConnectionString(database));
    }

    public async Task<List<string>> GetDestinationTablesAsync(string database)
    {
        return await GetTablesAsync(
            GetDestinationConnectionString(database));
    }

    private static async Task<List<string>> GetTablesAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);

        await connection.OpenAsync();

        await using var command = new SqlCommand(
            "SELECT TABLE_SCHEMA + '.' + TABLE_NAME FROM INFORMATION_SCHEMA.TABLES " +
            "WHERE TABLE_TYPE = 'BASE TABLE' ORDER BY TABLE_SCHEMA, TABLE_NAME;",
            connection);

        var list = new List<string>();

        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
            list.Add(reader.GetString(0));

        return list;
    }
    public async Task<List<ColumnInfo>> GetSourceColumnsAsync(
    string database,
    string schemaTable)
    {
        return await GetColumnsAsync(
            GetSourceConnectionString(database),
            schemaTable);
    }

    public async Task<List<ColumnInfo>> GetDestinationColumnsAsync(
        string database,
        string schemaTable)
    {
        return await GetColumnsAsync(
            GetDestinationConnectionString(database),
            schemaTable);
    }

    private static async Task<List<ColumnInfo>> GetColumnsAsync(
        string connectionString,
        string schemaTable)
    {
        var (schema, table) = SplitTable(schemaTable);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        const string sql = @"
    SELECT
        c.name AS ColumnName,
        CASE
            WHEN t.name IN ('varchar', 'char', 'varbinary', 'binary')
                THEN t.name + '(' +
                     CASE WHEN c.max_length = -1
                          THEN 'MAX'
                          ELSE CAST(c.max_length AS VARCHAR(10))
                     END + ')'

            WHEN t.name IN ('nvarchar', 'nchar')
                THEN t.name + '(' +
                     CASE WHEN c.max_length = -1
                          THEN 'MAX'
                          ELSE CAST(c.max_length / 2 AS VARCHAR(10))
                     END + ')'

            WHEN t.name IN ('decimal', 'numeric')
                THEN t.name + '(' +
                     CAST(c.precision AS VARCHAR(10)) + ',' +
                     CAST(c.scale AS VARCHAR(10)) + ')'

            WHEN t.name IN ('datetime2', 'datetimeoffset', 'time')
                THEN t.name + '(' +
                     CAST(c.scale AS VARCHAR(10)) + ')'

            ELSE t.name
        END AS DataType,
        c.is_nullable,
        c.is_identity
    FROM sys.columns c
    INNER JOIN sys.tables tb
        ON c.object_id = tb.object_id
    INNER JOIN sys.schemas s
        ON tb.schema_id = s.schema_id
    INNER JOIN sys.types t
        ON c.user_type_id = t.user_type_id
    WHERE s.name = @schema
      AND tb.name = @table
    ORDER BY c.column_id;";

        await using var command = new SqlCommand(sql, connection);

        command.Parameters.AddWithValue("@schema", schema);
        command.Parameters.AddWithValue("@table", table);

        var columns = new List<ColumnInfo>();

        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            columns.Add(new ColumnInfo
            {
                Name = reader.GetString(0),
                DataType = reader.GetString(1),
                IsNullable = reader.GetBoolean(2),
                IsIdentity = reader.GetBoolean(3)
            });
        }

        return columns;
    }
    public async Task<MigrationResult> TransferAsync(
        string sourceDb, string sourceTable, string destinationDb,
        string destinationTable, List<ColumnMapping> mappings, string mode, List<string> keyColumns)
    {
        var (sourceSchema, sourceName) = SplitTable(sourceTable);
        var (destinationSchema, destinationName) = SplitTable(destinationTable);
        var result = new MigrationResult();

        var sourceConnectionString = GetSourceConnectionString(sourceDb);
        var destinationConnectionString = GetDestinationConnectionString(destinationDb);

        await using var sourceConnection = new SqlConnection(sourceConnectionString);
        await using var destinationConnection = new SqlConnection(destinationConnectionString);
        await sourceConnection.OpenAsync();
        await destinationConnection.OpenAsync();

        await using var transaction = (SqlTransaction)await destinationConnection.BeginTransactionAsync();
        var stageTable = "#MigrationStage";

        try
        {
            var destinationFullName = $"{Q(destinationSchema)}.{Q(destinationName)}";
            var createStageSql = $"SELECT TOP (0) * INTO {stageTable} FROM {destinationFullName};";

            await using (var createStage = new SqlCommand(
                createStageSql,
                destinationConnection,
                transaction))
            {
                await createStage.ExecuteNonQueryAsync();
            }

            // Add a regular column, not an IDENTITY column.
            var addBatchColumnSql =
                $"ALTER TABLE {stageTable} " +
                "ADD [__MigrationBatchRowId] BIGINT NULL;";

            await using (var addBatchColumn = new SqlCommand(
                addBatchColumnSql,
                destinationConnection,
                transaction))
            {
                await addBatchColumn.ExecuteNonQueryAsync();
            }
            var selectedMappings = mappings.Where(m => m.Include).ToList();

            var identityColumn = await GetIdentityColumnAsync(
                destinationConnection,
                transaction,
                destinationSchema,
                destinationName);

            bool preserveIdentity = identityColumn != null &&
                selectedMappings.Any(m =>
                    m.DestinationColumn.Equals(
                        identityColumn,
                        StringComparison.OrdinalIgnoreCase));
            //var selectedMappings = mappings.Where(m => m.Include).ToList();
            var sourceColumnsSql = string.Join(", ", selectedMappings.Select(m => Q(m.SourceColumn)));
            var selectSql = $"SELECT {sourceColumnsSql} FROM {Q(sourceSchema)}.{Q(sourceName)};";

            await using var selectCommand = new SqlCommand(selectSql, sourceConnection);
            await using var reader = await selectCommand.ExecuteReaderAsync();

            using (var bulkCopy = new SqlBulkCopy(destinationConnection, SqlBulkCopyOptions.TableLock | (preserveIdentity ? SqlBulkCopyOptions.KeepIdentity : SqlBulkCopyOptions.Default),transaction)
            {
                DestinationTableName = stageTable,
                BatchSize = MigrationBatchSize,
                BulkCopyTimeout = 0
            })
            {
                foreach (var mapping in selectedMappings)
                    bulkCopy.ColumnMappings.Add(mapping.SourceColumn, mapping.DestinationColumn);

                await bulkCopy.WriteToServerAsync(reader);
            }
            var assignBatchNumbersSql = $@"
                WITH NumberedRows AS
                (
                 SELECT *,
                ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS RowNum
                FROM {stageTable}
                )
                UPDATE NumberedRows
                SET [__MigrationBatchRowId] = RowNum;
                ";

            await using (var assignBatchNumbers = new SqlCommand(
                assignBatchNumbersSql,
                destinationConnection,
                transaction))
            {
                await assignBatchNumbers.ExecuteNonQueryAsync();
            }

            result.Read = await CountRowsAsync(destinationConnection, transaction, stageTable);
            long totalBatches = (long)Math.Ceiling((double)result.Read / MigrationBatchSize);
            long currentBatch = 0;
            var mappedDestinationColumns = selectedMappings.Select(m => m.DestinationColumn).ToList();
            var insertColumns = string.Join(", ", mappedDestinationColumns.Select(Q));
            var sourceValues = string.Join(", ", mappedDestinationColumns.Select(c => $"s.{Q(c)}"));
            var target = destinationFullName;


            if (mode == "TruncateAndReload")
            {
                // Truncate only once before processing batches.
                await ExecuteAsync(
                    destinationConnection,
                    transaction,
                    $"TRUNCATE TABLE {target};");
            }
            else if (mode != "Append" &&
                     mode != "SkipDuplicates" &&
                     mode != "Upsert")
            {
                throw new InvalidOperationException("Unsupported migration mode.");
            }

            // Validate keys once before processing batches.
            if (mode == "SkipDuplicates" || mode == "Upsert")
            {
                ValidateKeys(keyColumns, mappedDestinationColumns);
            }

            var join = mode == "SkipDuplicates" || mode == "Upsert"
                ? string.Join(" AND ", keyColumns.Select(k => $"t.{Q(k)} = s.{Q(k)}"))
                : "";

            var nonKeyColumns = mappedDestinationColumns
                .Where(c => !keyColumns.Contains(
                    c,
                    StringComparer.OrdinalIgnoreCase))
                .ToList();

            // Process one batch at a time.
            for (currentBatch = 0; currentBatch < totalBatches; currentBatch++)
            {
                long batchStart =
                    (currentBatch * MigrationBatchSize) + 1;

                long batchEnd = Math.Min(
                    (currentBatch + 1) * MigrationBatchSize,
                    result.Read);

                string batchFilter =
                    $"s.[__MigrationBatchRowId] BETWEEN {batchStart} AND {batchEnd}";

                if (mode == "TruncateAndReload" || mode == "Append")
                {
                    string insertSql =
                        $"INSERT INTO {target} ({insertColumns}) " +
                        $"SELECT {sourceValues} FROM {stageTable} s " +
                        $"WHERE {batchFilter};";

                    result.Inserted += await ExecuteWithIdentityInsertAsync(
                        destinationConnection,
                        transaction,
                        target,
                        insertSql,
                        preserveIdentity);
                }
                else if (mode == "SkipDuplicates")
                {
                    string sql =
                        $"INSERT INTO {target} ({insertColumns}) " +
                        $"SELECT {sourceValues} FROM {stageTable} s " +
                        $"WHERE {batchFilter} " +
                        $"AND NOT EXISTS (" +
                        $"SELECT 1 FROM {target} t WHERE {join});";

                    result.Inserted += await ExecuteWithIdentityInsertAsync(
                        destinationConnection,
                        transaction,
                        target,
                        sql,
                        preserveIdentity);
                }
                else if (mode == "Upsert")
                {
                    if (nonKeyColumns.Count > 0)
                    {
                        var set = string.Join(", ",
                            nonKeyColumns.Select(c => $"t.{Q(c)} = s.{Q(c)}"));

                        var sourceCompare = string.Join(", ",
                            nonKeyColumns.Select(c => $"s.{Q(c)}"));

                        var targetCompare = string.Join(", ",
                            nonKeyColumns.Select(c => $"t.{Q(c)}"));

                        string updateSql =
                            $"UPDATE t SET {set} " +
                            $"FROM {target} t " +
                            $"INNER JOIN {stageTable} s ON {join} " +
                            $"WHERE {batchFilter} " +
                            $"AND EXISTS (" +
                            $"SELECT {sourceCompare} " +
                            $"EXCEPT " +
                            $"SELECT {targetCompare});";

                        result.Updated += await ExecuteAsync(
                            destinationConnection,
                            transaction,
                            updateSql);
                    }

                    string insertSql =
                        $"INSERT INTO {target} ({insertColumns}) " +
                        $"SELECT {sourceValues} FROM {stageTable} s " +
                        $"WHERE {batchFilter} " +
                        $"AND NOT EXISTS (" +
                        $"SELECT 1 FROM {target} t WHERE {join});";

                    result.Inserted += await ExecuteWithIdentityInsertAsync(
                        destinationConnection,
                        transaction,
                        target,
                        insertSql,
                        preserveIdentity);
                }
            }

            // Calculate skipped rows after all batches finish.
            if (mode == "SkipDuplicates")
            {
                result.Skipped = result.Read - result.Inserted;
            }

            await transaction.CommitAsync();
            return result;
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task<List<string>> GetPrimaryKeyColumnsAsync(
        string database,
        string schemaTable)
    {
        var (schema, table) = SplitTable(schemaTable);

        await using var connection = new SqlConnection(GetDestinationConnectionString(database));

        await connection.OpenAsync();

        const string sql = @"
        SELECT c.name
        FROM sys.indexes i
        INNER JOIN sys.index_columns ic
            ON i.object_id = ic.object_id
            AND i.index_id = ic.index_id
        INNER JOIN sys.columns c
            ON ic.object_id = c.object_id
            AND ic.column_id = c.column_id
        INNER JOIN sys.tables t
            ON i.object_id = t.object_id
        INNER JOIN sys.schemas s
            ON t.schema_id = s.schema_id
        WHERE i.is_primary_key = 1
          AND s.name = @schema
          AND t.name = @table
        ORDER BY ic.key_ordinal;";

        await using var command = new SqlCommand(sql, connection);

        command.Parameters.AddWithValue("@schema", schema);
        command.Parameters.AddWithValue("@table", table);

        var columns = new List<string>();

        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            columns.Add(reader.GetString(0));
        }

        return columns;
    }

    private static async Task<int> ExecuteAsync(SqlConnection connection, SqlTransaction transaction, string sql)
    {
        await using var command = new SqlCommand(sql, connection, transaction) { CommandTimeout = 0 };
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> CountRowsAsync(SqlConnection connection, SqlTransaction transaction, string table)
    {
        await using var command = new SqlCommand($"SELECT COUNT_BIG(*) FROM {table};", connection, transaction);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static void ValidateKeys(List<string> keys, List<string> mappedColumns)
    {
        if (keys.Count == 0) throw new InvalidOperationException("At least one key column is required.");
        foreach (var key in keys)
        {
            if (!mappedColumns.Contains(key, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Key column '{key}' must be included in the column mapping.");
        }
    }

    private static (string Schema, string Table) SplitTable(string value)
    {
        var parts = value.Split('.', 2);
        if (parts.Length != 2 || parts.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException($"Invalid table name '{value}'. Expected schema.table.");
        return (parts[0], parts[1]);
    }

    private static string Q(string identifier) => "[" + identifier.Replace("]", "]]") + "]";
    private static async Task<string?> GetIdentityColumnAsync(
    SqlConnection connection,
    SqlTransaction transaction,
    string schema,
    string table)
    {
        const string sql = @"
        SELECT c.name
        FROM sys.identity_columns ic
        INNER JOIN sys.columns c
            ON ic.object_id = c.object_id
            AND ic.column_id = c.column_id
        WHERE ic.object_id =
            OBJECT_ID(QUOTENAME(@schema) + '.' + QUOTENAME(@table));";

        await using var command =
            new SqlCommand(sql, connection, transaction);

        command.Parameters.AddWithValue("@schema", schema);
        command.Parameters.AddWithValue("@table", table);

        return await command.ExecuteScalarAsync() as string;
    }
    private static async Task<int> ExecuteWithIdentityInsertAsync(
    SqlConnection connection,
    SqlTransaction transaction,
    string target,
    string sql,
    bool preserveIdentity)
    {
        if (!preserveIdentity)
            return await ExecuteAsync(connection, transaction, sql);

        await ExecuteAsync(
            connection,
            transaction,
            $"SET IDENTITY_INSERT {target} ON;");

        try
        {
            return await ExecuteAsync(connection, transaction, sql);
        }
        finally
        {
            await ExecuteAsync(
                connection,
                transaction,
                $"SET IDENTITY_INSERT {target} OFF;");
        }
    }
}
