"""ClearDrive rule catalog generator.

Run:  python gen_catalog.py
Writes src/ClearDrive.Core/catalog.json (embedded into the app).

tier:   1 Safe | 2 Deep | 3 Extreme | 4 Explain-only (never deletable)
action: contents | folder | recyclebin | command | settings | explain
risk:   Low | Medium | High
"""
import json, os

R = []
_ids = set()

def r(id, name, cat, tier, paths, what, why, after, action="contents", admin=False, age=0, cmd="", risk="Low"):
    assert id not in _ids, f"duplicate rule id: {id}"
    _ids.add(id)
    R.append(dict(id=id, name=name, category=cat, tier=tier, paths=paths,
                  what=what, why=why, after=after, action=action,
                  requiresAdmin=admin, minAgeDays=age, command=cmd, risk=risk))

# ───────────────────────────── Windows core ─────────────────────────────
r("win-temp", "Windows Temp files", "Windows", 1, [r"%SystemRoot%\Temp"],
  "Temporary files that Windows and installers left behind.",
  "Nothing here is needed after the program that made it closes; files still in use are skipped.",
  "Windows recreates what it needs.", admin=True)
r("user-temp", "Your Temp folder", "Windows", 1, [r"%TEMP%"],
  "Per-user temporary files from apps, installers and browsers.",
  "Safe once apps are closed; in-use files are skipped automatically.",
  "Apps recreate temp files on demand.")
r("recycle-bin", "Recycle Bin", "Windows", 1, [],
  "Files you already deleted, still taking space until emptied.",
  "Emptying is permanent — check nothing in there is wanted first.",
  "Space is freed immediately.", action="recyclebin", risk="Medium")
r("thumbnails", "Thumbnail cache", "Windows", 1, [r"%LocalAppData%\Microsoft\Windows\Explorer\thumbcache_*.db"],
  "Cached preview images for Explorer folders.",
  "Pure cache; Explorer rebuilds it.",
  "Folders may show generic icons briefly while it rebuilds.")
r("inet-cache", "Legacy internet cache (INetCache)", "Windows", 1,
  [r"%LocalAppData%\Microsoft\Windows\INetCache"],
  "Old-style web cache used by some installers and Windows components.",
  "Cache only — no cookies or saved logins live here.",
  "Apps fetch what they need again.")
r("themes-cached", "Cached desktop wallpapers", "Windows", 1,
  [r"%AppData%\Microsoft\Windows\Themes\CachedFiles"],
  "Copies of the current desktop wallpaper/slideshow images.",
  "Windows re-copies the active theme image from its original location.",
  "Wallpaper re-reads once; nothing changes visually.")
r("icon-cache", "Icon cache", "Windows", 2,
  [r"%LocalAppData%\Microsoft\Windows\Explorer\iconcache_*.db", r"%LocalAppData%\IconCache.db"],
  "Cached app and file icons.",
  "Safe; also fixes wrong or blank icon glitches.",
  "Icons rebuild on the next Explorer start; a restart may be needed.")
r("font-cache", "Font cache", "Windows", 2,
  [r"%SystemRoot%\ServiceProfiles\LocalService\AppData\Local\FontCache\*",
   r"%LocalAppData%\Microsoft\Windows\FontCache\*"],
  "Cached font rendering data.",
  "Safe; Windows regenerates it.",
  "First app launches may be slightly slower.", admin=True)
r("dotnet-temp", "ASP.NET temporary files", "Windows", 2,
  [r"%SystemRoot%\Microsoft.NET\Framework64\*\Temporary ASP.NET Files",
   r"%SystemRoot%\Microsoft.NET\Framework\*\Temporary ASP.NET Files"],
  "Compiled-page leftovers from old ASP.NET / IIS runs.",
  "Only used while an ASP.NET app is actually running; it recompiles on demand.",
  "The next ASP.NET app start compiles again.", admin=True)
r("perf-logs", "Performance logs (PerfLogs)", "Windows", 1, [r"%SystemDrive%\PerfLogs"],
  "Windows performance and diagnostic trace files.",
  "Diagnostic leftovers; nothing in Windows depends on them.",
  "New traces are written only when performance logging runs.", admin=True)
r("store-cache", "Microsoft Store cache", "Windows", 2,
  [r"%LocalAppData%\Packages\Microsoft.WindowsStore_*\LocalCache"],
  "Store app cache.",
  "Safe; also the standard Store glitch fix (wsreset).",
  "Store re-downloads artwork and metadata.")
r("start-cache", "Start menu / search cache", "Windows", 2,
  [r"%LocalAppData%\Packages\Microsoft.Windows.StartMenuExperienceHost_*\LocalState",
   r"%LocalAppData%\Packages\MicrosoftWindows.Client.CBS_*\LocalState\EBWebView"],
  "Start/search UI caches.",
  "Regenerable.",
  "The Start menu may rebuild its layout cache once.")
r("xbox-cache", "Xbox / Gaming Services cache", "Gaming", 2,
  [r"%LocalAppData%\Packages\Microsoft.GamingApp_*\LocalCache",
   r"%LocalAppData%\Packages\Microsoft.XboxGamingOverlay_*\LocalCache"],
  "Xbox app and Game Bar caches.",
  "Regenerable; your sign-in is kept.",
  "Artwork and metadata re-download.")
r("uwp-caches", "Store-app temp & web caches", "Windows", 2,
  [r"%LocalAppData%\Packages\*\TempState", r"%LocalAppData%\Packages\*\AC\INetCache",
   r"%LocalAppData%\Packages\*\AC\Temp"],
  "Temporary files and web caches that Microsoft Store apps (WhatsApp, Spotify, Xbox, …) leave behind.",
  "Only scratch and web-cache folders inside each app's private data; app settings and chats are not touched.",
  "Apps re-fetch what they need on next use.")
