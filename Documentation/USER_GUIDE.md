# Database Migration Tool — User & Operations Guide

A schema-aware SQL Server data migration platform built for high-volume, multi-table transfers with interactive column mapping, pre-flight validation, chunked streaming, and adaptive database-load parallelism.

---

## 1. Key Capabilities

- **Dual Connection Configuration:** Configure Source (DB1) and Destination (DB2) servers using either a guided **Form** or **Raw JSON** (`ConnectionStrings` format), with live connection testing and optional persistence to `appsettings.json`.
- **Flexible Table Pairing:** Browse all user tables with live row counts and `[Temporal]` indicators. Pair tables automatically by `schema.table` name or manually 1:1, inspect unpaired tables, and reorder using drag-and-drop, direct position numbers, or automatic **Foreign Key (FK) dependency sorting**.
- **Intelligent Column Mapping & Validation:** Auto-maps matching columns, displays inline schema metadata (`DataType`, `PK`, `ID`, `NULL`/`NOT NULL`, `DEF`), validates type/key/read-only compatibility in real time, and supports saving/updating reusable JSON mapping profiles.
- **High-Volume Chunked Engine:** Streams large tables (hundreds of thousands to millions of rows) in configurable chunks using keyset pagination (or `OFFSET/FETCH` fallback) with optional per-chunk commits to protect `tempdb` and transaction logs.
- **Adaptive Parallelism & DB Health Monitoring:** Groups tables into FK dependency waves and dynamically scales concurrent worker threads based on live SQL Server load (`sys.dm_exec_requests`, `sys.dm_os_schedulers`, blocking sessions).
- **Full Auditability:** Tracks every run in persistent **Audit History** (with per-table timings and row counts) and writes detailed execution logs to **Logs** (viewable live and downloadable).

---

## 2. Workspace Overview

The top navigation bar provides five workspaces plus a **Light / Dark theme toggle** (Sun/Moon icon) and a live **Connection Status** indicator:

| Section | Purpose |
|---|---|
| **Migration** | 3-step guided workflow: **1. Select & Pair Tables** → **2. Map Columns** → **3. Run Migration** |
| **Configurations** | Manage Source/Destination server connections and Chunking/Parallelism engine settings |
| **Saved JSON** | Inspect saved column mapping profiles in **Form** or **Raw JSON** view, or delete unused profiles |
| **Audit History** | Review past migration runs, total elapsed duration, row counts, and per-table results |
| **Logs** | View real-time process logs and inspect or download historical `.log` files |

---

## 3. Step-by-Step Workflow

### Step 0: Configure Connections & Engine Settings (**Configurations** Tab)

1. Open **Configurations** in the top navigation bar.
2. Under **Server Connections**, choose **Form** or **Raw JSON**:
   - **Form Mode:** Enter the Source and Destination server/instance names, choose **Windows Authentication** or **SQL Server Authentication** (with User ID and Password), and click **Test Source** / **Test Destination** to verify connectivity.
   - **Raw JSON Mode:** Paste or edit a standard `ConnectionStrings` JSON block:
     ```json
     {
       "ConnectionStrings": {
         "SourceConnection": "Server=<SourceServer>;Integrated Security=True;TrustServerCertificate=True;",
         "DestinationConnection": "Server=<DestinationServer>;Integrated Security=False;User ID=<Username>;Password=<Password>;TrustServerCertificate=True;"
       }
     }
     ```
3. Check **Save to appsettings.json** if you want the configuration persisted on disk, then click **Apply & Connect**.
   > **Security Best Practice:** Avoid committing production credentials to source control. Use dedicated least-privilege migration accounts (read-only on Source; read/write/DDL-temp-table permissions on Destination).

4. Under **Engine, Chunking & Parallelism**, tune performance settings for your workload and click **Save Engine Settings**:
   - **Chunk Size:** Number of rows processed per batch (recommended: `25,000`–`50,000` for large tables).
   - **Max Parallel Workers:** Maximum number of tables migrated concurrently within an FK wave (`1`–`16`).
   - **Adaptive Parallelism:** Automatically throttles workers down when Destination CPU/runnable tasks or blocking rise, and scales back up when load is `Low`.
   - **Commit Per Chunk:** Commits each chunk independently to prevent transaction log exhaustion on very large tables. Uncheck only if you require all-or-nothing rollback per table.
   - **Command Timeout:** Query/bulk-copy timeout in seconds (`0` = unlimited).

---

### Step 1: Select & Pair Tables (**Migration → Step 1**)

1. Select the **Source Database (DB1)** and **Destination Database (DB2)** using the searchable database dropdowns.
2. **Pair Tables** using either method:
   - **Auto-Match by Name:** Automatically pairs tables that share the same `schema.table` name. If you have checked specific unpaired source tables, it matches only those; otherwise it matches all unpaired tables.
   - **Manual 1:1 Pairing:** Check **1 unpaired table** in **Source Tables** and **1 unpaired table** in **Destination Tables** (manual pairing is strictly `1 ↔ 1` to avoid ambiguity), then click **+ Pair 1:1 (1 ↔ 1)**.
