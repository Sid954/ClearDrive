# HANDOFF.md — ClearDrive project state & continuation guide

For the next agent/human picking this up. Read `AGENTS.md` first (rules and safety
invariants), then this file (state, decisions, backlog). Last updated 2026-12-26.

## Origin story (why the rules look like this)

On 2026-12-25 an AI assistant cleaned the project owner's PC interactively:
118 GB C: drive, 3.01 GB free at start, 27.1 GB verified free after the main pass,
more after a final admin script. Findings that shaped this app:

- `C:\Windows` looked like 33.6 GB but was 20.9 GB allocated (hardlinks).
  → Scanner reports allocated size, dedupes hardlinks.
- `SoftwareDistribution\Download` held 5.16 GB of *pending* updates, not junk.
  Owner chose to delete and pause updates for the month. → Tier 3 + warning text.
- `DriverStore\Temp` held a 1.97 GB duplicate staging copy of the Intel GPU driver;
  the real copy lived in `FileRepository`. → Tier 3 rule with verify-first text.
- WinSxS 3.51 GB allocated / Installer 2.60 GB: needed, never hand-delete.
  → Tier 4 explain-only + DISM guided actions.
- Defender quarantine held 869 MB (two trojans). → `settings` action to Protection
  history; never delete quarantine by hand.