r("windows-old", "Previous Windows installation (Windows.old)", "Windows", 3,
  [r"%SystemDrive%\Windows.old"],
  "Your entire previous Windows after a major upgrade — often 10–30 GB.",
  "Deleting removes the option to roll back to the old version.",
  "The old version can't be restored afterwards.", action="folder", admin=True, risk="High")
r("win-upgrade-leftovers", "Upgrade leftovers ($Windows.~BT / ~WS / ESD)", "Windows", 3,
  [r"%SystemDrive%\$Windows.~BT", r"%SystemDrive%\$Windows.~WS", r"%SystemDrive%\ESD"],
  "Staging folders from Windows upgrades and install-media creation.",
  "Safe once the upgrade has finished and you don't need install media.",
  "Windows recreates them at the next upgrade.", action="folder", admin=True, risk="Medium")
r("win-logs", "Windows setup & servicing logs", "Diagnostics", 2,
  [r"%SystemRoot%\Logs\CBS", r"%SystemRoot%\Logs\DISM", r"%SystemRoot%\Panther",
   r"%SystemRoot%\inf\setupapi*.log"],
  "Install, upgrade and servicing logs — sometimes gigabytes after updates.",
  "History only; Windows doesn't need them to run.",
  "New servicing writes new logs.", admin=True)
r("wer", "Windows Error Reporting", "Diagnostics", 1,
  [r"%ProgramData%\Microsoft\Windows\WER\ReportArchive",
   r"%ProgramData%\Microsoft\Windows\WER\ReportQueue",
   r"%LocalAppData%\Microsoft\Windows\WER"],
  "Crash report archives that were sent or queued for Microsoft.",
  "Old reports are of no use unless you are debugging one specific crash.",
  "New crashes create new reports.", admin=True)
r("crash-dumps", "App crash dumps", "Diagnostics", 1, [r"%LocalAppData%\CrashDumps"],
  "Memory dumps from crashed apps, often hundreds of MB each.",
  "Only useful for debugging that exact crash.",
  "Nothing; new crashes may create new dumps.")
r("memory-dumps", "System memory dumps", "Diagnostics", 2,
  [r"%SystemRoot%\MEMORY.DMP", r"%SystemRoot%\Minidump"],
  "Blue-screen memory dumps; MEMORY.DMP can be many GB.",
  "Keep only if you are actively debugging blue screens.",
  "The next blue screen creates a fresh dump.", action="folder", admin=True)
r("livekernel", "Live kernel reports", "Diagnostics", 2, [r"%SystemRoot%\LiveKernelReports"],
  "Watchdog reports for GPU and driver hangs.",
  "Diagnostic leftovers.",
  "Regenerated only if the hang happens again.", admin=True)
r("sqm-telemetry", "Diagnostic data (telemetry store)", "Diagnostics", 2,
  [r"%ProgramData%\Microsoft\Diagnosis"],
  "Windows diagnostic/telemetry files queued or kept locally — can grow to hundreds of MB.",
  "Only usage statistics for Microsoft; nothing here affects how Windows works.",
  "New diagnostic data accumulates again.", admin=True)
r("installer-dumps", "Installer crash dumps", "Diagnostics", 1,
  [r"%ProgramData%\Intel\GFXInstaller\Installer\*.dmp", r"%ProgramData%\*\*.dmp"],
  "Crash dumps left by installers (an Intel graphics one was 454 MB).",
  "Pure diagnostics.",
  "Nothing.", admin=True)
r("prefetch", "Prefetch data", "Windows", 3, [r"%SystemRoot%\Prefetch"],
  "Launch traces Windows uses to start programs faster.",
  "Deleting usually makes program launches slower, not faster — listed for completeness.",
  "Windows relearns over days.", admin=True, risk="Medium")
r("search-index", "Windows Search index", "Windows", 3,
  [r"%ProgramData%\Microsoft\Search\Data\Applications\Windows\Windows.edb"],
  "The file-content search database; can grow to several GB.",
  "Deleting forces a full re-index; search is incomplete meanwhile.",
  "Rebuilds over hours with high disk use.", action="folder", admin=True, risk="Medium")

# ───────────────────────────── Windows Update ─────────────────────────────
r("delivery-opt", "Delivery Optimization cache", "Windows Update", 1,
  [r"%SystemRoot%\SoftwareDistribution\DeliveryOptimization\Cache",
   r"%SystemRoot%\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"],
  "Update pieces Windows caches to share peer-to-peer with other PCs on your network.",
  "This is only the sharing cache, not the updates themselves.",
  "Windows re-caches pieces if it needs them.", admin=True)
r("update-logs", "Update logs", "Windows Update", 2,
  [r"%SystemRoot%\Logs\WindowsUpdate", r"%ProgramData%\USOShared\Logs"],
  "Windows Update and Update Orchestrator log files.",
  "History only.",
  "New logs are written with the next update.", admin=True)
r("update-downloads", "Downloaded update files (SoftwareDistribution)", "Windows Update", 3,
  [r"%SystemRoot%\SoftwareDistribution\Download"],
  "Updates already downloaded but not yet installed — can be 5+ GB.",
  "Deleting is safe for Windows but wasteful: it re-downloads unless updates are paused, and security fixes stay uninstalled meanwhile.",
  "Pause updates after, or expect a re-download.", admin=True, risk="High",
  cmd="net stop wuauserv & net stop bits")
r("update-cleanup", "Windows Update Cleanup (DISM)", "Windows Update", 2, [],
  "Superseded update components inside the component store (WinSxS).",
  "The supported way to shrink WinSxS — never delete WinSxS by hand.",
  "Older updates can no longer be uninstalled.", action="command", admin=True,
  cmd="DISM /Online /Cleanup-Image /StartComponentCleanup")
r("component-resetbase", "Component store ResetBase (aggressive)", "Windows Update", 3, [],
  "Removes every superseded component version permanently.",
  "Frees the most WinSxS space but makes all installed updates permanent.",
  "Installed updates can never be uninstalled afterwards.", action="command", admin=True,
  risk="High", cmd="DISM /Online /Cleanup-Image /StartComponentCleanup /ResetBase")

