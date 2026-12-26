# ClearDrive

Free your C: drive — with every category explained. No AI, no guesswork, no snake oil.

Born from a real cleanup that took a 118 GB drive from **3.01 GB free to 27.1+ GB free**:
duplicate game instances, downloaded-but-uninstalled updates, a 1.97 GB driver staging
duplicate, quarantined trojans, dev caches, browser caches in a second family profile,
old app versions, updater leftovers — plus everything else that commonly bloats Windows.

## The idea

Most cleaners either delete blindly or scare you. ClearDrive does what a careful human
expert does:

1. **Scan** — measures *real allocated size* (hardlinks counted once, cloud-only
   placeholder files excluded, so WinSxS doesn't lie to you).
2. **Explain** — every category says what it is, why it's safe (or not), and what
   happens after cleaning, in plain language.
3. **Tier** — you choose how deep to go:
   - **Tier 1 · Safe** — temp files, caches, Recycle Bin, shader caches. Pre-selected.
   - **Tier 2 · Deep** — old app versions, dev caches, DISM component cleanup, logs.
   - **Tier 3 · Extreme** — downloaded updates, Windows.old, restore points,
     hibernation, duplicate instances, other profiles. Warnings, never pre-selected.
   - **Tier 4 · Explain-only** — pagefile, WinSxS, Installer cache, $MFT, registry
     "cleaning": shown so you understand them, **never auto-deleted**.
4. **Clean** — dry-run first if you want, Recycle Bin or permanent, in-use files
   skipped and reported, free-space gain *verified* before/after, full JSON history.
5. **Automate** — optional weekly scheduled task, plus tray low-space watcher,
   Safe tier only. Deep/Extreme are never automated.

**138 rules** across Windows, Windows Update, drivers, security, browsers (Chrome,
Edge, Brave, Opera, Vivaldi, Arc, Firefox — all profiles), chat/media apps, gaming
(Steam/Epic/Battle.net/Riot/NVIDIA/AMD/Intel shader caches, Minecraft instances),
developer tools (npm/pnpm/yarn/bun/pip/Poetry/uv/Gradle/Maven/NuGet/Cargo/rustup/Go/
VS Code/JetBrains/Android/Playwright/Docker/WSL/Unity/Unreal), creative apps
(Adobe/DaVinci/Blender/OBS), and your own files (old installers, large-file and
duplicate finders).

## What's in the app

- **Overview** — free-space ring gauge, used/capacity, last cleanup, last-scan tier
  breakdown, status (standard user / admin, weekly cleanup, watcher).
- **Clean up** — the 138 categories with search, sort, group-by-category, tier
  filter (opens on **Safe**; All / Deep / Extreme / Explain are one click away),
  and a detail panel (What / Why / After / On this PC). "On this PC" lists every
  folder a category matched, largest first, with its own size, an open-in-Explorer
  button, and a tick box so you can delete just the folders you choose ("Show all
  N folders" expands long lists; totals follow your ticks; the folder names are
  shown in shortened form and the divider between the list and the detail panel
  can be dragged). Every folder row has its own open-in-Explorer button. Then a confirm dialog with
  dry-run, Recycle Bin and restore-point options, and a result dialog with the
  verified change.
- **Space map** — a treemap of the drive (rectangle area = real allocated size) built
  from a fast shared disk index; real progress with cancel, click folders to drill in,
  files open in Explorer. Uses the installed **WizTree** for a whole-drive index in
  seconds (a drive scan asks Windows for administrator permission once; cancelling or
  no WizTree falls back to ClearDrive's own walker with a visible note).
- **Large files** — biggest files in any folder or drive from the same index, with real
  progress and a clear warning that a large file often belongs to an installed program
  or to Windows; moving is Recycle Bin only.
- **Duplicates** — exact-content duplicates (size → 64 KB head compare → SHA-256);
  Windows, Program Files and ProgramData are skipped. Copies belonging to installed
  software or app data are hidden behind a checkbox and start unticked; every group marks
  the copy that is safest to keep and says why, and only the other copies start ticked.
- **Tools** — restore point, WSL virtual-disk compact, Docker disk-usage review,
  installer cache packages (real product names read from each MSI; only packages no
  installed product uses are offered, ticked by you, moved — never deleted — to a dated
  backup folder and restorable from the card), Minecraft/Prism instances, weekly task +
  low-space watcher. Each explains itself first and goes through a supported
  Windows/Docker tool.
- **Activity** — every recorded cleanup with verified freed space and category chips.
- **Settings** — dark/light theme, fast scan engine (Automatic / WizTree / Built-in),
  **Windows integration** (start with Windows, desktop shortcut, Start menu shortcut,
  add to PATH), **updates** (automatic check on launch, Check now), watcher threshold,
  data folder, CLI reference, restart as administrator.
- **Auto-update** — when the window opens, ClearDrive asks GitHub for the latest
  release (the only network call in the app; on by default, toggle it in
  Settings → Updates). If one is newer, a small animated prompt lets you install
  now or later: it downloads the release, checks it against the published
  `SHA256SUMS.txt`, installs silently with your current shortcut/startup choices
  (portable copies replace `ClearDrive.exe` in place), and reopens itself.
  Nothing installs without a matching checksum.
- **Tray mode** (`--tray`) — header-only watcher that warns once a day below the
  free-space threshold and can open the window or exit.

## Download & install

Two downloads, same app — pick one from
[Releases](https://github.com/Sid954/ClearDrive/releases):

### Windows installer — `ClearDrive-Setup-1.0.1.exe` (~61 MB)

Per-user install: **no administrator prompt**, installs to
`%LocalAppData%\Programs\ClearDrive`, adds an entry in *Installed apps* and an
uninstaller. The wizard offers:

- a **Start menu** folder with ClearDrive and Uninstall shortcuts,
- a **desktop shortcut**,
- **Add ClearDrive to PATH** — then `ClearDrive --scan` works in any terminal,
- **Start with Windows** — ClearDrive runs in the tray and warns when space runs low.

Uninstalling removes the shortcuts, the PATH entry, the autostart entry and the
program files. Your settings, clean history and installer-cache backups in
`%LocalAppData%\ClearDrive` are kept.

### Portable zip — `ClearDrive-Portable-1.0.1.zip` (~60 MB)

Unzip anywhere (USB stick, another drive, a folder you own) and run
`ClearDrive.exe`. Nothing is installed and nothing is added to Windows until you
ask. Open **Settings → Windows integration** to turn on any of the same four
options — start with Windows, desktop shortcut, Start menu shortcut, Add to PATH —
each is one tick, needs no administrator rights, and can be unticked again. To
remove the portable copy: untick everything there, then delete the folder.

`SHA256SUMS.txt` ships next to both downloads, and the built-in updater checks
every download against it before installing. Either way, ClearDrive starts as a
standard user and asks for administrator permission only when something you chose
needs it. The builds are not code-signed yet, so SmartScreen may show "Windows
protected your PC" the first time — choose *More info → Run anyway*.

Prefer no download? `dist/ClearDrive.exe` (self-contained, ~63 MB) and
`dist-lite/ClearDrive.exe` (~727 KB, needs the .NET 8 Desktop Runtime) are the
same app built from source.

### Command line

```
ClearDrive.exe --scan  --tier 2
ClearDrive.exe --clean --tier 1 --yes [--recycle] [--dry-run]
ClearDrive.exe --tray
ClearDrive.exe --integrate desktop,startmenu,path,autostart   (or --unintegrate all)
ClearDrive.exe --check-update
```

Reports land in `%LocalAppData%\ClearDrive\`; clean history in its `history\`
subfolder. `ui-settings.json` holds theme and UI preferences.

## Build

```
dotnet build ClearDrive.sln -c Release
dotnet run --project tests/ClearDrive.CoreTests/ClearDrive.CoreTests.csproj -c Release

dotnet publish src/ClearDrive.App/ClearDrive.App.csproj -c Release -r win-x64 ``
  --self-contained true -p:PublishSingleFile=true ``
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true ``
  -o dist --source https://api.nuget.org/v3/index.json
```

(`--source` is only needed on a machine whose NuGet cache lacks the single-file
runtime packs; the app itself only uses the network for its optional update
check. Drop `--self-contained true` for the lite build.)

Release downloads (installer + portable zip + checksums into `release/`) need
[Inno Setup 6](https://jrsoftware.org/isdl.php) installed per-user or machine-wide:

```
powershell -ExecutionPolicy Bypass -File packaging\package.ps1 -Version 1.0.1
```

It publishes `dist/ClearDrive.exe`, compiles `installer/ClearDrive.iss` into
`release/ClearDrive-Setup-1.0.1.exe`, zips the portable copy from
`packaging/portable-README.txt`, and writes `release/SHA256SUMS.txt`.

Rules live in `src/ClearDrive.Core/catalog.json` (generated by `gen_catalog.py`) —
adding a category is one entry: paths (with `%VAR%` and `*` globs), tier, risk,
and the three explanation fields. No code change needed.

## Safety model

- Scan never deletes. Clean always confirms with sizes, extra warning for Extreme.
- Explain-only items have no delete path in code.
- Locked/in-use files are skipped and counted, never forced.
- Guided actions (DISM, pnputil, Defender quarantine, restore points, WSL compact,
  Docker prune) run the supported route and show the exact command first.
- History JSON for every clean; verified free-space delta, not estimates.
- No telemetry, no registry cleaning, no scare copy. The only network use is the
  update check to GitHub, which you can turn off; scanning and cleaning stay offline.

## Roadmap

- [x] Large-file & duplicate finder UI (hash-verified, cloud-aware)
- [x] Per-instance Minecraft/Prism review with save detection
- [x] Installer cache review: real product names, unreferenced-only candidates, restorable backup
- [x] WizTree-backed fast index shared by Space map, Large files and Duplicates
- [x] WSL vhdx compaction; Docker prune review UI
- [x] Low-space watcher (tray, warns below threshold once a day)
- [x] Restore-point creation before Extreme cleans
- [x] Search / filter / sort / group-by-category in results
- [x] Installer (per-user, no UAC) + portable zip, with shortcuts, PATH and tray autostart
- [x] Auto-update check (GitHub releases, SHA-256 verified, toggleable in Settings)
- [ ] Real Safe-clean validation on a VM snapshot
- [ ] Code-signed installer
- [ ] Localization
