using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClearDrive.Core;

public static class History
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static void Save(CleanReport report)
    {
        try
        {
            Directory.CreateDirectory(Env.HistoryDir);
            string json = JsonSerializer.Serialize(report, Opts);
            string file = Path.Combine(Env.HistoryDir, $"clean-{report.Started:yyyyMMdd-HHmmss-fff}.json");
            File.WriteAllText(file, json);
            File.WriteAllText(Path.Combine(Env.DataDir, "last-report.json"), json);
        }
        catch { /* history is a convenience; never fail a clean over it */ }
    }

    public static List<CleanReport> List(int max = 100)
    {
        var list = new List<CleanReport>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(Env.HistoryDir, "clean-*.json")
                         .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase).Take(max))
            {
                try
                {
                    var r = JsonSerializer.Deserialize<CleanReport>(File.ReadAllText(file), Opts);
                    if (r != null) list.Add(r);
                }
                catch { /* skip a broken history file */ }
            }
        }
        catch { }
        return list;
    }
}