# ───────────────────────────── Drivers ─────────────────────────────
r("driver-packages", "Old driver packages", "Drivers", 2, [],
  "Previous versions of device drivers that Windows keeps for rollback.",
  "Disk Cleanup / pnputil remove old versions and keep the current one.",
  "You can't roll back to the removed driver versions.",
  action="command", admin=True, cmd="cleanmgr /sageset:1")
r("nvidia-downloads", "NVIDIA GeForce Experience driver downloads", "Drivers", 2,
  [r"%ProgramData%\NVIDIA Corporation\Downloader"],
  "Driver installers GeForce Experience downloaded and kept after installing.",
  "Re-downloadable any time; only delete if you are not about to reinstall a driver offline.",
  "GeForce Experience downloads again when needed.", admin=True)
r("driver-extract", "Driver extraction folders (C:\\NVIDIA, C:\\AMD, C:\\Intel)", "Drivers", 2,
  [r"%SystemDrive%\NVIDIA", r"%SystemDrive%\AMD", r"%SystemDrive%\Intel", r"%SystemDrive%\Drivers"],
  "Setup files that graphics and chipset installers unpacked to the drive root.",
  "Leftovers once the driver is installed. Check first that you didn't put your own files inside.",
  "The next driver install unpacks fresh copies.", action="folder", admin=True, risk="Medium")
r("driverstore-temp", "DriverStore Temp staging duplicates", "Drivers", 3,
  [r"%SystemRoot%\System32\DriverStore\Temp"],
  "Temporary driver staging copies left after driver installs (one Intel GPU copy was 1.97 GB).",
  "Only clear after verifying the real driver exists in DriverStore\\FileRepository; may need takeown.",
  "Windows recreates staging at the next driver install.", admin=True, risk="Medium")

# ───────────────────────────── Security ─────────────────────────────
r("defender-quarantine", "Defender quarantine", "Security", 3,
  [r"%ProgramData%\Microsoft\Windows Defender\Quarantine"],
  "Malware Defender caught and isolated — sometimes close to 1 GB.",
  "Review it in Windows Security › Protection history first so you know what was caught; remove it there, not by hand.",
  "Quarantined items are gone permanently.", action="settings", admin=True, risk="High")
r("defender-history", "Defender scan history", "Security", 2,
  [r"%ProgramData%\Microsoft\Windows Defender\Scans\History"],
  "Old Defender scan results and detection records.",
  "History only; current protection and definitions are untouched.",
  "The history list empties.", admin=True)

# ───────────────────────────── Cloud ─────────────────────────────
r("onedrive-logs", "OneDrive logs & setup leftovers", "Cloud", 2,
  [r"%LocalAppData%\Microsoft\OneDrive\logs", r"%LocalAppData%\Microsoft\OneDrive\setup\logs"],
  "OneDrive sync logs and setup leftovers.",
  "Logs only; your synced files are untouched.",
  "New logs are written as needed.")
r("dropbox-cache", "Dropbox cache", "Cloud", 2,
  [r"%UserProfile%\Dropbox\.dropbox.cache", r"%LocalAppData%\Dropbox\Cache"],
  "Dropbox's local file cache of items being synced.",
  "Dropbox re-creates it; synced files in the cloud are untouched.",
  "Dropbox may re-scan files once.")

# ───────────────────────────── Browsers ─────────────────────────────
for bid, bname, base in [
    ("chrome", "Google Chrome", r"%LocalAppData%\Google\Chrome\User Data"),
    ("edge", "Microsoft Edge", r"%LocalAppData%\Microsoft\Edge\User Data"),
    ("brave", "Brave", r"%LocalAppData%\BraveSoftware\Brave-Browser\User Data"),
    ("vivaldi", "Vivaldi", r"%LocalAppData%\Vivaldi\User Data"),
    ("chromium", "Chromium", r"%LocalAppData%\Chromium\User Data"),
    ("yandex", "Yandex Browser", r"%LocalAppData%\Yandex\YandexBrowser\User Data"),
    ("arc", "Arc", r"%LocalAppData%\Packages\TheBrowserCompany.Arc_*\LocalCache\Local\Arc\User Data"),
]:
    r(f"{bid}-cache", f"{bname} cache", "Browsers", 1,
      [base + r"\*\Cache", base + r"\*\Code Cache", base + r"\*\GPUCache",
       base + r"\*\Service Worker\CacheStorage", base + r"\component_crx_cache",
       base + r"\GrShaderCache", base + r"\ShaderCache"],
      f"{bname} page, code and GPU caches across all profiles.",
      "Bookmarks, passwords, history and open sessions are kept — only regenerable cache goes.",
      "Sites load slightly slower once while caches rebuild.")
    r(f"{bid}-models", f"{bname} on-device AI / model data", "Browsers", 2,
      [base + r"\optimization_guide_model_store", base + r"\ProvenanceData",
       base + r"\WasmTtsEngine", base + r"\OnDeviceHeadSuggestModel"],
      f"Downloaded machine-learning models {bname} keeps locally (often 100–300 MB).",
      "Features re-download models when they are used.",
      "On-device features may pause until the models re-download.")

for bid, bname, bases in [
    ("opera", "Opera", [r"%AppData%\Opera Software\Opera Stable", r"%LocalAppData%\Opera Software\Opera Stable"]),
    ("operagx", "Opera GX", [r"%AppData%\Opera Software\Opera GX Stable", r"%LocalAppData%\Opera Software\Opera GX Stable"]),
]:
    paths = []
    for b in bases:
        paths += [b + r"\Cache", b + r"\Code Cache", b + r"\GPUCache", b + r"\Service Worker\CacheStorage",
                  b + r"\ShaderCache", b + r"\GrShaderCache"]
    r(f"{bid}-cache", f"{bname} cache", "Browsers", 1, paths,
      f"{bname} page, code and GPU caches.",
      "Bookmarks, passwords and sessions are kept — only regenerable cache goes.",
      "Sites load slightly slower once while caches rebuild.")
