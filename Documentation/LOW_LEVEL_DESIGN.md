# Database Migration Tool — Low-Level Design (LLD)

## 1. Purpose & Architectural Overview

**DatabaseMigrationTool** is a schema-aware SQL Server data migration utility designed to transfer data between heterogeneous or version-upgraded SQL Server databases (such as migrating from legacy ProjectDB instances to ProjectDB 2.0).

It consists of two sibling applications in [DatabaseMigrationTool.sln](../DatabaseMigrationTool.sln):
1. **`DatabaseMigrationTool.Web`** (Primary): An ASP.NET Core (.NET 10) Minimal API backend paired with a zero-dependency HTML/CSS/JS Single Page Application (`wwwroot/`), publishable as a self-contained portable Windows executable (`win-x64`).
2. **`DatabaseMigrationTool`** (Legacy Desktop): A .NET 10 WPF desktop client sharing core models (`Models/`) and configuration (`Configuration/AppConfiguration.cs`).

```mermaid
flowchart TD
    UI["Web UI (wwwroot: index.html, styles.css, app.js)"] -->|"REST JSON (http://localhost:5055)"| API["ASP.NET Core Minimal API (Program.cs)"]
    API --> CFG["ConnectionConfigService & EngineConfigService"]
    API --> SCH["SchemaService (DMVs, FK Waves, Validation)"]
    API --> MIG["WebMigrationService (Chunked Parallel Job Runner)"]
    API --> AUD["AuditHistoryService & MigrationLogger"]
    MIG --> HLT["DbHealthMonitorService (DMV Load Monitor)"]
    MIG -->|"Keyset / OFFSET Chunked Read"| SRC["Source SQL Server (DB1)"]
    MIG -->|"SqlBulkCopy -> #MigrationStage -> Batch Merge"| DST["Destination SQL Server (DB2)"]
    API --> FS["Local Runtime Storage (appsettings.json, migration_settings.json, ColumnMapingsjson/, Logs/, AuditHistory/)"]
```

---

## 2. Repository & Runtime Layout

```text
DatabaseMigrationTool/
├── Configuration/
│   └── AppConfiguration.cs              # Reads ConnectionStrings from appsettings.json
├── Models/
│   ├── ColumnInfo.cs                    # Shared column metadata DTO
│   ├── ColumnMapping.cs                 # SourceColumn, DestinationColumn, Include
│   └── TablePair.cs                     # WPF observable table-pair model
├── Services/
│   └── SqlMigrationService.cs           # Core WPF staged bulk-copy service
├── DatabaseMigrationTool.Web/
│   ├── Services/
│   │   ├── AuditHistoryService.cs       # Persistent run & per-table audit history
│   │   ├── ConnectionConfigService.cs   # Form & Raw JSON connection profile manager
│   │   ├── DbHealthMonitorService.cs    # Destination SQL Server load & blocking monitor
│   │   ├── EngineConfigService.cs       # Chunking & parallelism settings manager
│   │   ├── MigrationLogger.cs           # Thread-safe file logger + in-memory ring buffer
│   │   ├── SchemaService.cs             # Schema discovery, FK wave sort, & validation
│   │   └── WebMigrationService.cs       # Chunked + adaptive parallel migration engine
│   ├── wwwroot/
│   │   ├── index.html                   # 5-tab workspace + 4-step migration UI
│   │   ├── styles.css                   # Light/Dark themes, full-viewport flex layout
│   │   └── app.js                       # Client state, searchable selects, polling, charts
│   ├── DatabaseMigrationTool.Web.csproj
│   └── Program.cs                       # Kestrel host, DI, REST endpoints, auto-browser
├── Documentation/
│   ├── LOW_LEVEL_DESIGN.md              # This Low-Level Design document
│   └── USER_GUIDE.md                    # End-user & operations guide
├── appsettings.json                     # Default SourceConnection & DestinationConnection
├── DatabaseMigrationTool.csproj         # WPF project (excludes Web & publish folders)
├── DatabaseMigrationTool.sln            # Solution (WPF + Web)
├── README.md                            # Quick start & repository overview
└── .gitignore                           # Excludes bin, obj, publish, Logs, AuditHistory, etc.
```

---

## 3. Backend Low-Level Design

