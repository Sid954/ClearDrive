namespace ClearDrive.Core;

/// <summary>
/// Decides which duplicate groups are not plain user content (installed software, program files,
/// app data) and which copy in a group is the safest one to keep.
///
/// Nothing here ever deletes or ticks anything on its own: the classification only controls
/// what is shown by default, and the keep-suggestion only decides which single copy starts
/// unticked. The user always sees the full path of every copy before anything is moved.
/// </summary>
public static class DupSense
{
    // Folders that hold installed programs, build output or package caches rather than documents.
    private static readonly string[] SoftwareSegments =
    {
        @"\program files\", @"\program files (x86)\", @"\windowsapps\", @"\windows\", @"\programdata\",
        @"\appdata\local\programs\", @"\appdata\local\packages\",
        @"\steamapps\", @"\epic games\", @"\gog games\", @"\ubisoft game launcher\",
        @"\node_modules\", @"\site-packages\", @"\dist-packages\", @"\.venv\", @"\venv\", @"\vendor\",
        @"\.nuget\", @"\.cargo\", @"\.gradle\", @"\.m2\", @"\go\pkg\mod\", @"\.git\", @"\.vscode\extensions\",
        @"\.vs\", @"\packages\", @"\obj\", @"\bin\debug\", @"\bin\release\",
    };

    // File types that belong to software, installers or build output.
    private static readonly string[] SoftwareSuffixes =
    {
        ".dll", ".exe", ".sys", ".ocx", ".drv", ".cpl", ".mui", ".pdb", ".lib", ".node", ".pyd",
        ".winmd", ".cat", ".jar", ".class", ".so", ".a", ".o", ".pak", ".asar",
        ".deps.json", ".runtimeconfig.json", ".msi", ".msp", ".msix", ".appx",
    };

    private static readonly string[] UserContentSegments =
    {
        @"\desktop\", @"\documents\", @"\pictures\", @"\videos\", @"\music\", @"\downloads\",
        @"\onedrive\", @"\dropbox\", @"\google drive\", @"\icloud drive\", @"\saved games\",
        @"\favorites\", @"\contacts\", @"\searches\", @"\links\",
    };

    private static readonly string[] FavouriteSegments =
    {
        @"\desktop\", @"\documents\", @"\pictures\", @"\videos\", @"\music\",
    };

    private static readonly string[] CacheWords = { "cache", "temporary", "tmp" };
    private static readonly string[] CopyFolderWords = { "copy", "backup", "old", "duplicate" };

    private static string Slash(string path) => "\\" + path.Replace('/', '\\').TrimStart('\\');

