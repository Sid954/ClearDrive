using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace ClearDrive.Core;

public static class ProcessRunner
{
    public static (int exitCode, string output) Run(string exe, string args, int timeoutMs = 20000, Encoding? encoding = null)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            if (encoding != null)
            {
                psi.StandardOutputEncoding = encoding;
                psi.StandardErrorEncoding = encoding;
            }
            using var p = Process.Start(psi);
            if (p == null) return (-1, "");
            var so = p.StandardOutput.ReadToEndAsync();
            var se = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return (-1, "Timed out.");
            }
            return (p.ExitCode, (so.Result + "\n" + se.Result).Trim());
        }
        catch (Win32Exception ex) { return (-1, ex.Message); }
        catch (Exception ex) { return (-1, ex.Message); }
    }

    /// <summary>Runs a PowerShell script (optionally elevated via UAC) and returns its combined output.</summary>
    public static string RunPowerShell(string script, int timeoutSeconds = 60, bool elevate = false)
    {
        string dir = Path.Combine(Path.GetTempPath(), "ClearDrive");
        Directory.CreateDirectory(dir);
        string id = Guid.NewGuid().ToString("N");
        string ps1 = Path.Combine(dir, $"task-{id}.ps1");
        string outFile = Path.Combine(dir, $"task-{id}.txt");
        try
        {
            File.WriteAllText(ps1, "$ErrorActionPreference='Continue'\n[Console]::OutputEncoding=[Text.Encoding]::UTF8\n" + script,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            if (!elevate || Env.IsAdmin)
            {
                var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{ps1}\"")
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                using var p = Process.Start(psi);
                if (p == null) return "ERR: could not start PowerShell.";
                var so = p.StandardOutput.ReadToEndAsync();
                var se = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutSeconds * 1000))
                {
                    try { p.Kill(true); } catch { }
                    return "ERR: task timed out.";
                }
                return (so.Result + "\n" + se.Result).Trim();
            }

            string cmd = $"& '{ps1.Replace("'", "''")}' *> '{outFile.Replace("'", "''")}'";
            var ep = new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -Command \"{cmd}\"")
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var epProc = Process.Start(ep);
            if (epProc == null) return "ERR: could not start PowerShell as administrator.";
            if (!epProc.WaitForExit(timeoutSeconds * 1000))
                return "ERR: the elevated task is taking longer than expected.";
            return File.Exists(outFile) ? File.ReadAllText(outFile).Trim() : "";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return "ERR: administrator permission was cancelled.";
        }
        catch (Exception ex) { return "ERR: " + ex.Message; }
        finally
        {
            try { File.Delete(ps1); } catch { }
            try { File.Delete(outFile); } catch { }
        }
    }
}

// ───────────────────────────── System Restore ─────────────────────────────

public static class RestorePointTool
{
    public static (bool ok, string message) Create(string description = "ClearDrive: before cleanup")
    {
        string desc = description.Replace("'", "''");
        string script = $@"
try {{
  Checkpoint-Computer -Description '{desc}' -RestorePointType 'MODIFY_SETTINGS'
  'CLEARDRIVE_OK Restore point created.'
}} catch {{
  'ERR: ' + $_.Exception.Message
}}";
        string output = ProcessRunner.RunPowerShell(script, 180, elevate: true);
        bool ok = output.Contains("CLEARDRIVE_OK");
        string msg = output.Replace("CLEARDRIVE_OK", "").Trim();
        if (!ok && msg.Contains("frequency", StringComparison.OrdinalIgnoreCase))
            msg = "Windows allows one restore point per 24 hours. Try again later or skip this step.";
        if (string.IsNullOrWhiteSpace(msg)) msg = ok ? "Restore point created." : "No output from Windows.";
        return (ok, msg);
    }

    public static string? Latest()
    {
        string script = @"try {
  $p = Get-ComputerRestorePoint -ErrorAction Stop | Sort-Object CreationTime -Descending | Select-Object -First 1
  if ($p) { $p.CreationTime.ToString('yyyy-MM-dd HH:mm') } else { 'NONE' }
} catch { 'ERR' }";
        string output = ProcessRunner.RunPowerShell(script, 30, elevate: !Env.IsAdmin);
        var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault(l => !l.StartsWith("ERR"));
        if (string.IsNullOrWhiteSpace(line) || line == "NONE" || line.Contains("ERR")) return null;
        return line;
    }
}

// ───────────────────────────── WSL ─────────────────────────────

public sealed class WslDistro
{
    public string Name { get; init; } = "";
    public string BasePath { get; init; } = "";
    public string VhdxPath { get; init; } = "";
    public long SizeBytes { get; set; }
    public string State { get; set; } = "";
    public bool IsDefault { get; set; }
    public bool HasVhdx => SizeBytes > 0 && File.Exists(VhdxPath);
    public string SizeText => Format.Bytes(SizeBytes);
}