for bid, bname, base in [("opera-models", "Opera", r"%AppData%\Opera Software\Opera Stable")]:
    r(bid, f"{bname} on-device AI / model data", "Browsers", 2,
      [base + r"\optimization_guide_model_store", base + r"\WasmTtsEngine", base + r"\OnDeviceHeadSuggestModel"],
      f"Downloaded machine-learning models {bname} keeps locally.",
      "Features re-download models when they are used.",
      "On-device features may pause until the models re-download.")

r("firefox-cache", "Firefox cache", "Browsers", 1,
  [r"%LocalAppData%\Mozilla\Firefox\Profiles\*\cache2",
   r"%LocalAppData%\Mozilla\Firefox\Profiles\*\startupCache",
   r"%LocalAppData%\Mozilla\Firefox\Profiles\*\jumpListCache"],
  "Firefox page and startup caches for all profiles.",
  "Profile data (bookmarks, passwords, logins) is untouched.",
  "Sites reload fresh once.")
r("firefox-extra", "Firefox thumbnails & safe-browsing cache", "Browsers", 2,
  [r"%AppData%\Mozilla\Firefox\Profiles\*\thumbnails",
   r"%AppData%\Mozilla\Firefox\Profiles\*\safebrowsing",
   r"%AppData%\Mozilla\Firefox\Profiles\*\datareporting\archived"],
  "Cached page thumbnails and the downloaded safe-browsing lists Firefox keeps per profile.",
  "Regenerable; bookmarks, passwords and history stay.",
  "Thumbnails and lists rebuild over time.")

# ───────────────────────────── Chat / media / desktop apps ─────────────────────────────
r("electron-caches", "Desktop app web caches (Electron)", "Apps", 1,
  [r"%AppData%\*\Cache", r"%AppData%\*\Code Cache", r"%AppData%\*\GPUCache",
   r"%AppData%\*\DawnCache", r"%AppData%\*\Crashpad",
   r"%LocalAppData%\*\Cache", r"%LocalAppData%\*\Code Cache", r"%LocalAppData%\*\GPUCache"],
  "Browser-engine caches that Discord, Slack, VS Code, Notion, Postman and many other desktop apps keep.",
  "Only folders literally named Cache / Code Cache / GPUCache / Crashpad; logins, settings and data live elsewhere.",
  "Apps fetch what they need again; first launch may be slightly slower.")
r("discord-cache", "Discord cache", "Apps", 1,
  [r"%AppData%\discord\Cache", r"%AppData%\discord\Code Cache", r"%AppData%\discord\GPUCache"],
  "Discord media and code cache.",
  "Chats live server-side.",
  "Media re-downloads.")
r("discord-old", "Old Discord versions", "Apps", 2, [r"%LocalAppData%\Discord\app-*"],
  "Previous Discord builds left behind after updates (each roughly 500 MB).",
  "Keep only the newest app-* folder; close Discord first.",
  "Nothing — the current version keeps working.", action="folder", risk="Medium")
r("slack-cache", "Slack cache", "Apps", 1,
  [r"%AppData%\Slack\Cache", r"%AppData%\Slack\Code Cache", r"%AppData%\Slack\Service Worker\CacheStorage"],
  "Slack workspace cache.",
  "Messages are server-side.",
  "Files and media re-download.")
r("slack-old", "Old Slack versions", "Apps", 2, [r"%LocalAppData%\Slack\app-*"],
  "Previous Slack builds kept after updates (each can be several hundred MB).",
  "Keep only the newest app-* folder; close Slack first.",
  "Nothing — the current version keeps working.", action="folder", risk="Medium")
r("spotify-cache", "Spotify cache", "Apps", 1,
  [r"%LocalAppData%\Spotify\Storage", r"%LocalAppData%\Spotify\Data"],
  "Streamed-song cache.",
  "Offline downloads are stored separately — this is the stream cache.",
  "Songs re-stream and re-cache.")
r("telegram-cache", "Telegram cache", "Apps", 2,
  [r"%AppData%\Telegram Desktop\tdata\user_data\cache", r"%AppData%\Telegram Desktop\tdata\temp"],
  "Telegram media cache.",
  "Cloud chats re-download; local-only files are stored elsewhere.",
  "Media re-downloads when viewed.")
r("zoom-cache", "Zoom cache & logs", "Apps", 1,
  [r"%AppData%\Zoom\data", r"%AppData%\Zoom\logs"],
  "Zoom meeting cache and logs.",
  "Recordings are stored separately (Documents\\Zoom).",
  "Nothing important.")
r("whatsapp-cache", "WhatsApp cache", "Apps", 2,
  [r"%LocalAppData%\Packages\5319275A.WhatsAppDesktop_*\LocalCache"],
  "WhatsApp desktop cache.",
  "Chats sync from your phone.",
  "Media re-downloads.")
r("skype-cache", "Skype cache", "Apps", 1,
  [r"%LocalAppData%\Packages\Microsoft.SkypeApp_*\LocalCache"],
  "Skype desktop cache.",
  "Chats and contacts are server-side.",
  "Media re-downloads.")
r("ea-cache", "EA app cache & logs", "Apps", 1,
  [r"%LocalAppData%\Electronic Arts\EA Desktop\Cache", r"%LocalAppData%\Electronic Arts\EA Desktop\Logs"],
  "EA app launcher cache and logs.",
  "Installed games are not touched.",
  "The launcher re-downloads artwork.")
r("ubisoft-cache", "Ubisoft Connect cache & logs", "Apps", 1,
  [r"%LocalAppData%\Ubisoft Game Launcher\cache", r"%LocalAppData%\Ubisoft Game Launcher\logs"],
  "Ubisoft Connect launcher cache and logs.",
  "Installed games and saves are not touched.",
  "The launcher re-downloads artwork.")
