# WinUpkeep

WinUpkeep is a Windows 11 desktop utility that manages Windows Package Manager (`winget`) and global `npm` updates alongside `npx` cache cleanup.

## Why I Built This

Keeping a Windows 11 machine tidy usually means jumping between `winget upgrade` and `npm outdated -g`, clicking through repeated UAC prompts for individual installers, and letting old `npx` caches pile up on disk.

WinUpkeep handles all three in one app:
- Lists pending `winget` and global `npm` updates together, flags `npm` major upgrades (`Major` badge), calls out self-updating `winget` apps with inline advice, and dims ignored items.
- Keeps the main UI running as a standard user; elevated `winget` installs run in an on-demand background worker over an authenticated duplex Windows Named Pipe so UAC only prompts once per batch.
- Scans `npx` caches read-only, uses atomic folder renames to detect open file locks before pruning stale directories, and cleans up partial deletions left by prior crashes.

### Scope Boundaries
- **Supported**: Windows 11 (64-bit), Windows Package Manager (`winget.exe` v1.30+, inbox with App Installer), global `npm`, and `npx` cache directories.
- **Out of Scope**: Third-party package managers (`scoop`, `choco`, `cargo`, `pip`), Windows OS debloating or privacy tweaks, and registry modification scripts.

## Quick Start

### Prerequisites
- Windows 11 (64-bit)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (`net10.0-windows`)
- Windows Package Manager (`winget.exe` v1.30+, inbox with App Installer)
- [Node.js](https://nodejs.org/) v22+ LTS with `npm`

### Build

```powershell
git clone https://github.com/afif25fradana/WinUpkeep.git
cd WinUpkeep
dotnet build WinUpkeep.slnx
```

### Test

```powershell
dotnet test WinUpkeep.slnx --logger "console;verbosity=normal"
```

### Run

Launch the desktop UI as a standard user:

```powershell
dotnet run --project src/WinUpkeep/WinUpkeep.csproj
```

## Solution Structure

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

## License

Licensed under the [MIT License](LICENSE).
