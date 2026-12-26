ClearDrive 1.0.1 — Portable
============================

Free up space on your C: drive, with a plain-language explanation for every category.

This folder is the portable copy: just run ClearDrive.exe. Nothing is installed,
and nothing is written outside your own user profile. Scanning and cleaning work
fully offline; the only time the app goes online is its update check against
GitHub when the window opens (on by default, and you can turn it off in
Settings). You can put the folder on a USB stick or move it wherever you like.


WHAT'S DIFFERENT FROM THE INSTALLER
-----------------------------------
The installer adds a Start Menu folder, a desktop shortcut, a PATH entry and tray
autostart for you. The portable copy changes nothing in Windows until you ask it to.

Open ClearDrive, go to Settings, and use the "WINDOWS INTEGRATION" card to turn on
any of these — each is one tick, needs no administrator rights, and can be unticked
again at any time:

  * Start with Windows — runs ClearDrive in the tray and warns when free space is low
  * Desktop shortcut
  * Start menu shortcut
  * Add ClearDrive to PATH — then type  ClearDrive --scan  in any new terminal

Shortcuts and startup always point at the folder ClearDrive.exe is in now, so run
it from where you want to keep it before turning these on.

To remove the portable copy completely: untick everything in that card, then delete
this folder. Your settings and clean history live in
%LocalAppData%\ClearDrive and can be deleted too if you want a clean slate.


WHAT IT DOES
------------
1. Scan     Measures real allocated size (hardlinks counted once, cloud-only files
            excluded) and shows where the space went.
2. Explain  Every category says what it is, why it is safe or what the catch is,
            and what happens after cleaning.
3. Tier     Safe (temp, caches, Recycle Bin — pre-selected), Deep, Extreme (extra
            warnings), and Explain-only items that can never be deleted by ClearDrive.
4. Verify   Reports the free space Windows actually measured after cleaning.

Space map, Large files and Duplicates share one fast index. If WizTree is installed
on the PC, ClearDrive uses it to index a whole drive in seconds; otherwise it falls
back to its own walker. Duplicates hides copies that belong to installed software
or app data until you ask to see them. Large files and the installer-cache tool only
move things to the Recycle Bin or to a restorable backup folder — never a hard delete.


COMMAND LINE
------------
  ClearDrive.exe --scan [--tier N]
  ClearDrive.exe --clean --tier N --yes [--dry-run] [--recycle]
  ClearDrive.exe --tray
  ClearDrive.exe --integrate desktop,startmenu,path,autostart
  ClearDrive.exe --unintegrate all

--clean without --yes only scans and prints what it found; nothing is deleted.
JSON reports go to %LocalAppData%\ClearDrive.


REQUIREMENTS & NOTES
--------------------
* Windows 10 or 11, 64-bit. No .NET runtime or other download needed.
* ClearDrive starts as a standard user; it asks for administrator permission only
  when something you chose needs it (whole-drive WizTree scan, system tools).
* This build is not code-signed, so Windows SmartScreen may show a "Windows
  protected your PC" notice the first time. Choose "More info" -> "Run anyway".
* ClearDrive has no telemetry and no registry cleaner, RAM booster or scare
  tactics. The only network use is the optional update check to GitHub (Settings
  -> Updates); an update only installs after you accept it and its SHA-256
  checksum matches the one published with the release.

Source code, issues and newer releases:
https://github.com/Sid954/ClearDrive
