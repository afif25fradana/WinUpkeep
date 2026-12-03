# WinUpkeep

WinUpkeep is a Windows 11 desktop utility that manages Windows Package Manager (`winget`) and global `npm` updates alongside `npx` cache cleanup.

## Preview

### Updates & Log Drawer
![WinUpkeep Updates view with expanded log drawer](assets/preview-updates.png)

### npx Cache
![WinUpkeep npx Cache view](assets/preview-npx-cache.png)

## Why I Built This

Keeping a Windows 11 machine tidy usually means jumping between `winget upgrade` and `npm outdated -g`, clicking through repeated UAC prompts for individual installers, and letting old `npx` caches pile up on disk.

WinUpkeep handles all three in one app:
- Lists pending `winget` and global `npm` updates together, flags `npm` major upgrades (`Major` badge), calls out self-updating `winget` apps with inline advice, and dims ignored items.
- Runs the main UI as a standard user and delegates elevated `winget` installs to an on-demand background worker over an authenticated duplex Windows Named Pipe, so UAC only prompts once per batch.
- Scans `npx` caches read-only, uses atomic folder renames to detect open file locks before removing stale directories, and cleans up leftover partial deletions from prior crashes.

### Scope Boundaries
- **Supported**: Windows 11 (64-bit), Windows Package Manager (`winget.exe` v1.30+, inbox with App Installer), global `npm`, and `npx` cache directories.
- **Out of Scope**: Third-party package managers (`scoop`, `choco`, `cargo`, `pip`), Windows OS debloating or privacy tweaks, and registry modification scripts.

## Quick Start

### Download (Portable)

Download `WinUpkeep-<version>-win-x64-portable.zip` and `SHA256SUMS.txt` from [GitHub Releases](https://github.com/afif25fradana/WinUpkeep/releases/latest).

The portable archive is **self-contained** (extracts `WinUpkeep.exe` and `LICENSE`) and does not require the .NET 10 SDK or runtime. Requirements:
- Windows 11 (64-bit)
- Windows Package Manager (`winget.exe` v1.30+, inbox with App Installer)
- Optional: [Node.js](https://nodejs.org/) v22+ LTS with `npm` (for global `npm` updates and `npx` cache cleanup)

#### Verify Checksum

`SHA256SUMS.txt` uses the `<lowercase-sha256>  <filename>` format. Run this in the folder where you saved both files (works in Windows PowerShell 5.1 and PowerShell 7+):

```powershell
$archive = 'WinUpkeep-<version>-win-x64-portable.zip'
$actual = "$((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant())  $archive"
$expected = (Get-Content -LiteralPath 'SHA256SUMS.txt' -Raw).Trim()
if ($actual -ceq $expected) { 'Checksum verified' } else { throw "Checksum mismatch: $actual" }
```

Extract the ZIP and run `WinUpkeep.exe`.

#### Unsigned Binary / SmartScreen

Release binaries are not Authenticode-signed. On first launch, Microsoft Defender SmartScreen may show **"Windows protected your PC"**. After verifying `SHA256SUMS.txt`, select **More info** -> **Run anyway**.

### Build from Source

#### Prerequisites
- Windows 11 (64-bit)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (`net10.0-windows`)
- Windows Package Manager (`winget.exe` v1.30+, inbox with App Installer)
- Optional: [Node.js](https://nodejs.org/) v22+ LTS with `npm` (for runtime `npm`/`npx` support)

#### Build

```powershell
git clone https://github.com/afif25fradana/WinUpkeep.git
cd WinUpkeep
dotnet build WinUpkeep.slnx
```

#### Test

```powershell
dotnet test WinUpkeep.slnx --logger "console;verbosity=normal"
```

#### Run

Launch the desktop UI as a standard user:

```powershell
dotnet run --project src/WinUpkeep/WinUpkeep.csproj
```

## Solution Structure

```
WinUpkeep.slnx
├── .github/workflows/
│   ├── ci.yml                              # Release build, NuGet audit & Cobertura coverage CI
│   └── release.yml                         # Self-contained win-x64 zip, SHA256SUMS.txt & draft release
├── assets/                                 # App icons & README preview screenshots
│   ├── preview-updates.png                 # Updates tab & expanded Log Drawer screenshot
│   ├── preview-npx-cache.png               # npx Cache tab screenshot
│   ├── winupkeep_icon.svg                  # Vector app icon
│   └── winupkeep_icon_small.svg            # Small vector icon
├── src/
│   └── WinUpkeep/                          # Desktop app (.NET 10, C# 14, WPF-UI)
│       ├── WinUpkeep.csproj                # Project metadata, WPF & CommunityToolkit.Mvvm config
│       ├── Program.cs                      # [STAThread] Main (headless worker & GUI)
│       ├── App.xaml[.cs]                   # DI startup composition root & crash log
│       ├── app.manifest                    # asInvoker & longPathAware declaration
│       ├── Assets/
│       │   └── winupkeep.ico               # Embedded Windows application icon
│       ├── Core/
│       │   ├── Interfaces/                 # Service, IPC & dialog contracts
│       │   ├── Models/                     # PackageItem, UpgradeResult, NpxCacheItem & AppSettings
│       │   └── Services/                   # WinGet, npm, npx, NodeCliResolution & ProcessRunner
│       ├── Ipc/                            # Duplex Windows Named Pipe, NDJSON & user SID ACL
│       └── Presentation/
│           ├── Converters/                 # PackageDisplay & InverseBooleanToVisibility converters
│           ├── Services/                   # ContentDialogConfirmationService (IDialogService)
│           ├── ViewModels/                 # MainWindow, UpdatesTab, NpxCacheTab & LogDrawer VMs
│           └── Views/                      # MainWindow (Mica + ContentDialogHost) & tab views
└── tests/
    └── WinUpkeep.Tests/                    # xUnit test suite
        ├── WinUpkeep.Tests.csproj          # xUnit test project configuration
        ├── coverage.runsettings            # Cobertura coverage filter (WinUpkeep assembly)
        ├── AppStartupTests.cs              # Startup tab initialization & cancellation tests
        ├── Fakes/                          # In-memory test doubles & fixtures
        ├── Ipc/                            # ElevatedWorkerHandler, NdjsonPipeChannel & PipeServer tests
        ├── Services/                       # NodeCliResolutionTests.cs, ProcessRunnerTests.cs & parser/service tests
        └── ViewModels/                     # MainWindowViewModelTests.cs, converter & tab VM tests
```

## License

Licensed under the [MIT License](LICENSE).