### 3.1 `ConnectionConfigService`
- **File:** [ConnectionConfigService.cs](../DatabaseMigrationTool.Web/Services/ConnectionConfigService.cs)
- **Responsibilities:**
  - Parses `SourceConnection` and `DestinationConnection` from `appsettings.json` into `ConnectionProfile` objects (`Server`, `IntegratedSecurity`, `UserId`, `Password`, `TrustServerCertificate`).
  - `ToConnectionString(database?)` dynamically constructs a `SqlConnectionStringBuilder` with `ConnectTimeout = 15` and `ApplicationName = "DatabaseMigrationTool.Web"`.
  - `UpdateProfiles(src, dst, persistToDisk)` updates in-memory profiles and optionally writes `ConnectionStrings` back to `appsettings.json`.
  - `UpdateFromRawJson(rawJson, persistToDisk)` parses either `{ "ConnectionStrings": { ... } }` or a flat `{ "SourceConnection": ..., "DestinationConnection": ... }` JSON object.
  - `TestConnectionAsync(profile)` opens a connection to `master` and executes `SELECT @@SERVERNAME, @@VERSION;`.

### 3.2 `EngineConfigService`
- **File:** [EngineConfigService.cs](../DatabaseMigrationTool.Web/Services/EngineConfigService.cs)
- **Settings Model (`EngineSettings`):**
  - `ChunkSize` (int, clamped `1,000`–`250,000`, default `25,000`)
  - `MaxParallelWorkers` (int, clamped `1`–`16`, default `4`)
  - `AdaptiveParallelism` (bool, default `true`)
  - `CommitPerChunk` (bool, default `true`)
  - `CommandTimeoutSeconds` (int, `>= 0`, default `0` = unlimited)
  - `HealthPollIntervalMs` (int, clamped `1,000`–`30,000`, default `3,000`)
- Persists settings as formatted JSON to `migration_settings.json` in `AppContext.BaseDirectory`.

### 3.3 `SchemaService`
- **File:** [SchemaService.cs](../DatabaseMigrationTool.Web/Services/SchemaService.cs)
- **Database & Table Discovery:**
  - `GetDatabasesAsync`: Queries `sys.databases WHERE state_desc = 'ONLINE' AND database_id > 4`.
  - `GetTablesAsync`: Queries `sys.tables`, `sys.schemas`, and `sys.dm_db_partition_stats` (excluding `is_ms_shipped = 0` and temporal history tables `temporal_type <> 1`). Returns `Schema`, `Name`, `FullName`, `RowCount`, and `IsTemporal` (`temporal_type = 2`).
- **Column Discovery (`GetColumnsAsync`):**
  - Queries `sys.columns`, `sys.tables`, `sys.schemas`, `sys.types`, and PK index membership (`sys.indexes WHERE is_primary_key = 1`).
  - Captures `Name`, formatted `DataType` (including `MAX`, `precision/scale`), `BaseType`, `IsNullable`, `IsIdentity`, `IsComputed`, `IsGeneratedAlways` (temporal `GENERATED ALWAYS AS ROW START/END`), `HasDefault`, and `IsPrimaryKey`.
  - `IsReadOnlyTarget` is `true` for computed, `generated_always_type > 0`, `timestamp`, or `rowversion` columns.
- **Foreign Key Dependency Ordering:**
  - `SortByForeignKeysAsync`: Topological DFS sort over `sys.foreign_keys` (parent before child).
  - `GetForeignKeyWavesAsync`: Groups tables into parallel execution waves (Wave 0 = tables with no queued parents; Wave `k` = tables whose queued parents are all in earlier waves; cyclic dependencies fall back to a final sequential wave).
- **Mapping Validation (`ValidateMappings`):**
  - **Errors:** No included columns; missing destination column on included row; duplicate destination column mapped; missing PK or unmapped PK for `SkipDuplicates`/`Upsert`; mapping a `IsReadOnlyTarget` destination column.
  - **Warnings:** Unmapped `NOT NULL` destination column without `DEFAULT`; duplicate source column mapped to multiple destinations; `BaseType` mismatch between source and destination.

### 3.4 `DbHealthMonitorService`
- **File:** [DbHealthMonitorService.cs](../DatabaseMigrationTool.Web/Services/DbHealthMonitorService.cs)
- Queries Destination `master` DMVs with a 5-second timeout:
  - `ActiveRequests`: `sys.dm_exec_requests` (`session_id > 50`, `running`/`runnable`/`suspended`)
  - `RunnableTasks`: `SUM(runnable_tasks_count)` from `sys.dm_os_schedulers` (`VISIBLE ONLINE`)
  - `BlockedSessions`: `sys.dm_exec_requests` (`blocking_session_id <> 0`)