- Duplicate PrismLauncher Minecraft instances ~2.8 GB; old Discord version 482 MB;
  duplicate Riot Client on C: 841 MB (game itself was on D: — verify install drive
  before attributing size!); WSL data 1.71 GB (owner doesn't use WSL); npm-cache
  802 MB; updater leftovers ~760 MB; browser caches in a second family profile
  ~1.5 GB (owner confirmed it's theirs); ZapFast 1.21 GB explicitly kept.
  → Rules for duplicates/old versions/updaters/other-profiles; keep/delete
  decisions belong to the user, app must never assume.
- Cloud-placeholder folder: 58.5 GB logical, 13 MB allocated. → cloud exclusion.
- Pagefile 15.62 GB was the biggest single file and is not junk. → explain-only.
- An unidentified 256 MB `C:\Windows\392667600.dat` was left alone pending a
  Defender scan. → philosophy: unknown ≠ deletable.

## Current state (v1.0 rebuild, 2026-12-25)

The v0.1 shell was scrapped (owner: rebuild from scratch, don't improve it) and
rewritten with the same catalog guarantees plus new UI and features.

- Solution (`ClearDrive.sln`) = Core + App + tests; builds clean offline:
  0 warnings, 0 errors.
- `tests/ClearDrive.CoreTests` → **178 passed, 0 failed** (PathExpander, Format,
  catalog validation, engine helpers, per-path selection/partial clean, tools
  helpers, FileIndex, WizTree CSV parser, DupSense, index-backed finders,
  InstallerCache scan/PackGuid, Integration helpers, Updates helpers).
- 138 rules in `gen_catalog.py` → `catalog.json`: 53 Safe, 54 Deep, 18 Extreme,
  13 Explain-only.
- Deliverables built and smoke-tested:
  - `dist/ClearDrive.exe` — self-contained single file, 63.1 MB (66,135,699 bytes,
    current 1.0.1 build).
  - `dist-lite/ClearDrive.exe` — 727 KB (744,496 bytes), needs the .NET 8 Desktop
    Runtime; the file on disk was last built on 2026-12-25 for 1.0.0 — republish
    it before shipping a lite 1.0.1 build.
  - `release/ClearDrive-Setup-1.0.1.exe` — Windows installer (Inno Setup 6, per-user,
    no UAC), 61,246,227 bytes.
  - `release/ClearDrive-Portable-1.0.1.zip` — portable zip (`ClearDrive-Portable-1.0.1\`
    with `ClearDrive.exe` + `README.txt`), 60,561,681 bytes.
  - `release/SHA256SUMS.txt` — SHA-256 of both downloads (1.0.1 hashes in the
    v1.0.1 section below; the 1.0.0 assets remain on the GitHub release).
  - All published exes ran `--clean --tier 1 --dry-run --yes` headless and exited 0
    in earlier iterations; the 1.0.1 packaging was verified as described below.
- UI: custom-chrome window (`WindowStyle=None` + WindowChrome) with sidebar nav
  and title bar; dark theme + light theme toggle; pages Overview, Clean up,
  Space map (treemap), Large files, Duplicates, Tools, Activity, Settings;
  dialogs Confirm cleanup, Cleanup result, Message; tray mode (`--tray`);
  CLI mode (`--scan`, `--clean`).
- Features landed in the rebuild: parallel deterministic scanner with per-rule
  progress; per-rule re-measure on clean; dry-run; `RecycleBin.Send`; large-file
  finder; SHA-256 duplicate finder; space-map analyzer + treemap; Tools page
  (restore point, WSL vhdx compact, Docker disk usage review, orphaned MSI
  detection, Minecraft/Prism instance browser, weekly task + low-space watcher);
  Clean results search / sort / group / detail panel; default Clean filter is
  **Safe**; history cards on Activity; JSON history in `history/`.
- Per-folder control on the Clean page (owner request 2026-12-25, after "Show in
  Explorer" opened an arbitrary folder and the other 63 of 68 folders were
  unreachable):
  - Each scan now stores a `MatchedPath` per expanded path (allocated bytes, file
    count, `Included`), sorted largest-first with path tie-break; expanded paths
    are de-duplicated and sorted before measuring so attribution is reproducible.
  - Detail "ON THIS PC" shows each location with its size and an own
    "open in Explorer" button; top 5 by default, "Show all N folders" / "Show
    fewer" toggles in place. Deletable rules get a tick box per folder plus
    "Tick all" / "Untick all".
  - "Show largest in Explorer" opens `PrimaryPath` (largest ticked folder, else
    largest matched) and the tooltip names the path.
  - List row size, header footer and confirm dialog total `IncludedBytes`;
    `Cleaner` skips a rule with nothing ticked, deletes only ticked paths and
    re-measures only those; confirm dialog tags partial rules
    "(67 of 68 locations)".
  - Verified by UI dry run: unticked Riot Client Cache (186.54 MB) → Electron row
    601.35 MB, footer 889.65 MB, confirm total 889.65 MB, dry-run "Would free
    899.4 MB" with Electron 601.35 MB; fresh scan restored all 68 ticks.
    Screenshots `09-clean-detail.png`, `09b-clean-detail-expanded.png`,
    `09c-clean-detail-partial.png`, `12-confirm-partial.png`,
    `13-result-dryrun.png`. Core covered by 12 new test checks.
  - Follow-up (same day, owner screenshot showed the folder name cut off in the
    352 px panel — owner picked options 1 and 3 of the offered list):
    - Compact paths: user-profile prefix becomes `~` (`~\AppData\Local\uv\Cache`)
      and longer paths are front-chopped at a folder boundary (`…\Roaming\Riot
      Client\Cache`), ≤34 chars, so the folder name is visible; full path stays in
      the row tooltip.
    - Detail panel default 440 px (min 380, max 760) with a draggable `GridSplitter`
      between list and detail (2×40 handle). Verified visually at default width
      (`09-clean-detail.png`, `09b-clean-detail-expanded.png`); the drag itself was
      not exercised on this box (window is in the background behind the user's game;
      posted mouse messages don't move a WPF `GridSplitter`) — standard WPF control,
      check by hand.
  - Second follow-up (owner reported the drag handle showed the cursor but did
    nothing, and asked to drop the detail reveal button):
    - Root cause: the `GridSplitter` had been wrapped in a nested `Grid` (for the
      pill border), so it tried to resize that inner grid's single column. The pill
      `Border` and the `GridSplitter` are now siblings directly in column 1 of the
      outer results grid. Not re-verified by a real drag on this box (the app was
      not launched in the foreground during the owner's gaming session); verify by
      dragging the handle.
    - Removed the detail "Show largest in Explorer" / "Show in Explorer" button
      (`PrimaryPath` remains in Core and tests). Per-folder explorer buttons stay.
  - Not verified live on this box: the Explorer window itself — `explorer.exe`
    spawns and exits without a visible window here even when launched by hand, so
    the reveal target is verified through `PrimaryPath` tests and the button
    tooltip, not by observing a window.
- Verified visually (screenshots in `artifacts/shots/`, PrintWindow captures):
  all eight pages dark, light theme on Overview + Settings, confirm dialog,
  dry-run result dialog, real Safe scan results (138 categories, 3.67 GB found
  in 35 categories on the dev PC), treemap mapped 732,913 files / 59.76 GB in
  ~42 s, maximize clipped-then-fixed (work-area compensation verified by
  cropping the bottom of the captured 1934×1094 maximized window).
- Verified functionally: maximize/restore via UIA WindowPattern (content now
  stays inside the 1920×1032 work area); closing the window exits the process in
  normal mode; `--scan`; `--clean --tier 1 --dry-run --yes`; `--tray` launches
  with no window and no crash log; UI dry-run end-to-end (Confirm → dry run →
  ResultDialog) with no entry in `%TEMP%\ClearDrive-error.log`.
- No files were deleted by any UI test — only dry runs were executed. `DryRun`
  and `UseRecycleBin` in `ui-settings.json` were reset to `false` afterwards.
- Fast index + WizTree integration, smart duplicates, large-file warning, installer
  cache redesign (owner request 2026-12-25, later that evening):
  - **Index layer (Core)**: `FileIndex` (flat array tree, root 0, children have
    higher ids; roll-up, `PathOf`, `Find` (case-insensitive), `Contains`,
    `Children`, `ToLevel`, `DescendantFiles`) + `FileIndexBuilder`.
    `IndexScan.RunAsync(root, IndexEngine.Auto|WizTree|BuiltIn, progress, ct)`
    returns `IndexResult(Index, EngineDetail, Note)`.
  - **WizTree engine**: uses the installed WizTree CLI
    (`WizTree64.exe "<root>" /export="<csv>" /quiet /nosave`, non-admin for a
    folder; drive-root scans elevate with `runas` when not admin). CSV parser
    handles quoted paths, strict DFS pre-order, junction/reparse skipping,
    cloud-only placeholders (counted as cloud, never allocated). Hardlinks are
    double-counted by WizTree, so a probe pass drops the lower-id duplicate
    (deterministic, files ≥ 8 KB). Elevation cancel or WizTree failure →
    built-in walker fallback with an honest `Note` shown in Warn colour on the
    page. `WizTree.Locate()` finds WizTree64/32 in Program Files, Program Files
    (x86), `%LocalAppData%\Programs\WizTree` and the Uninstall keys; on the dev PC:
    `WizTree 4.33.0.0`. Verified via a throwaway probe: WizTree vs built-in on
    `src/ClearDrive.Core` matched except resident tiny files WizTree reports as
    0 allocated.
  - **Shared cache**: App `Services/IndexService.cs` — 90 s reuse window, shares
    an in-flight build for the same/containing root, keeps at most one drive-root
    and one other-folder index, invalidated on `AppState.DriveChanged`, drops
    stale-preference slots on `SettingsChanged`. Settings page gained
    **SCANNING / Fast scan engine** (`Auto` default, `WizTree`, `BuiltIn`) and an
    info line showing what was found and whether the app is elevated.
  - **Space map**: reads the index via `IndexService`; progress overlay with
    phase, detail, 0–100 % bar, % text and Cancel; engine line
    `"{EngineDetail} · using the scan from N s ago | scanned in X s · files · bytes"`
    plus fallback note; breadcrumb and item clicks reuse the cached index when it
    covers the folder, else build one.
  - **Large files**: index-backed (`BigFiles.FindInIndexAsync(..., startNode)`),
    0–100 % bar then "found N files so far"; stronger Recycle-Bin confirm warning
    (danger styling) that a large file is often part of an installed program or
    Windows itself.
  - **Duplicates** (`DupSense` in Core + rewritten `DuplicatesView`): hidden by
    default when any copy is software/app data (`IsSoftware` folder+extension
    lists, `IsAppData` outside Temp); a "Show N groups from installed software or
    app data" checkbox from the user folders reveals them — hidden groups start
    with nothing ticked, and hiding a group silently unticks its rows. Every group
    marks one copy "suggested to keep" (`SuggestedKeep` via `KeepScore`: user
    folders +40, favourite folders +10, non-profile +30, AppData −25, Temp −50,
    cache −40, copy-marker filename −30, copy/backup folder −20, depth −2, newest
    +5; ties shorter path then ordinal) and shows "Suggested to keep because it is
    …" from `Explain`. Default ticks = every copy except the suggested one
    (user-content groups only). Summary counts user vs hidden groups; recycle
    confirm adds a danger warning when a ticked copy is from a software/app-data
    group; group list prunes solved groups.
  - **Installer cache** (`InstallerCache.cs` + ToolsView card rewrite): reads the
    real product name/version/publisher/code from each cached MSI (`msi.dll`
    Property table, `MsiQueryProductState`), skips `SourceHash{…}` notes; only
    plain `.msi` files whose product is not installed/registered, not referenced
    by registry (`LocalPackage`/`PatchPackage`), older than 7 days and not locked
    become candidates. On the dev PC: 129 packages, 116 in use (2.51 GB), 4 Office
    Click-to-Run cache, 9 candidates (57.86 MB: Intel CIP 1375a/13755 + 7 VC++
    runtime MSIs). Card shows counts with sizes, candidate rows with **unticked**
    checkboxes, a toggle "Show N packages in use (kept)" with real product names,
    "Move N ticked to backup · size" (confirm names the packages and warns about
    admin + not during install/update/uninstall), then backs up into
    `%LocalAppData%\ClearDrive\InstallerBackup\<stamp>\` with `manifest.json`
    (moved, never deleted) and lists backup sessions with Restore / Open folder.
    Restore re-uses only bare file names, skips files already back, removes
    restored entries and the manifest/folder when empty. Nothing was moved or
    restored for real on this box (elevation would raise UAC during the owner's
    game); Core scan is read-only and was run non-admin.
  - Not verified live: the new Duplicates/Space map/Large files/Tools views were
    compiled and the Core logic tested, but not exercised in the running GUI;
    elevated WizTree drive-root scan and elevated installer move/restore are
    untested (UAC).
  - **Windows integration + installer + v1.0.0 release** (owner request
    2026-12-25, late evening):
    - `src/ClearDrive.Core/Integration.cs`: per-user, no-admin integration used
      identically by Settings, the installer and the CLI. Toggles: Start with
      Windows (HKCU Run `ClearDrive` = `"<exe>" --tray`), Desktop shortcut
      (`Desktop\ClearDrive.lnk`), Start menu shortcut
      (`Programs\ClearDrive\ClearDrive.lnk`), Add to PATH (exe folder appended to /
      removed from HKCU\Environment `Path`, REG_EXPAND_SZ, other entries untouched,
      `WM_SETTINGCHANGE` broadcast). Shortcuts are `.lnk` files written through
      `WScript.Shell`; detection verifies the target points at the running exe.
      Installed-vs-portable = `HKCU\Software\ClearDrive\InstallLocation` equals the
      running exe's folder.
    - CLI: `ClearDrive.exe --integrate desktop,startmenu,path,autostart` and
      `--unintegrate all` (exit 0 all ok / 1 on bad name); handled before any
      window is created (console attached like the scan CLI).
    - `--tray` now holds the mutex `Local\ClearDrive.Tray`; a second tray start
      (autostart + Tools logon task + shortcut) exits immediately, so only one tray
      icon ever exists per session. Verified: two `--tray` launches → one survivor.
    - Settings page: new **WINDOWS INTEGRATION** card between Scanning and
      Low-space watcher — mode line ("Installed copy in …" / "Portable copy in …
      nothing is added unless you turn it on here"), four checkboxes (autostart,
      desktop, Start menu, PATH), each applying immediately via
      `Integration.Apply` and re-reading the real state; result line in
      Success/Danger; hints return when the page is reopened. CLI card also lists
      `--integrate`.
    - Installer: `installer/ClearDrive.iss` (Inno Setup 6, compiled with the
      per-user install already at `%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe`);
      per-user `PrivilegesRequired=lowest`, dir `{autopf}\ClearDrive` =
      `%LocalAppData%\Programs\ClearDrive`; tasks `desktopicon`, `addtopath`,
      `autostart` (all `checkedonce`, so a fresh install checks all three);
      Start Menu folder `ClearDrive` with app + uninstall shortcuts; marker
      `HKCU\Software\ClearDrive`; Run value when autostart; PATH via
      `ClearDrive.exe --integrate path`; uninstall via `--unintegrate all` plus a
      Pascal fallback that still removes PATH/Run entries if the exe was deleted.
      AppId `{B6F4B0E2-7C5A-4D3B-9E61-2F8A9C0D4E55}` (don't change).
    - Portable: `release/ClearDrive-Portable-1.0.0.zip` with `README.txt` from
      `packaging/portable-README.txt`; portable starts with nothing enabled and the
      same four toggles live in Settings.
    - `packaging/package.ps1 -Version 1.0.0` builds everything into `release/`
      (publish dist → stage zip → ISCC → SHA256SUMS). `-SkipPublish`, `-Lite` flags.
    - Verified (silent, temp dirs, no UAC; PATH + HKCU Run snapshotted and
      restored byte-for-byte in `finally`): CLI integrate/unintegrate (incl.
      idempotent repeat, partial removal, unknown name → exit 1, PATH exact
      original after removal); installer silent install with all tasks → marker,
      Run value, desktop lnk target, Start menu app + uninstall lnks, PATH append,
      HKCU Uninstall `{B6F4B0E2-…}_is1`; silent uninstall → folder, marker, Run
      value, shortcuts, PATH entry and Uninstall key all gone, PATH identical to
      before; uninstall with exe deleted beforehand → fallback still cleans
      everything; two `--tray` launches → one survivor. Not verified live: the
      Settings card on screen (compiled only), and the installer's interactive
      wizard pages (silent mode only).
    - Published to GitHub: public repo `Sid954/ClearDrive`, `main`, tag `v1.0.0`,
      release `v1.0.0` with the installer, portable zip and SHA256SUMS attached.
      Repo has no LICENSE file yet (owner's call).
  - **Explain rows + auto-update (v1.0.1, 2026-12-26)**:
    - `CleanView.Populate` now keeps explain-only rows too (they were filtered out
      before, so the Explain filter hid them); unmeasured non-deletable rows show
      "Not measured" instead of "0 B". Commit `789788e` on `main` (was in no
      release until v1.0.1).
    - `src/ClearDrive.Core/Updates.cs` + `Services/UpdateService.cs` +
      `Dialogs/UpdateDialog.xaml(.cs)`: check via the GitHub
      `releases/latest` **redirect** + `releases.atom` feed (not the REST API —
      unauthenticated api.github.com returned HTTP 403 "rate limit exceeded"
      (60 req/hr per IP) during the live test), deterministic asset download URLs,
      version compare, SHA-256 verify against `SHA256SUMS.txt`, animated prompt
      with download progress/cancel/retry, hidden PowerShell helper that installs
      silently (installed copy, preserving `/DIR` + current `/TASKS`) or replaces
      the exe in place (portable), then reopens ClearDrive.
    - Launch check in `App.xaml.cs` (normal window only, once per process, ~1.4 s
      delay, toggle `UiSettings.CheckForUpdates` default on); CLI
      `--check-update [version]` (exit 0 / 2); Settings **UPDATES** card (toggle,
      Check now, status) and amended privacy wording; README/AGENTS/HANDOFF say the
      update check is the only network use.
    - Tests: 178 passed, 0 failed (rewritten Updates helpers section: tag from
      redirect, deterministic URLs, Atom feed notes, checksums).
    - Release v1.0.1 published from commit `34cc48b` (tag `v1.0.1`, release
      `v1.0.1` = latest): `ClearDrive-Setup-1.0.1.exe` 61,246,227 bytes sha256
      `1ad5d8f0212c2bcca77e01d950272dff95f05f79adf25ce69c873936e068fb18`;
      `ClearDrive-Portable-1.0.1.zip` 60,561,681 bytes sha256
      `604010b27deec63f8bfc448b40ce3ccbd82615491b0b9c98b85fad1e03bdac46`;
      `SHA256SUMS.txt` 191 bytes. Release notes cover auto-update, explain rows,
      checksum block, unsigned-build SmartScreen note.
    - Verified 2026-12-26 (hidden, no focus stealing): full build 0 warnings /
      0 errors, tests 178/0; `--check-update` → "ClearDrive 1.0.1 is up to date."
      exit 0; `--check-update 1.0.0` → "Update available: ClearDrive 1.0.1" with
      deterministic v1.0.1 asset URLs; Atom feed notes parsed from the live release
      (headings stripped); silent installer over the existing per-user install →
      marker 1.0.1, HKCU Run and PATH identical, installed exe hash == published
      dist exe, shortcuts + uninstall key intact; live `Updates.CheckAsync("1.0.0")`
      + real `DownloadVerifiedAsync` of the 61 MB Setup → progress 0–100 %, sha256
      matches the published checksum; loopback HTTP test: tampered checksum →
      `InvalidDataException` + file deleted, missing checksum entry → rejected,
      valid → accepted; `CleanupDownloads` leaves `updates\` empty; STA smoke of
      the built App (no window shown): App resources load, `UpdateDialog` prompt
      text/buttons/visibility (installed wording, notes cleanup, fallback when no
      asset/checksum, error state) and `SettingsView` Updates card
      (toggle default on, "Check now", "You are running ClearDrive 1.0.1.",
      status Tag reset on navigate) all correct.
    - Not yet verified live: the update prompt appearing on screen / being clicked
      through (dialog UI was exercised in the STA smoke, not shown), and the
      "Install now" → hidden PowerShell helper → silent install → reopen sequence
      end to end (the helper's silent installer command is the same one verified
      by hand; its file swap was not watched). "Later" and "Open release page"
      clicks also only code-reviewed.

Known limitations / unverified:
- A **real** (non-dry-run) clean through the new UI has not been run yet — do it
  on a VM/snapshot first.
- Tools that need admin or external software (restore point creation, WSL
  compact, Docker prune, MSI orphan listing, Minecraft instance detection) were
  only visually verified, not executed against a live target.
- Light theme was only eyeballed on Overview and Settings; other pages use the
  same dynamic brushes but haven't been screenshot-checked.
- Tray low-space warning (15-min timer, once per day) wasn't exercised live.
- “Restart as administrator” and scheduled-task install weren't re-run after the
  rebuild.
- `dotnet publish` with `PublishSingleFile` needs `--source
  https://api.nuget.org/v3/index.json` on this machine (ILLink.Tasks + runtime
  packs are not in the local NuGet cache). Plain `dotnet build` stays offline.
- No CI, no code signing yet (SmartScreen warns on first run). Auto-update landed in
  1.0.1 (opt-in check, SHA-256 verified; check + download/verify tested live, the
  on-screen prompt and the install-and-reopen handoff have not been clicked through
  yet).
- No LICENSE file in the repo yet — pick one with the owner before calling it open source.
- Catalog paths assume en-US Windows layout and default install locations.
- GITHUB: `Sid954/ClearDrive` is public; `gh` is logged in as `Sid954` on the dev
  box. Pushing/creating releases uses the network; the app itself only calls
  GitHub for its opt-in update check (Settings → Updates, `--check-update`).

## Decisions already made (don't relitigate without new evidence)

- WPF + .NET 8, zero third-party deps, rules-as-data (JSON via generator script).
- Start unelevated; elevate on demand. Safe tier must not need UAC.
- Explain-only tier exists and has no delete path — this is a feature, not a gap.
- No registry cleaning, telemetry, ads, or scare copy. Ever. Scanning and cleaning
  are fully offline; the single network exception is the opt-in update check to
  GitHub releases (owner request for 1.0.1), and an update only installs after
  the user accepts it and its published SHA-256 checksum matches.
- Automation = Safe tier only, opt-in scheduled task.
- Name "ClearDrive" is a working title; owner may rebrand.
- Rebuild decisions (new):
  - Code-behind, no MVVM framework; pages are lazy-created `UserControl`s cached
    in `MainWindow._pages`, navigation via `MainWindow.Navigate(key, arg)`.
  - `AppState` is the single source for scan state + settings + theme; views
    subscribe to its events.
  - Themes are two resource dictionaries (`Themes/Dark.xaml`, `Themes/Light.xaml`)
    with the same brush keys, swapped at `MergedDictionaries[0]`; all view XAML
    uses `{DynamicResource …}` so the swap is instant.
  - Custom chrome with `WindowChrome`; maximized content is inset to the monitor
    work area in `MainWindow.CompensateMaximizedBounds()` (WindowChrome otherwise
    overhangs the monitor and hides the bottom 55 px behind the taskbar).
  - Clean page defaults to the **Safe** tier filter (owner request 2026-12-25);
    `All` still shows every tier.
  - Result dialog uses a compact one-decimal headline (`Big()`) and says
    "Would free (estimate)" / "would be removed (dry run)" for dry runs so the
    estimate is never presented as a verified freed figure.
  - `--scan` without `--tier` means tier 1 (cheap default); pass `--tier 4` for
    the full catalog.

## Backlog, in priority order

1. **Validate a real Safe clean on a VM/snapshot**: UI Confirm → clean →
   ResultDialog verified freed; compare with history JSON; check Activity page;
   confirm Recycle Bin mode reports 0 "verified freed" and that files land in
   the bin.
2. **Exercise the Tools page actions** on a machine where each applies (Docker
   Desktop, WSL distro, orphaned MSI, Minecraft/Prism installs) and tighten copy.
3. **Light-theme pass** over remaining pages/dialogs via screenshots; fix any
   hard-coded dark colours that slipped in (search for `#` in view XAML).
4. **Tray watcher live test**: set threshold high temporarily, confirm one
   warning per day and "Exit watcher" really exits; check `--tray` + `ShowMain`
   round-trip (window hides to tray on close, reopens from menu).
5. **Accessibility pass**: AutomationProperties names for remaining glyph-only
   buttons; keyboard focus order in Clean page; contrast check in light theme.
6. **Signing**: code-sign the installer and exe (SmartScreen). Auto-update check
   and verified install shipped in 1.0.1; packaging itself is done (Inno Setup).
7. **Localization** of UI strings and catalog explanations (currently en-US).

## How to continue

1. Read `AGENTS.md` (invariants + architecture) and `README.md`.
2. `python gen_catalog.py` regenerates `catalog.json` after rule edits.
3. Build: `dotnet build ClearDrive.sln -c Release`
   Tests: `dotnet run --project tests/ClearDrive.CoreTests/ClearDrive.CoreTests.csproj -c Release`
4. Publish: see “Build & test” in AGENTS.md (both dist flavours need
   `--source https://api.nuget.org/v3/index.json` on this box).
5. Test on Windows (VM snapshot for clean tests). Scan first, dry-run second,
   real clean last. Compare sizes with WizTree allocated column.
   UI helpers used during the rebuild live in
   `C:\Users\Sid\AppData\Local\Temp\opencode\` (`shot.ps1`, `shotwin.ps1`,
   `ui.ps1`) — not part of the repo; `shot.ps1` uses PrintWindow because the
   desktop foreground on this box is the owner's game.
6. Update this file's "Current state" when you ship something.

## File map

```
AGENTS.md            agent instructions + safety invariants + architecture
HANDOFF.md           this file
README.md            user-facing overview
gen_catalog.py       rule catalog generator (source of truth for rules)
ClearDrive.sln       Core + App + tests
src/ClearDrive.Core/ Models.cs, Engine.cs, Native.cs, TreeWalker.cs, Analyzer.cs,
                     BigFiles.cs, History.cs, Tools.cs, FileIndex.cs,
                     IndexScan.cs, DuplicateSense.cs, InstallerCache.cs,
                     Integration.cs, Updates.cs, catalog.json (generated)
src/ClearDrive.App/  App.xaml(.cs), MainWindow.xaml(.cs), Ui.cs, GlobalUsings.cs,
                     app.manifest, Assets/ClearDrive.ico,
                     Views/ (Overview, Clean, SpaceMap, LargeFiles, Duplicates,
                     Tools, Activity, Settings, INavigable, ResultRow),
                     Dialogs/ (ConfirmCleanDialog, ResultDialog, MessageDialog,
                     UpdateDialog),
                     Services/ (AppState, Settings, IndexService, TrayService,
                     UpdateService),
                     Themes/ (Dark, Light, Controls), Controls/ (RingGauge, Treemap)
tests/ClearDrive.CoreTests/ Program.cs (plain console harness, 178 checks)
installer/ClearDrive.iss        Inno Setup 6 script for the Windows installer
packaging/package.ps1           builds release/: installer, portable zip, SHA256SUMS
packaging/portable-README.txt   README.txt shipped inside the portable zip
artifacts/shots/     verification screenshots (PrintWindow captures, not shipped, git-ignored)
uploads/             owner's shared screenshots (not shipped, git-ignored)
dist/                self-contained single-file exe (build output, ~63 MB, git-ignored)
dist-lite/           framework-dependent single-file exe (build output, ~727 KB, git-ignored)
release/             installer + portable zip + SHA256SUMS (git-ignored; attached to GitHub release)
```
