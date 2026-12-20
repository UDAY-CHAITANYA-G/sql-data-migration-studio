# SQL Data Migration Studio

A dual-interface (**WPF Desktop** + **ASP.NET Core Web**) application for inspecting SQL Server schemas, mapping source-to-destination tables and columns, performing foreign-key–ordered data transfers, viewing live logs, monitoring database health, and tracking migration audit history.

---

## Table of Contents

- [Overview](#overview)
- [Repository Structure](#repository-structure)
- [Prerequisites](#prerequisites)
- [Quick Start](#quick-start)
  - [Run the Web Application](#run-the-web-application)
  - [Run the WPF Desktop Application](#run-the-wpf-desktop-application)
- [Core Capabilities](#core-capabilities)
- [Web API Reference](#web-api-reference)
- [Configuration](#configuration)
- [Architecture](#architecture)
- [Documentation](#documentation)
- [Troubleshooting](#troubleshooting)

---

## Overview

Moving data between SQL Server databases with evolving schemas often breaks foreign keys, column mappings, and repeatability. SQL Data Migration Studio solves this with:

- **Interactive Schema Discovery** for both source and destination databases.
- **Reusable Column & Table Mappings** (load, validate, save, reload, delete).
- **FK-Aware Topological Sorting** so parent tables load before dependent child tables.
- **Live Transfer Execution** with real-time progress status, cancellation, and streaming logs.
- **Audit History & Diagnostics** including per-job audit records and a built-in SQL Server health check endpoint.

---

## Repository Structure

```text
sql-data-migration-studio/
├── README.md
├── .gitignore
├── appsettings.example.json                     # Sample connection string config
├── DatabaseMigrationTool.sln                    # Visual Studio solution
├── DatabaseMigrationTool.csproj                 # WPF desktop project
├── App.xaml / App.xaml.cs                       # WPF entry point
├── MainWindow.xaml / MainWindow.xaml.cs         # Desktop UI & workflow orchestration
├── Configuration/
│   └── AppConfiguration.cs                      # Connection string & app settings loader
├── Models/
│   ├── ColumnInfo.cs                            # Column metadata model
│   ├── ColumnMapping.cs                         # Source-to-destination column mapping
│   └── TablePair.cs                             # Table pair & mapping state
├── Services/
│   └── SqlMigrationService.cs                   # Core SQL bulk/ordered migration service
├── DatabaseMigrationTool.Web/
│   ├── Program.cs                               # ASP.NET Core minimal API host
│   ├── DatabaseMigrationTool.Web.csproj
│   ├── Services/                                # Web config, transfer, audit & health services
│   │   ├── ConnectionConfigService.cs
│   │   ├── DbHealthMonitorService.cs
│   │   └── ...
│   └── wwwroot/                                 # Static web UI assets
└── Documentation/
    ├── LOW_LEVEL_DESIGN.md                      # Detailed architecture & design
    └── USER_GUIDE.md                            # End-user walkthrough
```

---

## Prerequisites

- **.NET SDK** (matching the target framework in `.csproj`; Windows Desktop workload required for WPF)
- **SQL Server** instance(s) reachable from your machine (Windows Auth or SQL Auth)
- **Visual Studio 2022+** *(optional, recommended for editing WPF XAML)*

---

## Quick Start

### Run the Web Application

```powershell
# 1. Copy example config (or configure via the UI)
Copy-Item appsettings.example.json appsettings.json

# 2. Launch the web server
dotnet run --project DatabaseMigrationTool.Web
```

Open the local URL printed by Kestrel in your browser.

### Run the WPF Desktop Application

Open `DatabaseMigrationTool.sln` in Visual Studio and press **F5**, or run on Windows:

```powershell
dotnet run --project DatabaseMigrationTool.csproj
```

---

## Core Capabilities

1. **Connection Management:** Configure source and destination SQL Server connections via UI or raw connection strings, with built-in connectivity testing.
2. **Schema & FK Discovery:** Enumerate source/destination tables and automatically sort transfer order using foreign-key dependency graphs.
3. **Mapping Management:** Load schema pairs, validate type/nullability compatibility, and persist named mapping profiles for reuse.
4. **Controlled Transfers:** Start, monitor, and cancel transfers with configurable engine options.
5. **Observability:** Stream live transfer logs, inspect archived log files, review per-job audit history, and check database health via `/api/health/db`.

---

## Web API Reference

| Method | Endpoint | Purpose |
| :--- | :--- | :--- |
| `GET` | `/api/config` | Retrieve masked connection configuration |
| `POST` | `/api/config/test` | Test source/destination SQL connectivity |
| `POST` | `/api/config/update` | Update structured connection settings |
| `POST` | `/api/config/update-raw` | Update using raw connection strings |
| `GET` / `POST` | `/api/engine-config` | Read or update migration engine settings |
| `GET` | `/api/health/db` | Run SQL Server health diagnostics |
| `POST` | `/api/connect` | Establish active source/destination metadata connection |
| `GET` | `/api/tables/source` | List tables in the source database |
| `GET` | `/api/tables/destination` | List tables in the destination database |
| `POST` | `/api/tables/sort-fk` | Sort selected tables in FK-safe insertion order |
| `POST` | `/api/mappings/load` | Auto-load column mappings for selected table pairs |
| `POST` | `/api/mappings/validate` | Validate mappings before executing transfer |
| `POST` | `/api/mappings/save` | Save a reusable mapping profile |
| `GET` | `/api/mappings/saved` | List saved mapping profiles |
| `GET` | `/api/mappings/saved/content` | Read a saved mapping profile |
| `DELETE` | `/api/mappings/saved` | Delete a saved mapping profile |
| `POST` | `/api/transfer/start` | Start a data transfer job |
| `GET` | `/api/transfer/status` | Poll active/recent transfer progress |
| `POST` | `/api/transfer/cancel` | Cancel the running transfer job |
| `GET` | `/api/logs/live` | Stream recent live log entries |
| `GET` | `/api/logs/files` | List historical log files |
| `GET` | `/api/logs/file` | Download/view a specific log file |
| `GET` | `/api/audit-history` | List completed/failed migration jobs |
| `GET` | `/api/audit-history/{jobId}` | Fetch detailed audit record for a single job |

---

## Configuration

Use [appsettings.example.json](appsettings.example.json) as a template:

```json
{
  "ConnectionStrings": {
    "SourceConnection": "Server=localhost;Database=SourceDB;Integrated Security=True;TrustServerCertificate=True;",
    "DestinationConnection": "Server=localhost;Database=TargetDB;Integrated Security=True;TrustServerCertificate=True;"
  }
}
```

- Passwords entered via the Web UI are never returned in plaintext (`hasPassword` boolean flags are exposed instead).
- Never commit real credentials to `appsettings.json`.

---

## Architecture

```mermaid
flowchart TB
    WPF["WPF Desktop UI (MainWindow)"] --> Core["SqlMigrationService"]
    WebUI["Browser UI (wwwroot/)"] --> API["ASP.NET Core API (Program.cs)"]
    API --> Core
    API --> Health["DbHealthMonitorService"]
    Core --> Src[("Source SQL Server")]
    Core --> Dst[("Destination SQL Server")]
    Health --> Src
    Health --> Dst
```

---

## Documentation

- [Documentation/LOW_LEVEL_DESIGN.md](Documentation/LOW_LEVEL_DESIGN.md) — Internal architecture, data models, and transfer mechanics.
- [Documentation/USER_GUIDE.md](Documentation/USER_GUIDE.md) — Step-by-step usage walkthrough.

---

## Troubleshooting

- **TLS/certificate error connecting to SQL Server:** Ensure `TrustServerCertificate=True;` is included in dev/internal connection strings.
- **WPF build fails on Linux/macOS:** WPF targets Windows; build/run `DatabaseMigrationTool.Web` on cross-platform hosts.
- **FK constraint violation on insert:** Run `/api/tables/sort-fk` and validate mappings before starting the transfer.