    /// <summary>True when the path is under a program, Windows, package or build-output folder, or is a program file type.</summary>
    public static bool IsSoftware(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        string p = Slash(path);

        int slash = p.LastIndexOf('\\');
        string file = slash >= 0 ? p[(slash + 1)..] : p;
        foreach (var suffix in SoftwareSuffixes)
            if (file.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return true;

        foreach (var seg in SoftwareSegments)
            if (p.Contains(seg, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>True when the path is app data outside Temp (settings, profiles, local stores).</summary>
    public static bool IsAppData(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        string p = Slash(path);
        if (p.Contains(@"\appdata\local\temp\", StringComparison.OrdinalIgnoreCase)) return false;
        return p.Contains(@"\appdata\local\", StringComparison.OrdinalIgnoreCase)
            || p.Contains(@"\appdata\roaming\", StringComparison.OrdinalIgnoreCase)
            || p.Contains(@"\appdata\locallow\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A duplicate group is hidden by default when any copy looks like software or app data.</summary>
    public static bool IsHiddenGroup(IEnumerable<DuplicateFile> files)
    {
        foreach (var f in files)
            if (IsSoftware(f.Path) || IsAppData(f.Path)) return true;
        return false;
    }

    private static bool InUserProfile(string p) => p.Contains(@"\users\", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsAnySegment(string path, string[] segments)
    {
        foreach (var seg in segments)
            if (path.Contains(seg, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool InTemp(string p) =>
        p.Contains(@"\appdata\local\temp\", StringComparison.OrdinalIgnoreCase) ||
        p.Contains(@"\temp\", StringComparison.OrdinalIgnoreCase) ||
        p.Contains(@"\tmp\", StringComparison.OrdinalIgnoreCase);

    private static bool InCache(string folder)
    {
        foreach (var part in folder.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var w in CacheWords)
                if (part.Contains(w, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>Filename looks like a copy: "report (1).pdf", "report - Copy.docx", "copy of notes.txt".</summary>
    public static bool HasCopyMarkerInName(string fileName)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName).Trim().ToLowerInvariant();
        if (stem.StartsWith("copy of ", StringComparison.Ordinal)) return true;
        if (stem.EndsWith(" copy", StringComparison.Ordinal) || stem.EndsWith("-copy", StringComparison.Ordinal) ||
            stem.EndsWith("_copy", StringComparison.Ordinal) || stem.EndsWith("(copy)", StringComparison.Ordinal) ||
            stem.EndsWith(" copy 2", StringComparison.Ordinal) || stem.EndsWith(" duplicate", StringComparison.Ordinal) ||
            stem.EndsWith(" dup", StringComparison.Ordinal))
            return true;
        // A trailing " (2)" / "(3)" style number.
        if (stem.EndsWith(")", StringComparison.Ordinal))
        {
            int open = stem.LastIndexOf('(');
            if (open > 0)
            {
                string inner = stem[(open + 1)..^1].Trim();
                if (inner.Length is >= 1 and <= 3 && int.TryParse(inner, out _)) return true;
            }
        }
        return false;
    }

    private static bool FolderLooksLikeACopy(string folder)
    {
        foreach (var part in folder.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            string low = part.ToLowerInvariant();
            foreach (var w in CopyFolderWords)
                if (low == w || low.StartsWith(w + " ", StringComparison.Ordinal) || low.StartsWith(w + "(", StringComparison.Ordinal) ||
                    low.EndsWith(" " + w, StringComparison.Ordinal) || low.EndsWith("_" + w, StringComparison.Ordinal))
                    return true;
        }
        return false;
    }

    /// <summary>
    /// Scores one copy of a duplicate group: positive means "safer to keep", negative means
    /// "more likely to be the spare copy". The highest score keeps its tick off; ties go to
    /// the shorter path, then ordinal order, so the suggestion is always the same.
    /// </summary>
    public static int KeepScore(string path, DateTime lastWrite, DateTime newestInGroup)
    {
        string p = Slash(path);
        int score = 0;
        int slash = p.LastIndexOf('\\');
        string file = slash >= 0 ? p[(slash + 1)..] : p;
        string folder = slash > 0 ? p[..slash] + "\\" : "\\";

        bool appData = IsAppData(path);
        bool inProfile = InUserProfile(p);

        // Where it is.
        bool userContent = (inProfile && !appData) || ContainsAnySegment(p, UserContentSegments);
        if (userContent) score += 40;
        if (ContainsAnySegment(p, FavouriteSegments)) score += 10;
        if (!inProfile) score += 30;
        if (appData) score -= 25;
        if (InTemp(p)) score -= 50;
        if (InCache(folder)) score -= 40;

        // What it is called / where it sits.
        if (HasCopyMarkerInName(file)) score -= 30;
        if (FolderLooksLikeACopy(folder)) score -= 20;

        // How deep it is (the more folders, the more likely a nested copy/cache).
        int depth = 0;
        foreach (char c in p) if (c == '\\') depth++;
        score -= depth * 2;

        // Newest copy in the group is usually the one still in use.
        if (lastWrite == newestInGroup && newestInGroup.Ticks > 0) score += 5;

        return score;
    }

    /// <summary>Index of the copy to keep (the safest one), or -1 for an empty list.</summary>
    public static int SuggestedKeep(IReadOnlyList<DuplicateFile> files)
    {
        if (files.Count == 0) return -1;
        DateTime newest = DateTime.MinValue;
        foreach (var f in files) if (f.LastWrite > newest) newest = f.LastWrite;

        int best = 0, bestScore = int.MinValue;
        for (int i = 0; i < files.Count; i++)
        {
            int s = KeepScore(files[i].Path, files[i].LastWrite, newest);
            if (s > bestScore || (s == bestScore && Beats(files[i].Path, files[best].Path)))
            {
                best = i; bestScore = s;
            }
        }
        return best;
    }

    private static bool Beats(string a, string b)
    {
        if (a.Length != b.Length) return a.Length < b.Length;
        return string.CompareOrdinal(a, b) < 0;
    }

    /// <summary>Signed contribution lines for the "why this one" hint, plain language.</summary>
    public static List<string> Explain(string path, DateTime lastWrite, DateTime newestInGroup)
    {
        string p = Slash(path);
        int slash = p.LastIndexOf('\\');
        string file = slash >= 0 ? p[(slash + 1)..] : p;
        string folder = slash > 0 ? p[..slash] + "\\" : "\\";
        var reasons = new List<string>();

        if (IsAppData(path)) reasons.Add("inside app data");
        else if (InUserProfile(p) || ContainsAnySegment(p, UserContentSegments)) reasons.Add("in your user folders");
        if (ContainsAnySegment(p, FavouriteSegments)) reasons.Add("a Desktop/Documents/Pictures/Videos/Music folder");
        if (!InUserProfile(p)) reasons.Add("outside the user profile");
        if (InTemp(p)) reasons.Add("in a Temp folder");
        if (InCache(folder)) reasons.Add("in a cache folder");
        if (HasCopyMarkerInName(file)) reasons.Add("the file name says \"copy\"");
        if (FolderLooksLikeACopy(folder)) reasons.Add("the folder name says \"copy\" or \"backup\"");
        if (lastWrite == newestInGroup && newestInGroup.Ticks > 0) reasons.Add("the newest copy");
        return reasons;
    }
}