public static class WslTool
{
    public static List<WslDistro> List()
    {
        var states = QueryStates();
        var list = new List<WslDistro>();
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
            if (root == null) return list;
            foreach (var sid in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(sid);
                if (k == null) continue;
                string name = k.GetValue("DistributionName") as string ?? "";
                string basePath = (k.GetValue("BasePath") as string ?? "").Replace(@"\\?\", "");
                if (name.Length == 0) continue;
                string vhdx = Path.Combine(basePath, "ext4.vhdx");
                long size = 0;
                try { if (File.Exists(vhdx)) size = new FileInfo(vhdx).Length; } catch { }
                var d = new WslDistro { Name = name, BasePath = basePath, VhdxPath = vhdx, SizeBytes = size };
                if (states.TryGetValue(name, out var st)) { d.State = st.state; d.IsDefault = st.isDefault; }
                list.Add(d);
            }
        }
        catch { }
        return list.OrderByDescending(d => d.SizeBytes).ToList();
    }

    private static Dictionary<string, (string state, bool isDefault)> QueryStates()
    {
        var map = new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var psi = new ProcessStartInfo("wsl.exe", "-l -v")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = true, StandardOutputEncoding = Encoding.Unicode, StandardErrorEncoding = Encoding.Unicode,
            };
            using var p = Process.Start(psi);
            if (p == null) return map;
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            foreach (var raw in output.Split('\n'))
            {
                var line = raw.Trim('\r', ' ', '\t', '\0');
                if (line.Length == 0 || line.StartsWith("NAME", StringComparison.OrdinalIgnoreCase)) continue;
                bool isDefault = line.StartsWith('*');
                if (isDefault) line = line[1..].Trim();
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3) continue;
                string state = parts[^2];
                string name = string.Join(' ', parts[..^2]);
                map[name] = (state, isDefault);
            }
        }
        catch { }
        return map;
    }

    public static (bool ok, string output) Compact(WslDistro distro)
    {
        if (!distro.HasVhdx) return (false, "No ext4.vhdx found for this distribution.");
        string vhdx = distro.VhdxPath.Replace("'", "''");
        string script = $@"
try {{
  & wsl.exe --shutdown | Out-Null
  Start-Sleep -Seconds 3
  $dp = Join-Path $env:TEMP ('cleardrive-diskpart-' + [guid]::NewGuid().ToString('N') + '.txt')
  @'
select vdisk file=""{vhdx}""
attach vdisk readonly
compact vdisk
detach vdisk
'@ | Set-Content -Path $dp -Encoding ASCII
  $out = & diskpart.exe /s $dp 2>&1 | Out-String
  Remove-Item $dp -ErrorAction SilentlyContinue
  $out.Trim()
  if ($LASTEXITCODE -eq 0) {{ 'CLEARDRIVE_OK Compact finished.' }} else {{ 'ERR: diskpart exited with code ' + $LASTEXITCODE }}
}} catch {{
  'ERR: ' + $_.Exception.Message
}}";
        string output = ProcessRunner.RunPowerShell(script, 900, elevate: true);
        bool ok = output.Contains("CLEARDRIVE_OK");
        return (ok, output.Replace("CLEARDRIVE_OK", "").Trim());
    }
}

// ───────────────────────────── Docker ─────────────────────────────

public sealed class DockerRow
{
    public string Type { get; init; } = "";
    public string TotalCount { get; init; } = "";
    public string Active { get; init; } = "";
    public string Size { get; init; } = "";
    public string Reclaimable { get; init; } = "";
    public long ReclaimableBytes { get; init; }
}

public sealed class DockerUsage
{
    public bool Available { get; set; }
    public string Message { get; set; } = "";
    public List<DockerRow> Rows { get; set; } = new();
    public long ReclaimableBytes => Rows.Sum(r => r.ReclaimableBytes);
}

