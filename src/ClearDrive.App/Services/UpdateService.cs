using System.IO.Compression;
using System.Text;

namespace ClearDrive.App.Services;

/// <summary>App-side glue for the opt-in update check: download + verify, then hand off to a detached helper.</summary>
public static class UpdateService
{
    public static bool IsPortableCopy => !Integration.IsInstalledCopy();

    /// <summary>Checks GitHub for a newer release. Never throws: offline/network failures come back as Error.</summary>
    public static async Task<(UpdateInfo? Info, string? Error)> CheckAsync()
    {
        try
        {
            var info = await Updates.CheckAsync(Env.Version);
            return (info, null);
        }
        catch (Exception ex)
        {
            return (null, Describe(ex));
        }
    }

    public static string Describe(Exception ex)
    {
        if (ex is InvalidDataException or InvalidOperationException) return ex.Message;
        if (ex is System.Net.Http.HttpRequestException or TaskCanceledException or TimeoutException)
            return "Could not reach GitHub. Check your internet connection and try again.";
        if (ex is IOException) return "Could not save the download: " + ex.Message;
        return ex.Message;
    }

    /// <summary>Downloads the update (installer or portable zip) and verifies it against SHA256SUMS.txt.</summary>
    public static Task<string> PrepareAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken ct)
        => Updates.DownloadVerifiedAsync(info, IsPortableCopy, progress, ct);

    /// <summary>Extracts the new ClearDrive.exe and README.txt from a verified portable zip.</summary>
    public static string ExtractPortable(string zipPath, string version)
    {
        string dir = Path.Combine(Updates.UpdatesDir, "staged-" + version);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            foreach (var e in zip.Entries)
            {
                string name = e.FullName.Replace('\\', '/');
                string? target = name.EndsWith("/ClearDrive.exe", StringComparison.OrdinalIgnoreCase) ? "ClearDrive.exe"
                    : name.EndsWith("/README.txt", StringComparison.OrdinalIgnoreCase) ? "README.txt"
                    : null;
                if (target == null) continue;
                e.ExtractToFile(Path.Combine(dir, target), overwrite: true);
            }
        }
        string exe = Path.Combine(dir, "ClearDrive.exe");
        if (!File.Exists(exe))
            throw new InvalidDataException("The update zip did not contain ClearDrive.exe, so nothing was installed.");
        return exe;
    }

    /// <summary>
    /// Starts a hidden PowerShell helper that waits for this process to exit, installs the staged
    /// update and reopens ClearDrive. Installed copies run the silent per-user installer with the
    /// user's current shortcut/PATH/autostart choices; portable copies replace the exe in place.
    /// </summary>
    public static void LaunchInstaller(UpdateInfo info, string stagedPath)
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("ClearDrive could not find its own executable.");
        string dir = Path.GetDirectoryName(exe) ?? "";
        string script;

        if (IsPortableCopy)
        {
            string newReadme = Path.Combine(Path.GetDirectoryName(stagedPath)!, "README.txt");
            string oldReadme = Path.Combine(dir, "README.txt");
            script = $$"""
                Start-Sleep -Seconds 2
                try {
                    Copy-Item -LiteralPath '{{Q(stagedPath)}}' -Destination '{{Q(exe)}}' -Force -ErrorAction Stop
                    if (Test-Path -LiteralPath '{{Q(newReadme)}}') { Copy-Item -LiteralPath '{{Q(newReadme)}}' -Destination '{{Q(oldReadme)}}' -Force -ErrorAction SilentlyContinue }
                    Start-Process -FilePath '{{Q(exe)}}'
                } catch {
                    Start-Process '{{Q(info.ReleaseUrl)}}'
                }
                """;
        }
        else
        {
            // Keep exactly the integration the user chose today instead of the installer defaults.
            var st = Integration.Detect();
            var tasks = new List<string>();
            if (st.DesktopShortcut) tasks.Add("desktopicon");
            if (st.UserPath) tasks.Add("addtopath");
            if (st.AutoStart) tasks.Add("autostart");
            string taskArg = string.Join(",", tasks);
            script = $$"""
                Start-Sleep -Seconds 2
                try {
                    $a = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/DIR="{{Q(dir)}}"','/TASKS="{{Q(taskArg)}}"')
                    Start-Process -FilePath '{{Q(stagedPath)}}' -ArgumentList $a -Wait
                } catch { }
                if (Test-Path -LiteralPath '{{Q(exe)}}') { Start-Process -FilePath '{{Q(exe)}}' } else { Start-Process '{{Q(info.ReleaseUrl)}}' }
                """;
        }

        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        try
        {
            var p = Process.Start(new ProcessStartInfo("powershell.exe",
                $"-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand {encoded}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetTempPath(),
            });
            if (p == null) throw new InvalidOperationException("The update helper did not start.");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("The update could not be started: " + ex.Message, ex);
        }
    }

    private static string Q(string s) => s.Replace("'", "''");
}
