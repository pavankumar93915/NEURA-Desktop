<div align="center">

# NEURA — AI Desktop Agent

**An obsidian-black & dark-red personal AI desktop agent for Windows 10/11**

![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-08080a)
![.NET 10](https://img.shields.io/badge/.NET-10-e11d2e)
![Licence: MIT](https://img.shields.io/badge/licence-MIT-blue)

</div>

NEURA is a rebranded, black-and-crimson customized build derived from **ITACHI 0.9.0** (MIT). It plans your day, remembers facts with SQLite FTS5, talks and listens in English/Hindi/Hinglish, controls Windows apps safely through Guardian permissions, and runs cloud or local AI models.

## Executables

| Program | Project | Purpose |
|---|---|---|
| `NeuraSpatial.exe` | `src/Itachi.Spatial` | D3D11/D2D1/HLSL spatial overlay & neural core |
| `NeuraCore.exe` | `src/Itachi.Service` | Headless AI brain, voice, memory, Guardian & connectors |
| `NeuraSettings.exe` | `src/Itachi.Control` | WPF settings & pairing control panel |
| `neura-cli.exe` | `src/Itachi.Cli` | Command-line client & MCP server |
| `NEURA-Setup-1.0.0.exe` | `src/Itachi.Setup/Setup.cs` | Single-file Windows installer & uninstaller |

## Build on Windows (PowerShell)

```powershell
# 1. Download small required ONNX voice models (~20 MB)
& "$env:ProgramFiles\Git\bin\bash.exe" scripts/get-models.sh small

# 2. Build all apps
foreach ($p in 'Itachi.Shell','Itachi.Service','Itachi.Cli','Itachi.Control') {
    dotnet build "src\$p" -c Release -o dist\app
}
dotnet build "src\Itachi.Spatial" -c Release -o dist\v2

# 3. Run unit tests
dotnet test tests\Itachi.Tests\Itachi.Tests.csproj --nologo

# 4. Launch NEURA
Start-Process .\dist\v2\NeuraSpatial.exe
```

## Create Installer

```powershell
.\scripts\package.ps1
Get-FileHash .\dist\release\NEURA-Setup-1.0.0.exe -Algorithm SHA256
```

## Hotkeys

| Shortcut | Action |
|---|---|
| `Ctrl+Alt+V` | Talk / stop talking |
| `Ctrl+Alt+Space` (`Ctrl+Alt+I` fallback) | Type a command |
| `Ctrl+Alt+H` | Show / hide cockpit |
| `Ctrl+Alt+X` | Dismiss & stop speaking |
| `Ctrl+Alt+Y` / `N` | Approve / decline action |
| `Ctrl+Alt+End` | Emergency stop (until `resume`) |

## License & Attribution

Code and NEURA visual assets (`assets/neura.ico`, `cloud/app/icon.svg`, `src/Itachi.Spatial/Fx.hlsl`) are licensed under the MIT License. Derived from [ITACHI 0.9.0](https://github.com/techgptoffical/ITACHI). Non-MIT eye patterns (`marks`/`wheel`) were removed; see [NOTICE.md](NOTICE.md).
