# Changelog

Versions follow [Semantic Versioning](https://semver.org).

## 1.0.0 — NEURA Initial Build

Rebranded and customized from ITACHI 0.9.0 (MIT).

- **Identity & Executables:** Renamed outputs to `NeuraCore.exe`, `NeuraSpatial.exe`, `NeuraSettings.exe`, `neura-cli.exe`, `Neura.exe` (legacy V1), and `NEURA-Setup-1.0.0.exe`.
- **Visual Theme:** Applied obsidian black (`#08080A`) and dark-red (`#E11D2E`) palette across the D3D11 spatial overlay (`Fx.hlsl`), WPF settings (`Kit.cs`), phone PWA (`cloud/app/app.css`), and multi-resolution icon (`assets/neura.ico`, `cloud/app/icon.svg`).
- **Original Shader Geometry:** Removed non-MIT `marks`/`wheel` eye patterns from `Fx.hlsl`; NEURA now renders the MIT-licensed 12-node neural `lattice` core unconditionally.
- **Runtime Isolation & Security:** Switched named pipe (`neura-core`), mutexes, marker file (`neura.root`), DB (`neura.db`), DPAPI salt (`neura.v1`), and E2EE key prefix (`neura/v1/`, synced across C# and `cloud/app/box.js`) while preserving Guardian risk tiers, taint tracking, single-use approvals, SSRF protection, and the append-only hash-chained ledger.
- **Browser Extension & Phonemes:** Updated extension export format (`neura: 1`, backward-compatible with legacy `itachi: 1` imports) and added English/Hindi pronunciations for NEURA in `Phonemes.cs`.