- **Load Classification & Throttling:**
  - `High` (`BlockedSessions > 0 || RunnableTasks >= 8 || ActiveRequests >= 20`) → `RecommendedWorkers = 1`
  - `Moderate` (`RunnableTasks >= 3 || ActiveRequests >= 8`) → `RecommendedWorkers = max(1, maxWorkers / 2)`
  - `Low` → `RecommendedWorkers = maxWorkers`

### 3.5 `WebMigrationService` (Chunked & Adaptive Parallel Engine)
- **File:** [WebMigrationService.cs](../DatabaseMigrationTool.Web/Services/WebMigrationService.cs)
- **Job Orchestration (`StartMigrationJob` / `RunJobAsync`):**
  - Enforces single active job at a time (`409 Conflict` if already running), creates a `CancellationTokenSource`, opens a new run log via `MigrationLogger`, and records initial state in `AuditHistoryService`.
  - Groups tables into FK waves (when `sortByForeignKeys` is `true`).
  - Within each wave, dequeues tables up to `allowedWorkers` (dynamically adjusted by `DbHealthMonitorService` when `AdaptiveParallelism` is enabled) and tracks `ActiveWorkers`, `ActiveTableNames`, and `CompletedTables`.
- **Table Transfer (`TransferTableAsync`):**
  1. Validates included mappings, PKs (for `SkipDuplicates`/`Upsert`), and detects destination `IDENTITY` column (`preserveIdentity`).
  2. Creates `#MigrationStage` **from mapped destination columns only** (`CREATE TABLE #MigrationStage (...)`), allowing unmapped destination columns with `DEFAULT` constraints (`RowId`, `CreatedOn`, `IsActive`, etc.) to populate automatically on `INSERT`.
  3. **Source Pagination Strategy:**
     - If the source table has a single-column PK or single Identity column: uses **Keyset Pagination** (`SELECT TOP (@ChunkSize) ... WHERE [Key] > @LastKey ORDER BY [Key] ASC`).
     - Otherwise: uses `ORDER BY (SELECT NULL) OFFSET @Offset ROWS FETCH NEXT @ChunkSize ROWS ONLY`.
     - Source `SELECT` column list is deduplicated (`Distinct(OrdinalIgnoreCase)`) so mapping one source column to multiple destination columns works cleanly.
  4. **Per-Chunk Execution:**
     - `TRUNCATE TABLE #MigrationStage` → `SqlBulkCopy` (`KeepIdentity` if `preserveIdentity`) → execute mode SQL:
       - `Append` / `TruncateAndReload`: `INSERT INTO target (...) SELECT ... FROM #MigrationStage` (`TRUNCATE TABLE` executed once before chunk loop for `TruncateAndReload`).
       - `SkipDuplicates`: `INSERT ... WHERE NOT EXISTS (SELECT 1 FROM target t WHERE <PK join>)`.
       - `Upsert`: `UPDATE t SET ... FROM target t INNER JOIN #MigrationStage s ON <PK join> WHERE EXISTS (SELECT <non-keys> EXCEPT SELECT <non-keys>)`, followed by `INSERT ... WHERE NOT EXISTS`.
     - Wraps `INSERT` statements with `SET IDENTITY_INSERT <target> ON/OFF` when `preserveIdentity` is `true`.
     - Commits per chunk when `CommitPerChunk` is `true`, or holds a single table transaction when `false`.

### 3.6 `MigrationLogger` & `AuditHistoryService`
- **`MigrationLogger`** ([MigrationLogger.cs](../DatabaseMigrationTool.Web/Services/MigrationLogger.cs)): Thread-safe file logger writing `Logs/migration_<yyyyMMdd_HHmmss>.log` and maintaining a 500-entry `ConcurrentQueue<LogEntry>` ring buffer for live UI viewing.
- **`AuditHistoryService`** ([AuditHistoryService.cs](../DatabaseMigrationTool.Web/Services/AuditHistoryService.cs)): Persists up to 200 `AuditRunRecord` entries (run status, timestamps, total duration, server/DB metadata, mode, totals, and per-table `WebTransferResult` list) in `AuditHistory/audit_history.json`.

---

## 4. REST API Contract (`Program.cs`)