3. **Queue Locking & Unpairing:**
   - Tables added to the **Migration Queue** display a **Queued** badge and remain checked and locked so the same table cannot be accidentally paired twice.
   - Click `×` on a queue item to remove it, or **Clear Queue** to reset all pairs and unlock checkboxes.
4. **Inspect Unpaired Tables:** Click **Unpaired (X src / Y dst)** to open a full-screen side-by-side comparison of tables that exist only in Source or only in Destination.
5. **Reorder Execution Queue:**
   - **Drag & Drop** any row using the `⋮⋮` handle,
   - **Type a position number** in the row's order box and press `Enter`,
   - Use `↑` / `↓` buttons, or
   - Click **Sort by FK Order** to automatically order parent tables before child tables.
6. Click **Next: Map Columns →**.

---

### Step 2: Map & Validate Columns (**Migration → Step 2**)

1. Schemas load in batches with a non-blocking progress banner at the top—you can inspect and edit already-loaded tables on the right while remaining schemas continue loading.
2. Select any table from the left **Tables** sidebar (colored dots indicate validation status: green = ready, amber = warnings, red = errors).
3. **Review & Customize Mappings:**
   - Use **Search Source col...** and **Search Dest col...** inside the column headers, or filter by **All | Mapped | Unmapped | Issues**.
   - Click any column dropdown to search by column name or data type. Inline badges show `DataType`, `PK`, `ID` (Identity), `NULL` / `NOT NULL`, and `DEF` (Default).
   - Map a single source column to multiple destination columns if needed (flagged as `Dup Source` warning for awareness).
   - Read-only target columns (computed, `rowversion`/`timestamp`, or temporal `GENERATED ALWAYS` columns) are disabled automatically.
4. **Saved JSON Profiles:**
   - If a saved JSON profile exists for a table, a banner appears above the grid with **Apply Saved JSON**, **Preview JSON**, and **Dismiss**.
   - Click **Save Profiles (JSON)** to persist your mappings. If profiles already exist, choose **Update Existing Profile(s)** or **Save as New Profile** with a unique name.
5. Resolve any red **Error** items (e.g., duplicate destination columns or missing primary keys for `Upsert` / `Skip Duplicates`), then click **Next: Run Migration →**.

---

### Step 3: Choose Mode, Monitor Health & Execute (**Migration → Step 3**)

1. Review **Destination DB Health & Parallelism** (click **Refresh Health** for an on-demand check of Load Level, Active Requests, Runnable Tasks, and Blocked Sessions).
2. Select a **Migration Mode**:
   - **Append:** Inserts all source rows into destination. Best for empty tables; fails if duplicate primary keys exist.
   - **Skip Duplicates:** Inserts only rows whose primary key does not already exist in destination (requires a destination primary key).
   - **Upsert:** Updates existing rows only when non-key column values have changed (`EXCEPT` comparison), and inserts new rows (requires a destination primary key).
   - **Truncate & Reload:** Truncates the destination table once, then loads all source rows fresh. *(May fail if foreign-key constraints reference the target table.)*
3. Keep **Execute in FK Dependency Waves** checked when migrating related tables so parent tables complete before dependent child tables start.
4. Click **Preview Mappings** to verify column mappings, then click **Start Migration** and confirm.
5. Monitor live progress (active parallel workers, completed tables, chunks, `Read`, `Inserted`, `Updated`, `Skipped`).
   - Click **Cancel Job** at any time to stop cleanly.
   - If any tables fail, click **Retry Failed Tables (N)** to re-run only the failed pairs.
   - Once a run completes with zero failures, **Start Migration** locks to prevent accidental duplicate runs until you change the mode, mappings, or queue.

---

## 4. Operational Best Practices

- **Always Test on Non-Production First:** Validate mappings and migration modes on a staging/backup database before running against production.
- **Large Tables (Lakhs / Millions of Rows):** Enable **Commit Per Chunk** with a `25,000`–`50,000` chunk size and ensure source tables have a single-column Primary Key or Identity column for fast keyset pagination.
- **Temporal Tables:** System-versioned temporal tables are supported—`ValidFrom` / `ValidTo` (`GENERATED ALWAYS`) columns are automatically excluded from direct inserts.
- **Identity Preservation:** When a destination `IDENTITY` column is included in the mapping, the engine automatically enables `KeepIdentity` and `SET IDENTITY_INSERT ... ON/OFF` to preserve relational IDs across tables.
- **Audit & Troubleshooting:** After any run, check **Audit History** for exact per-table durations and **Logs** for chunk-level diagnostics and SQL error messages.