r("updater-leftovers", "App updater leftovers", "Apps", 2,
  [r"%LocalAppData%\*-updater", r"%LocalAppData%\*updater\pending", r"%LocalAppData%\SquirrelTemp"],
  "Update installers that apps downloaded and forgot to remove (Electron apps especially).",
  "The installed app stays; only the staged installer goes.",
  "The app downloads its next update when needed.")
r("old-app-versions", "Staged old app copies (.ready-*)", "Apps", 2,
  [r"%LocalAppData%\Programs\.*.ready-*"],
  "Previous copies of per-user installed apps kept after an update.",
  "Verify the current version still launches first, and close the app.",
  "Nothing if the current version is intact.", action="folder", risk="Medium")
r("google-updater-cache", "Google Updater cache", "Apps", 1,
  [r"%ProgramFiles(x86)%\Google\GoogleUpdater\crx_cache"],
  "Downloaded Chrome component packages.",
  "Chrome re-downloads components when needed.",
  "Nothing noticeable.", admin=True)
r("browser-update-downloads", "Browser updater downloads (Chrome / Edge)", "Apps", 2,
  [r"%LocalAppData%\Google\Update\Download", r"%LocalAppData%\Google\Update\Install",
   r"%LocalAppData%\Microsoft\EdgeUpdate\Download", r"%LocalAppData%\Microsoft\EdgeUpdate\Install"],
  "Browser installer packages left behind by Google Update and Edge Update.",
  "Already-installed browsers stay; the updater re-downloads if it needs a package again.",
  "Next update downloads fresh.")

# ───────────────────────────── Gaming ─────────────────────────────
r("steam-cache", "Steam cache & logs", "Gaming", 1,
  [r"%LocalAppData%\Steam\htmlcache", r"%ProgramFiles(x86)%\Steam\appcache",
   r"%ProgramFiles(x86)%\Steam\logs", r"%ProgramFiles(x86)%\Steam\dumps"],
  "Steam store browser cache, logs and crash dumps.",
  "Games and saves are untouched.",
  "Store pages reload fresh.")
r("steam-shader", "Steam shader cache", "Gaming", 2,
  [r"%ProgramFiles(x86)%\Steam\steamapps\shadercache"],
  "Precompiled shaders per game; can be many GB.",
  "Games recompile shaders; first launches stutter.",
  "Rebuilds per game as you play.")
r("steam-downloading", "Steam interrupted/pending downloads", "Gaming", 3,
  [r"%ProgramFiles(x86)%\Steam\steamapps\downloading", r"%ProgramFiles(x86)%\Steam\steamapps\temp"],
  "Parts of games Steam downloaded but hasn't finished installing.",
  "Deleting cancels those downloads — Steam has to download them again. Check Steam's Downloads page first.",
  "Steam re-downloads the missing parts.", action="folder", risk="Medium")
r("epic-cache", "Epic Games Launcher cache", "Gaming", 1,
  [r"%LocalAppData%\EpicGamesLauncher\Saved\webcache*", r"%LocalAppData%\Epic Games\Epic Online Services\Cache"],
  "Epic launcher web cache.",
  "Library and saves are untouched.",
  "The launcher reloads artwork.")
r("battlenet-cache", "Battle.net cache", "Gaming", 1,
  [r"%ProgramData%\Battle.net\Cache", r"%LocalAppData%\Battle.net\Cache"],
  "Battle.net launcher cache.",
  "Games are untouched.",
  "Artwork re-downloads.", admin=True)
r("riot-logs", "Riot Client logs & cache", "Gaming", 1,
  [r"%LocalAppData%\Riot Games\Riot Client\Logs", r"%ProgramData%\Riot Games\Metadata"],
  "Riot launcher logs and metadata.",
  "VALORANT / League installs are untouched — verify the install drive before assuming size.",
  "Logs regenerate.", admin=True)
r("nvidia-cache", "NVIDIA shader caches", "Graphics", 1,
  [r"%LocalAppData%\NVIDIA\DXCache", r"%LocalAppData%\NVIDIA\GLCache",
   r"%ProgramData%\NVIDIA Corporation\NV_Cache"],
  "Compiled shaders for NVIDIA GPUs.",
  "Regenerable; also fixes some stutter or corruption.",
  "Games recompile shaders once.", admin=True)
r("amd-cache", "AMD shader caches", "Graphics", 1,
  [r"%LocalAppData%\AMD\DxCache", r"%LocalAppData%\AMD\GLCache", r"%LocalAppData%\AMD\VkCache"],
  "Compiled shaders for AMD GPUs.",
  "Regenerable.",
  "Games recompile shaders once.")
r("intel-cache", "Intel shader cache", "Graphics", 1,
  [r"%LocalAppData%\Intel\ShaderCache", r"%LocalAppData%\D3DSCache"],
  "Compiled shaders for Intel GPUs.",
  "Regenerable.",
  "Games recompile shaders once.")
r("directx-shader", "DirectX shader cache", "Graphics", 1, [r"%LocalAppData%\D3DSCache"],
  "Compiled GPU shaders for games and apps.",
  "Regenerable cache.",
  "Games recompile shaders; brief stutter on first run.")
r("minecraft-cache", "Minecraft Launcher cache & logs", "Gaming", 1,
  [r"%AppData%\.minecraft\logs", r"%AppData%\.minecraft\crash-reports", r"%AppData%\.minecraft\webcache"],
  "Logs, crash reports and the launcher's web cache from the official Minecraft Launcher.",
  "Worlds, mods, resource packs and versions are kept.",
  "New logs are written each launch.")
r("prism-cache", "Prism / MultiMC launcher cache", "Gaming", 1,
  [r"%AppData%\PrismLauncher\metacache", r"%AppData%\PrismLauncher\cache",
   r"%AppData%\MultiMC\metacache", r"%AppData%\MultiMC\cache"],
  "Downloaded version metadata and thumbnails for Prism Launcher / MultiMC.",
  "Instances, worlds and saves are kept.",
  "The launcher re-downloads metadata.")
