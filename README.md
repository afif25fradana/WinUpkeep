# WinUpkeep

WinUpkeep is an in-development Windows 11 desktop maintenance utility built to consolidate personal package updates and cache cleanup workflows across Windows Package Manager (`winget`), global `npm` packages, and ephemeral `npx` caches into a single desktop interface.

---

## Why I Built This

Keeping a Windows 11 workstation up to date usually means juggling multiple CLI tools (`winget upgrade`, `npm outdated -g`), dealing with repeated UAC prompts on individual installers, and letting forgotten `npx` caches silently consume gigabytes of disk space over time.

WinUpkeep consolidates these workflows:
- **Unified Package Updates**: Reviews pending WinGet and global npm packages in one place, flagging npm major upgrades (`Major` badge), surfacing self-updating WinGet apps with inline advice, and dimming ignored items.
- **Single-UAC Elevation Boundary**: Runs elevated WinGet updates without prompting for administrative consent on every package. An on-demand background worker handles privileged installations over an authenticated duplex Windows Named Pipe while the main desktop UI stays a standard user process.
- **Crash-Resilient npx Cache Pruning**: Scans npx caches read-only and prunes stale directories using atomic folder renaming to safely test for file locks, with automatic cleanup of partial deletions left behind by prior crashes.

### Scope Boundaries
- **Supported**: Windows 11 (64-bit), Windows Package Manager (`winget.exe` v1.30+, inbox with App Installer), global `npm`, and `npx` cache directories.
- **Out of Scope**: Third-party package managers (`scoop`, `choco`, `cargo`, `pip`), Windows OS debloating or privacy tweaks, and registry modification scripts.

---

## Quick Start

### Prerequisites
- **Operating System**: Windows 11 (64-bit)
- **.NET SDK**: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (`net10.0-windows`)
- **Package Manager**: Windows Package Manager (`winget.exe` v1.30+, inbox with App Installer)
- **JavaScript Toolchain**: [Node.js](https://nodejs.org/) (v22+ LTS) with `npm`

### Building from Source

Clone the repository and build the solution:

```powershell
git clone https://github.com/afif25fradana/WinUpkeep.git
cd WinUpkeep
dotnet build WinUpkeep.slnx
```

### Running Tests

Execute the unit and integration test suite:

```powershell
dotnet test WinUpkeep.slnx --logger "console;verbosity=normal"
```

### Running the Application

Launch the desktop UI as a standard user:

```powershell
dotnet run --project src/WinUpkeep/WinUpkeep.csproj
```

---

## Architecture & Layout

### Solution Structure

```
WinUpkeep.slnx
├── src/
│   └── WinUpkeep/              # Desktop app (.NET 10, C# 14, WPF-UI)
│       ├── Program.cs          # [STAThread] Main (headless worker & GUI)
│       ├── App.xaml[.cs]       # Pure DI startup composition root & crash log
│       ├── Presentation/       # ViewModels, services, converters & Fluent 2 views
│       │   ├── Converters/     # Value converters (PackageDisplay, InverseBoolean)
│       │   ├── Services/       # ContentDialogConfirmationService (IDialogService)
│       │   ├── ViewModels/     # Main, Updates, NpxCache & LogDrawer ViewModels
│       │   └── Views/          # MainWindow (Mica + ContentDialogHost) & tab views
│       ├── Core/               # Models, interfaces, and CLI parsers
│       │   ├── Models/         # PackageItem, UpgradeResult, NpxCacheItem, AppSettings
│       │   ├── Interfaces/     # Service & dialog contracts
│       │   └── Services/       # WinGet, npm, npx, settings & ProcessRunner
│       ├── Ipc/                # Duplex Windows Named Pipe & user SID ACL
│       └── app.manifest        # asInvoker & longPathAware declaration
└── tests/
    └── WinUpkeep.Tests/        # xUnit test suite
        ├── AppStartupTests.cs  # Startup tab initialization & cancellation tests
        ├── Fakes/              # In-memory test doubles & fixtures
        ├── Ipc/                # Duplex Named Pipe & UAC abort tests
        ├── Services/           # Table parsing, settings & cache scanner tests
        └── ViewModels/         # Presentation state, converter & command tests
```