| Method | Endpoint | Purpose |
|---|---|---|
| `GET` | `/api/config` | Returns Source/Destination connection metadata (passwords masked) and `rawJson` |
| `POST` | `/api/config/test` | Tests connectivity for a `ConnectionProfileDto` against `master` |
| `POST` | `/api/config/update` | Updates Source/Destination profiles (optional `persistToDisk`) |
| `POST` | `/api/config/update-raw` | Parses and applies raw `ConnectionStrings` JSON |
| `GET` / `POST` | `/api/engine-config` | Reads or updates `EngineSettings` in `migration_settings.json` |
| `GET` | `/api/health/db` | Queries Destination DMVs and returns `DbHealthSnapshot` |
| `POST` | `/api/connect` | Lists `ONLINE` user databases on Source and Destination |
| `GET` | `/api/tables/source` | Lists Source tables (`Schema`, `Name`, `FullName`, `RowCount`, `IsTemporal`) |
| `GET` | `/api/tables/destination` | Lists Destination tables |
| `POST` | `/api/tables/sort-fk` | Returns table pairs sorted topologically by Destination FKs |
| `POST` | `/api/mappings/load` | Loads column schemas, auto-maps, detects saved JSON profiles (`savedProfile`), and validates |
| `POST` | `/api/mappings/validate` | Re-validates a table's mappings for a given mode |
| `POST` | `/api/mappings/save` | Saves mappings (`saveMode: "overwrite" \| "new"`; returns `409` on duplicate filename in `"new"` mode) |
| `GET` | `/api/mappings/saved` | Lists all `.json` profiles in `ColumnMapingsjson/` |
| `GET` | `/api/mappings/saved/content` | Returns raw JSON and parsed mappings for `fileName` |
| `DELETE` | `/api/mappings/saved` | Deletes a saved JSON profile by `fileName` |
| `GET` | `/api/logs/live` | Returns recent in-memory log entries |
| `GET` | `/api/logs/files` | Lists `.log` files in `Logs/` |
| `GET` | `/api/logs/file` | Reads a specific `.log` file |
| `GET` | `/api/audit-history` | Lists audit run summaries |
| `GET` | `/api/audit-history/{jobId}` | Returns full audit record including per-table results |
| `POST` | `/api/transfer/start` | Starts an asynchronous migration job (`409` if one is running) |
| `GET` | `/api/transfer/status` | Polls live `MigrationJobStatus` |
| `POST` | `/api/transfer/cancel` | Requests cancellation of the active job |

---

## 5. Frontend Low-Level Design (`wwwroot/`)

- **Layout & Theme (`styles.css`):** Full-viewport flex layout (`100vh`) preventing outer window scrollbars; CSS custom properties supporting **Light** and **Dark** (`[data-theme="dark"]` with `color-scheme: dark`) persisted in `localStorage` (`dmt_theme`).
- **Auto-Reconnect (`app.js`):** Persists `dmt_connected`, `dmt_src_db`, and `dmt_dst_db` in `localStorage` to automatically reconnect and restore database selections on browser refresh.
- **Custom Searchable Select (`enhanceSelect`):** Replaces native `<select>` elements for databases, auth modes, and columns with a searchable dropdown showing inline metadata pills on the trigger and schema details (`dataType • PK • ID • NULL/NOT NULL • DEF`) in the open menu.
- **4-Step Migration Flow:**
  1. **Step 1 — Select & Pair Tables:** Enforces strict `1 ↔ 1` manual pairing (`getPendingSelections`), locks queued tables (`Queued` badge + disabled checkbox) until removed or cleared, supports drag-and-drop & numeric position editing, FK sorting, and an extra-large **Unpaired Tables** modal.
  2. **Step 2 — Map Columns:** Loads schemas in batches of 10 with a non-blocking top progress banner and cancel support; provides per-column header search (`Search Source col...`, `Search Dest col...`), status filters (`All`, `Mapped`, `Unmapped`, `Issues`), saved JSON suggestion banner, and Update-vs-New (unique name) save modal.
  3. **Step 3 — Run Migration:** Displays live DB health, mode cards (`Append`, `Skip Duplicates`, `Upsert`, `Truncate & Reload`), validation-gated start button, job polling (`1500ms`), and post-completion lock + **Retry Failed Tables**.
  4. **Step 4 — Overview Dashboard:** Automatically opens upon job completion with KPI cards, Table & Row throughput bars, filterable per-table results, and quick links to **Retry Failed**, **View Run Log**, **Audit History**, and **New Migration**.

---

## 6. Packaging & Portability

`DatabaseMigrationTool.Web` is published as a self-contained `win-x64` deployment (`dotnet publish -c Release -r win-x64 --self-contained true -o publish/win-x64`). The output folder contains `DatabaseMigrationTool.Web.exe`, `wwwroot/`, `appsettings.json`, and the .NET 10 runtime—requiring zero pre-installed SDKs on target Windows environments. On launch, `Program.cs` opens `http://localhost:5055` in the default browser unless `--no-browser` is passed.