r("minecraft-instances", "Minecraft instances (Prism / MultiMC)", "Gaming", 3,
  [r"%AppData%\PrismLauncher\instances", r"%AppData%\MultiMC\instances"],
  "Whole game instances; near-duplicates often hide 1–2 GB each.",
  "Review per instance in Tools › Minecraft instances — worlds and saves inside are deleted with it. Keep the one you play.",
  "Deleted instance saves are gone.", action="explain", risk="High")
r("game-shader-generic", "Per-game shader pipeline caches", "Gaming", 2,
  [r"%UserProfile%\Saved Games\*\shaders\cache", r"%LocalAppData%\*\Saved\ShaderCache"],
  "Shader caches that games keep in their save folders.",
  "Regenerable.",
  "Longer first load while shaders compile.")
r("roblox-logs", "Roblox logs", "Gaming", 1, [r"%LocalAppData%\Roblox\logs"],
  "Roblox player/studio log files.",
  "History only; Roblox is unaffected.",
  "New logs are written each session.")
r("medal-old", "Medal old recorder versions", "Gaming", 2, [r"%LocalAppData%\Medal\recorder-*"],
  "Previous Medal recorder builds.",
  "Keep the current one; clips are stored elsewhere.",
  "Nothing.", action="folder", risk="Medium")

# ───────────────────────────── Developer ─────────────────────────────
r("npm-cache", "npm cache", "Developer", 1, [r"%LocalAppData%\npm-cache"],
  "Downloaded npm packages (_cacache / _npx).",
  "Packages re-download on the next install.",
  "Next installs are slower and need network.")
r("pnpm-store", "pnpm store (prune)", "Developer", 2, [],
  "pnpm's global package store.",
  "Use pnpm store prune so projects that link into the store keep working.",
  "Unreferenced packages re-download.", action="command", cmd="pnpm store prune")
r("yarn-cache", "Yarn cache", "Developer", 1,
  [r"%LocalAppData%\Yarn\Cache", r"%UserProfile%\.yarn\cache"],
  "Yarn package cache.",
  "Re-downloads on install.",
  "Slower next install.")
r("bun-cache", "Bun cache", "Developer", 1, [r"%UserProfile%\.bun\install\cache"],
  "Bun install cache.",
  "Re-downloads on install.",
  "Slower next install.")
r("pip-cache", "pip cache", "Developer", 1, [r"%LocalAppData%\pip\cache"],
  "Downloaded Python wheels.",
  "Re-downloads on install.",
  "Slower next install.")
r("poetry-cache", "Poetry cache", "Developer", 1, [r"%LocalAppData%\pypoetry\Cache"],
  "Poetry package cache (not its virtualenvs).",
  "Re-downloads on install.",
  "Slower next install.")
r("uv-cache", "uv cache (prune)", "Developer", 2, [],
  "uv's Python package cache.",
  "uv cache prune keeps recently used entries.",
  "Pruned packages re-download.", action="command", cmd="uv cache prune")
r("conda-pkgs", "Conda package cache", "Developer", 2,
  [r"%UserProfile%\miniconda3\pkgs", r"%UserProfile%\anaconda3\pkgs",
   r"%UserProfile%\miniforge3\pkgs", r"%LocalAppData%\conda\conda\pkgs"],
  "Extracted Conda packages kept after environments were created.",
  "Environments already created keep working; new environments re-download what they need. 'conda clean -a' does the same.",
  "Next environment creation downloads packages again.")
r("huggingface-cache", "Hugging Face / PyTorch model cache", "Developer", 2,
  [r"%UserProfile%\.cache\huggingface", r"%UserProfile%\.cache\torch", r"%UserProfile%\.cache\whisper"],
  "Machine-learning models downloaded by Python libraries; easily tens of GB.",
  "Models re-download the next time a script asks for them.",
  "Next use downloads the model again.")
r("ollama-models", "Ollama downloaded models", "Developer", 3, [r"%UserProfile%\.ollama\models"],
  "Large language models you pulled with Ollama (several GB each).",
  "Deleting removes the model — you'd need 'ollama pull' again. Keep the ones you use.",
  "Models must be pulled again before use.", action="folder", risk="Medium")
r("gradle-cache", "Gradle caches & daemon logs", "Developer", 2,
  [r"%UserProfile%\.gradle\caches", r"%UserProfile%\.gradle\daemon"],
  "Gradle dependency and build caches; often several GB.",
  "Re-downloads and rebuilds; keep .gradle config if you customized it.",
  "The next Android/JVM build is slow.", risk="Medium")
r("maven-repo", "Maven local repository", "Developer", 3, [r"%UserProfile%\.m2\repository"],
  "Every Maven dependency ever downloaded.",
  "Re-downloads; offline builds break until then.",
  "The next build needs network.", risk="Medium")
r("nuget-cache", "NuGet global packages", "Developer", 2, [r"%UserProfile%\.nuget\packages"],
  "Downloaded .NET packages.",
  "Restores re-download them.",
  "The next restore needs network.")
r("nuget-http-cache", "NuGet HTTP cache", "Developer", 1,
  [r"%LocalAppData%\NuGet\v3-cache", r"%LocalAppData%\NuGet\plugins-cache", r"%LocalAppData%\NuGetScratch"],
  "NuGet's HTTP response cache and scratch files.",
  "Pure cache; packages themselves are in the global packages folder.",
  "NuGet re-fetches metadata.")
r("cargo-registry", "Cargo registry cache", "Developer", 2,
  [r"%UserProfile%\.cargo\registry\cache", r"%UserProfile%\.cargo\registry\src"],
  "Downloaded Rust crates.",
  "Re-downloads on build.",
  "The next build needs network.")
r("rustup-old", "Rust toolchains", "Developer", 3, [],
  "Installed rustc versions; each can be 1–2 GB.",
  "Remove toolchains you no longer target; keep the default. Use 'rustup toolchain uninstall <name>'.",
  "A removed toolchain must be reinstalled to use.", action="command",
  cmd="rustup toolchain list", risk="Medium")