public static class DockerTool
{
    public static DockerUsage GetUsage()
    {
        var usage = new DockerUsage();
        var (code, output) = ProcessRunner.Run("docker.exe", "system df --format \"{{json .}}\"", 20000);
        if (code != 0)
        {
            usage.Message = code == -1
                ? "Docker Desktop was not found or is not running. Start Docker Desktop and refresh."
                : (string.IsNullOrWhiteSpace(output) ? "Docker is not responding." : output.Split('\n')[0].Trim());
            return usage;
        }
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!line.StartsWith('{')) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                string Get(string key) => doc.RootElement.TryGetProperty(key, out var v) ? v.GetString() ?? "" : "";
                string reclaim = Get("Reclaimable");
                usage.Rows.Add(new DockerRow
                {
                    Type = Get("Type"), TotalCount = Get("TotalCount"), Active = Get("Active"),
                    Size = Get("Size"), Reclaimable = reclaim, ReclaimableBytes = ParseDockerSize(reclaim),
                });
            }
            catch { }
        }
        usage.Available = usage.Rows.Count > 0;
        if (!usage.Available) usage.Message = "Docker returned no usage data.";
        return usage;
    }

    public static (bool ok, string output) RunPrune(string kind)
    {
        string args = kind switch
        {
            "builder" => "builder prune -f",
            "images" => "image prune -a -f",
            "volumes" => "volume prune -f",
            _ => "system prune -f",
        };
        var (code, output) = ProcessRunner.Run("docker.exe", args, 180000);
        return (code == 0, string.IsNullOrWhiteSpace(output) ? (code == 0 ? "Done." : "Docker did not respond.") : output);
    }

    private static long ParseDockerSize(string s)
    {
        // "1.24GB (40%)" or "0B"
        s = (s ?? "").Trim();
        int sp = s.IndexOf(" (", StringComparison.Ordinal);
        if (sp > 0) s = s[..sp];
        s = s.Replace(" ", "");
        int i = 0;
        while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.' || s[i] == ',')) i++;
        if (i == 0) return 0;
        if (!double.TryParse(s[..i].Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return 0;
        string unit = s[i..].ToUpperInvariant();
        double mult = unit switch
        {
            "B" => 1d,
            "KB" or "KIB" => 1024d,
            "MB" or "MIB" => 1024d * 1024,
            "GB" or "GIB" => 1024d * 1024 * 1024,
            "TB" or "TIB" => 1024d * 1024 * 1024 * 1024,
            _ => 1d,
        };
        return (long)(v * mult);
    }
}


// ───────────────────────────── Minecraft / Prism instances ─────────────────────────────

public sealed class GameInstance
{
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public string Launcher { get; init; } = "";
    public long Allocated { get; set; }
    public long Logical { get; set; }
    public long Files { get; set; }
    public DateTime LastPlayed { get; set; }
    public int Worlds { get; set; }
    public long WorldsBytes { get; set; }
    public int Mods { get; set; }
    public bool IsNewest { get; set; }
    public bool HasSaves => Worlds > 0;
    public string SizeText => Format.Bytes(Allocated);
    public string LastPlayedText => Format.When(LastPlayed);
    public string WorldsText => Worlds == 0 ? "No worlds" : $"{Worlds} world{(Worlds == 1 ? "" : "s")} · {Format.Bytes(WorldsBytes)}";
}

public static class MinecraftTool
{
    public static List<GameInstance> List(CancellationToken ct = default)
    {
        var launchers = new (string name, string path)[]
        {
            ("Prism Launcher", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PrismLauncher", "instances")),
            ("MultiMC", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MultiMC", "instances")),
            ("PolyMC", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PolyMC", "instances")),
        };

        var result = new List<GameInstance>();
        foreach (var (launcher, root) in launchers)
        {
            if (!Directory.Exists(root)) continue;
            IEnumerable<string> dirs;
            try { dirs = Directory.EnumerateDirectories(root); }
            catch { continue; }

            foreach (var dir in dirs)
            {
                ct.ThrowIfCancellationRequested();
                string gameDir = new[] { Path.Combine(dir, "minecraft"), Path.Combine(dir, ".minecraft"), dir }.FirstOrDefault(Directory.Exists) ?? dir;
                var m = FastMeasure.Measure(dir, 0, new DedupeSet(), ct);

                string saves = Path.Combine(gameDir, "saves");
                int worlds = 0;
                long worldBytes = 0;
                DateTime last = DateTime.MinValue;
                if (Directory.Exists(saves))
                {
                    try
                    {
                        foreach (var w in Directory.EnumerateDirectories(saves))
                        {
                            worlds++;
                            var wm = FastMeasure.Measure(w, 0, new DedupeSet(), ct);
                            worldBytes += wm.Allocated;
                            var wt = Directory.GetLastWriteTimeUtc(w);
                            if (wt > last) last = wt;
                            try
                            {
                                foreach (var f in Directory.EnumerateFiles(w, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                                {
                                    var ft = File.GetLastWriteTimeUtc(f);
                                    if (ft > last) last = ft;
                                }
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
                if (last == DateTime.MinValue)
                {
                    try { last = Directory.GetLastWriteTimeUtc(dir); } catch { last = DateTime.UnixEpoch; }
                }

                int mods = 0;
                string modsDir = Path.Combine(gameDir, "mods");
                try { if (Directory.Exists(modsDir)) mods = Directory.EnumerateFiles(modsDir, "*.jar").Count(); } catch { }

                result.Add(new GameInstance
                {
                    Name = Path.GetFileName(dir), Path = dir, Launcher = launcher,
                    Allocated = m.Allocated, Logical = m.Logical, Files = m.Files,
                    LastPlayed = DateTime.SpecifyKind(last, DateTimeKind.Utc).ToLocalTime(),
                    Worlds = worlds, WorldsBytes = worldBytes, Mods = mods,
                });
            }
        }

        foreach (var group in result.GroupBy(r => r.Launcher))
        {
            var newest = group.OrderByDescending(i => i.LastPlayed).FirstOrDefault();
            if (newest != null && group.Count() > 1) newest.IsNewest = true;
        }
        return result.OrderByDescending(i => i.Allocated).ToList();
    }
}
