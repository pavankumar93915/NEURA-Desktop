# Changelog

Versions follow [Semantic Versioning](https://semver.org).

## 1.2.0 — Productivity & Intelligence Suite

- **Quick Notes & Scratchpad:** Persistent SQLite FTS5 `notes` store with pin/unpin, search, delete with undo, save clipboard to notes (with secret detection), Spatial `NotesPanel`, dock shortcut, and AI/MCP tools (`note_add`, `note_search`, `note_delete`).
- **Habits & Daily Streaks:** Persistent `habits` and `habit_logs` tables computing exact current and longest streaks, EN/HI/Hinglish voice commands, Spatial `HabitsPanel`, dock shortcut, and AI/MCP tools (`habit_list`, `habit_log`).
- **Focus Timer 2.0:** Persistent `focus_sessions` history, `pause focus` / `resume focus` / `focus stats`, daily minutes & streak tracking, live HUD readout inside `NeuraCorePanel`, and `focus_stats` tool.
- **Smart Converter & URL Cleaner:** Instant offline unit (`length`, `weight`, `temperature`, `volume`, `data`, `speed`, `time`) and timezone converter (`"5 pm PST in IST"`, `"time in Tokyo"`), SSRF-safe cached live FX currency converter (`open.er-api.com`), and clipboard URL tracking-parameter stripper (`clean clipboard`).
- **Voice Theme Switcher & 2 New Themes:** Added **Neon Emerald** (`emerald`) and **Electric Cobalt** (`cobalt`) to `Tone.Apply` and `NeuraSettings`, plus instant voice switching (`"switch theme to emerald"`).
- **System Quick-Stats & Expanded Routines:** Instant voice readouts for `battery`, `ram`, `disk`, `uptime`, and local LAN `ip`; added `morning`, `evening` / `wind-down`, `deep`, and `meeting` routines; enriched `DailyReport` with Focus KPIs, Habits, and Pinned Notes.

## 1.1.0 — Core Extras

- Focus/Pomodoro timer, Chat/Memory/Usage panels, 4 obsidian themes, Clipboard AI, Daily Report (Markdown + HTML), voice AI provider switcher, coding/study/focus routines, weather & news briefing, PC health alerts, shockwaves, approval countdown bar, NEURA wake word, and Hinglish improvements.

## 1.0.0 — NEURA Initial Build

Rebranded and customized from ITACHI 0.9.0 (MIT).

- **Identity & Executables:** Renamed outputs to `NeuraCore.exe`, `NeuraSpatial.exe`, `NeuraSettings.exe`, `neura-cli.exe`, `Neura.exe` (legacy V1), and `NEURA-Setup-1.0.0.exe`.
- **Visual Theme:** Applied obsidian black (`#08080A`) and dark-red (`#E11D2E`) palette across the D3D11 spatial overlay (`Fx.hlsl`), WPF settings (`Kit.cs`), phone PWA (`cloud/app/app.css`), and multi-resolution icon (`assets/neura.ico`, `cloud/app/icon.svg`).
- **Original Shader Geometry:** Removed non-MIT `marks`/`wheel` eye patterns from `Fx.hlsl`; NEURA now renders the MIT-licensed 12-node neural `lattice` core unconditionally.
- **Runtime Isolation & Security:** Switched named pipe (`neura-core`), mutexes, marker file (`neura.root`), DB (`neura.db`), DPAPI salt (`neura.v1`), and E2EE key prefix (`neura/v1/`, synced across C# and `cloud/app/box.js`) while preserving Guardian risk tiers, taint tracking, single-use approvals, SSRF protection, and the append-only hash-chained ledger.
- **Browser Extension & Phonemes:** Updated extension export format (`neura: 1`, backward-compatible with legacy `itachi: 1` imports) and added English/Hindi pronunciations for NEURA in `Phonemes.cs`.