r("go-build-cache", "Go build cache", "Developer", 1, [r"%LocalAppData%\go-build"],
  "Go compiler cache.",
  "Rebuilds as needed.",
  "The next build is slower.")
r("go-mod-cache", "Go module cache", "Developer", 2, [r"%UserProfile%\go\pkg\mod"],
  "Downloaded Go modules.",
  "Re-downloads on build.",
  "The next build needs network.")
r("vscode-cache", "VS Code cache & logs", "Developer", 1,
  [r"%AppData%\Code\Cache", r"%AppData%\Code\Code Cache", r"%AppData%\Code\GPUCache",
   r"%AppData%\Code\logs", r"%AppData%\Code\Crashpad"],
  "VS Code caches and logs.",
  "Settings and extensions are untouched.",
  "First launch is slightly slower.")
r("vscode-cached-data", "VS Code cached extension data", "Developer", 2,
  [r"%AppData%\Code\CachedData", r"%AppData%\Code\CachedExtensionVSIXs"],
  "Compiled snapshots of old VS Code extension versions kept after updates.",
  "Extensions recompile their cached code on the next start.",
  "The next launch is a little slower.", risk="Medium")
r("cursor-cache", "Cursor editor cache & logs", "Developer", 1,
  [r"%AppData%\Cursor\Cache", r"%AppData%\Cursor\Code Cache", r"%AppData%\Cursor\GPUCache",
   r"%AppData%\Cursor\CachedData", r"%AppData%\Cursor\CachedExtensionVSIXs",
   r"%AppData%\Cursor\logs", r"%AppData%\Cursor\Crashpad"],
  "Cursor (VS Code fork) caches, cached extension snapshots and logs.",
  "Settings, chats and extensions are stored elsewhere.",
  "First launch is slightly slower.")
r("jetbrains-cache", "JetBrains IDE caches", "Developer", 2,
  [r"%LocalAppData%\JetBrains\*\caches", r"%LocalAppData%\JetBrains\*\log", r"%LocalAppData%\JetBrains\*\index"],
  "IntelliJ / PyCharm / WebStorm and friends caches, logs and indexes per version.",
  "Indexes rebuild; settings and projects are kept.",
  "The first open re-indexes (can take a while).")
r("android-sdk", "Android emulator images & virtual devices", "Developer", 3,
  [r"%LocalAppData%\Android\Sdk\system-images", r"%UserProfile%\.android\avd"],
  "Emulator system images and virtual devices; each image is gigabytes.",
  "Delete images/AVDs you no longer test on via Android Studio's SDK Manager / Device Manager.",
  "The emulator has to be recreated or re-downloaded.", action="explain", risk="Medium")
r("playwright-browsers", "Playwright / Puppeteer browsers", "Developer", 2,
  [r"%LocalAppData%\ms-playwright", r"%UserProfile%\.cache\puppeteer"],
  "Downloaded Chromium / Firefox / WebKit builds per version.",
  "Old version folders are pure waste; the current one re-downloads with 'playwright install'.",
  "Tests need a re-download first.")
r("docker-prune", "Docker images, containers & build cache", "Developer", 3, [],
  "Dangling images, stopped containers, build cache and unused volumes — use Tools › Docker to review sizes first.",
  "Volumes can hold real data. Review 'docker system df' before pruning.",
  "Removed images must be pulled or rebuilt.", action="command", risk="High",
  cmd="docker system df")
r("docker-logs", "Docker Desktop logs", "Developer", 1,
  [r"%LocalAppData%\Docker\log", r"%AppData%\Docker\logs"],
  "Docker Desktop engine and VM log files.",
  "History only; containers and images are untouched.",
  "New logs are written as Docker runs.")
r("wsl-data", "WSL Linux disks (ext4.vhdx)", "Developer", 3,
  [r"%LocalAppData%\wsl", r"%LocalAppData%\Packages\*\LocalState\ext4.vhdx"],
  "Linux filesystems stored as vhdx files; they grow but rarely shrink on their own.",
  "Unregistering deletes the whole distro. Compacting the vhdx in Tools › WSL reclaims free space safely.",
  "The distro is gone if unregistered.", action="explain", risk="High")
r("unity-cache", "Unity package cache", "Developer", 2,
  [r"%LocalAppData%\Unity\cache", r"%AppData%\Unity\cache"],
  "Unity package/asset cache.",
  "Re-downloads packages.",
  "The next project open is slower.")
r("unity-asset-store", "Unity Asset Store downloads", "Developer", 3,
  [r"%AppData%\Unity\Asset Store-5.x", r"%AppData%\Unity\Asset Store-4.x"],
  "Asset Store packages you downloaded; projects that use them reference these files.",
  "Only delete assets you no longer use in any project — projects using them lose the package.",
  "Assets must be re-downloaded from the Asset Store.", action="folder", risk="High")
r("unreal-ddc", "Unreal Derived Data Cache", "Developer", 2,
  [r"%LocalAppData%\UnrealEngine\Common\DerivedDataCache"],
  "Cooked asset cache; can be tens of GB.",
  "Regenerates per project.",
  "Long shader/asset rebuild on the next open.")

# ───────────────────────────── Creative ─────────────────────────────
r("adobe-cache", "Adobe media cache", "Creative", 2,
  [r"%AppData%\Adobe\Common\Media Cache Files", r"%AppData%\Adobe\Common\Media Cache"],
  "Premiere / After Effects preview and audio cache; often 10+ GB.",
  "Regenerates; project files are untouched.",
  "Timelines re-render previews.")
r("davinci-cache", "DaVinci Resolve cache", "Creative", 2,
  [r"%LocalAppData%\Blackmagic Design\DaVinci Resolve\CacheClip",
   r"%AppData%\Blackmagic Design\DaVinci Resolve\logs"],
  "Resolve render cache and logs.",
  "Regenerates.",
  "Timelines re-render.")
r("blender-cache", "Blender cache", "Creative", 1,
  [r"%LocalAppData%\Blender Foundation\Blender\*\cache"],
  "Blender temporary and cache data.",
  "Regenerates.",
  "Nothing important.")
r("obs-logs", "OBS logs & crash reports", "Creative", 1,
  [r"%AppData%\obs-studio\logs", r"%AppData%\obs-studio\crashes"],
  "OBS session logs and crash reports.",
  "History only.",
  "New logs are written each session.")

# ───────────────────────────── Your files ─────────────────────────────
r("downloads-installers", "Old installers in Downloads", "Your files", 2,
  [r"%UserProfile%\Downloads\*.exe", r"%UserProfile%\Downloads\*.msi",
   r"%UserProfile%\Downloads\*.iso", r"%UserProfile%\Downloads\*.zip"],
  "Setup files and ISO/ZIP archives in Downloads older than 30 days.",
  "Review each one — this is your data, not cache.",
  "Re-download if you need one again.", action="folder", age=30, risk="Medium")
r("other-profiles", "Other users' caches", "Windows", 3,
  [r"%SystemDrive%\Users\*\AppData\Local\Google\Chrome\User Data\*\Cache",
   r"%SystemDrive%\Users\*\AppData\Local\Microsoft\Edge\User Data\component_crx_cache",
   r"%SystemDrive%\Users\*\AppData\Local\Temp"],
  "Browser and temp caches in other Windows accounts (family PCs).",
  "Ask whose account it is first; caches only, never documents.",
  "Their browsers rebuild caches.", admin=True, risk="Medium")

# ───────────────────────────── Explain-only (no delete path) ─────────────────────────────
r("pagefile", "Pagefile (virtual memory)", "Explain only", 4, [r"%SystemDrive%\pagefile.sys"],
  "Overflow memory Windows uses when RAM fills up; often 8–16 GB.",
  "NOT junk. Shrinking can crash apps and games under memory pressure. Only resize it via System › Advanced › Performance with a reason.",
  "—", action="explain", risk="High")
r("swapfile", "Swapfile (modern app memory)", "Explain only", 4, [r"%SystemDrive%\swapfile.sys"],
  "Small swap file Windows uses for Store/UWP apps.",
  "NOT junk — Windows manages it automatically and it is normally only a few MB.",
  "—", action="explain")
r("hiberfil", "Hibernation file (hiberfil.sys)", "Explain only", 4, [],
  "RAM image for hibernate and Fast Startup; roughly 40% of your RAM size.",
  "Deleting it by hand is impossible while in use. 'powercfg /hibernate off' turns off hibernate AND Fast Startup.",
  "—", action="command", admin=True, risk="Medium", cmd="powercfg /hibernate off")
r("winsxs", "WinSxS component store", "Explain only", 4, [r"%SystemRoot%\WinSxS"],
  "Every Windows component version; looks huge because most 'files' are hardlinks.",
  "Never delete by hand — it breaks servicing and repair. Use the DISM cleanup rule instead.",
  "—", action="explain", risk="High")
r("installer-cache", "Windows Installer cache", "Explain only", 4, [r"%SystemRoot%\Installer"],
  "Cached MSI/MSP packages used for repair, update and uninstall.",
  "Deleting breaks uninstallers. Tools › Installer orphans can find MSI files no installed product references and move them to a backup folder.",
  "—", action="explain", admin=True, risk="High")
r("driverstore-repository", "Driver store (FileRepository)", "Explain only", 4,
  [r"%SystemRoot%\System32\DriverStore\FileRepository"],
  "Every installed driver package Windows keeps for each device.",
  "Never delete by hand. Use 'pnputil /enum-drivers' and remove only old versions you don't need.",
  "—", action="explain", admin=True, risk="High")
r("package-cache", "ProgramData Package Cache", "Explain only", 4, [r"%ProgramData%\Package Cache"],
  "Installer cache for repair and uninstall of many apps (Visual Studio, runtimes, …).",
  "Deleting can break repair/uninstall; only remove for apps you have already uninstalled.",
  "—", action="explain", admin=True)
r("mft", "NTFS metadata ($MFT etc.)", "Explain only", 4, [r"%SystemDrive%\$MFT"],
  "The filesystem's own index.",
  "Part of NTFS; not deletable and shrinks only by reformatting.",
  "—", action="explain")
r("cloud-placeholders", "Cloud-only placeholder files", "Cloud", 4, [],
  "OneDrive/Drive files that look huge but take almost no local space.",
  "Deleting frees almost nothing and may delete the cloud copy too.",
  "—", action="explain")
r("registry-cleaner", "Registry 'cleaners'", "Explain only", 4, [],
  "Registry entries are kilobytes; cleaning them frees no meaningful space.",
  "Excluded on purpose: high breakage risk, zero space benefit.",
  "—", action="explain", risk="High")
r("restore-points", "System Restore points", "Explain only", 4, [],
  "Snapshots for rolling Windows back; can quietly take 10+ GB.",
  "Deleting them removes your safety net. Better: cap the size or keep the latest — see Tools › Restore point.",
  "—", action="command", admin=True, risk="High", cmd="vssadmin list shadowstorage")
r("large-files", "Large files finder", "Your files", 4, [],
  "Every file over a size you pick, anywhere on the drive.",
  "Open the Large files page — you review each file yourself; nothing is auto-selected.",
  "—", action="explain", risk="Medium")
r("duplicates", "Duplicate files (hash-verified)", "Your files", 4, [],
  "Byte-identical copies found by content hash, not just by name.",
  "Open the Duplicates page — keep one copy of each group; nothing is auto-deleted.",
  "—", action="explain", risk="Medium")

os.makedirs("src/ClearDrive.Core", exist_ok=True)
with open("src/ClearDrive.Core/catalog.json", "w", encoding="utf-8") as f:
    json.dump(R, f, indent=1, ensure_ascii=False)
print(len(R), "rules")
