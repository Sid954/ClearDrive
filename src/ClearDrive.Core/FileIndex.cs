using System.Text;

namespace ClearDrive.Core;

/// <summary>One entry of a <see cref="FileIndex"/>, shaped for display. Sizes are allocated bytes.</summary>
public readonly record struct IndexEntry(
    int Node, string Name, string Path, bool IsDir, long Allocated, long Logical, int Files, DateTime Modified, uint Attributes, long CloudOnly)
{
    public SpaceItem ToSpaceItem() => new()
    {
        Name = Name,
        Path = Path,
        IsDir = IsDir,
        Allocated = Allocated,
        Logical = Logical,
        Files = IsDir ? Files : 1,
        CloudOnly = CloudOnly,
    };
}

/// <summary>
/// A complete in-memory picture of one folder tree: one node per file and folder, with
/// allocated bytes, logical bytes and file counts rolled up per folder. It is filled once
/// by a provider (<see cref="IndexScan"/> — WizTree's MFT export, or the built-in walker)
/// and then answers the Space map, Large files and Duplicates instantly.
///
/// What the counts mean (same guarantees as the rest of ClearDrive):
///  - allocated bytes, never logical size, for anything that claims disk space;
///  - reparse points (junctions, symlinks) are not in the tree at all;
///  - cloud-only placeholders are never counted as allocated — their logical size is kept
///    separately as CloudOnly so the Space map can say "not counted";
///  - hardlinks are counted once. The built-in walker knows every file id up front; the
///    WizTree import probes files ≥ 8 KB and drops the bytes of any second name that points
///    at a file id already counted (large system files in WinSxS/System32 are the big case).
/// </summary>
public sealed class FileIndex
{
    private readonly string[] _names;
    private readonly int[] _parent;
    private readonly int[] _first;
    private readonly int[] _next;
    private readonly long[] _alloc;
    private readonly long[] _logical;
    private readonly long[] _modifiedTicks;
    private readonly uint[] _attrs;
    private readonly int[] _files;
    private readonly long[] _cloud;

    internal FileIndex(string root, string engine, string engineDetail,
        string[] names, int[] parent, int[] first, int[] next, long[] alloc, long[] logical,
        long[] modifiedTicks, uint[] attrs, int[] files, long[] cloud)
    {
        Root = root;
        Engine = engine;
        EngineDetail = engineDetail;
        _names = names;
        _parent = parent;
        _first = first;
        _next = next;
        _alloc = alloc;
        _logical = logical;
        _modifiedTicks = modifiedTicks;
        _attrs = attrs;
        _files = files;
        _cloud = cloud;
    }

    /// <summary>Folder this index was built for: a drive root like "C:\" or a folder without a trailing slash.</summary>
    public string Root { get; }
    /// <summary>"WizTree" or "Built-in".</summary>
    public string Engine { get; }
    /// <summary>Human name of the provider, e.g. "WizTree 4.33" or "ClearDrive built-in scan".</summary>
    public string EngineDetail { get; }
    public DateTime BuiltAt { get; } = DateTime.Now;
    public int Count => _names.Length;
    public int RootNode => 0;
    public bool IsWizTree => Engine == "WizTree";

    /// <summary>Full path with no trailing slash; drive roots keep theirs ("C:\").</summary>
    public static string NormalizeRoot(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch { return path; }
        string? r = Path.GetPathRoot(full);
        if (r != null && full.Length <= r.Length) return r;
        return full.TrimEnd('\\');
    }

    /// <summary>Comparison key: "C:\" → "C:", everything else unchanged.</summary>
    private static string Key(string normalizedRoot) =>
        normalizedRoot.Length == 3 && normalizedRoot[1] == ':' ? normalizedRoot[..2] : normalizedRoot;

    public bool IsDir(int node) => (_attrs[node] & Native.ATTR_DIRECTORY) != 0;
    public string NameOf(int node) => _names[node];
    public int ParentOf(int node) => _parent[node];
    public int FirstChildOf(int node) => _first[node];
    public int NextSiblingOf(int node) => _next[node];
    public long AllocatedOf(int node) => _alloc[node];
    public long LogicalOf(int node) => _logical[node];
    public long CloudOf(int node) => _cloud[node];
    public int FilesOf(int node) => _files[node];
    public DateTime ModifiedOf(int node) => new(_modifiedTicks[node]);
    public uint AttributesOf(int node) => _attrs[node];
    public bool IsCloud(int node) => (_attrs[node] & Native.ATTR_CLOUD_MASK) != 0;
    public bool IsLink(int node) => (_attrs[node] & Native.ATTR_REPARSE_POINT) != 0;

    /// <summary>Full path of a node, built by walking up the parent chain.</summary>
    public string PathOf(int node)
    {
        if (node <= 0) return Root;
        int depth = 0;
        for (int n = node; n > 0; n = _parent[n]) depth++;
        var names = new string[depth];
        int i = depth;
        for (int n = node; n > 0; n = _parent[n]) names[--i] = _names[n];
        var sb = new StringBuilder(Root.Length + depth * 16);
        sb.Append(Root);
        bool needSep = !Root.EndsWith('\\');
        for (int k = 0; k < names.Length; k++)
        {
            if (k > 0 || needSep) sb.Append('\\');
            sb.Append(names[k]);
        }
        return sb.ToString();
    }

    public IndexEntry EntryOf(int node) => new(
        node, node == 0 ? Root : _names[node], PathOf(node), IsDir(node), _alloc[node], _logical[node],
        _files[node], new DateTime(_modifiedTicks[node]), _attrs[node], _cloud[node]);

    public List<int> Children(int node)
    {
        var list = new List<int>();
        for (int c = _first[node]; c >= 0; c = _next[c]) list.Add(c);
        return list;
    }

    /// <summary>True when <paramref name="path"/> is the index root or a folder/file inside it.</summary>
    public bool Contains(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string key, rootKey;
        try { key = Key(NormalizeRoot(path)); rootKey = Key(Root); }
        catch { return false; }
        return key.Equals(rootKey, StringComparison.OrdinalIgnoreCase)
            || key.StartsWith(rootKey + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Finds the node for a path inside this index; -1 when it is not there.</summary>
    public int Find(string path)
    {
        if (!Contains(path)) return -1;
        string key = Key(NormalizeRoot(path));
        string rootKey = Key(Root);
        if (key.Equals(rootKey, StringComparison.OrdinalIgnoreCase)) return 0;
        int start = rootKey.EndsWith('\\') ? rootKey.Length : rootKey.Length + 1;
        string rest = key[start..];
        int node = 0;
        foreach (var seg in rest.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            int found = -1;
            for (int c = _first[node]; c >= 0; c = _next[c])
                if (string.Equals(_names[c], seg, StringComparison.OrdinalIgnoreCase)) { found = c; break; }
            if (found < 0) return -1;
            node = found;
        }
        return node;
    }

    /// <summary>The Space map level for a folder node: its direct children, largest first.</summary>
    public SpaceLevel ToLevel(int node)
    {
        var level = new SpaceLevel { Path = PathOf(node) };
        for (int c = _first[node]; c >= 0; c = _next[c])
            level.Children.Add(EntryOf(c).ToSpaceItem());
        level.Children.Sort((a, b) =>
        {
            int bySize = b.Allocated.CompareTo(a.Allocated);
            return bySize != 0 ? bySize : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        level.TotalAllocated = _alloc[node];
        level.TotalFiles = _files[node];
        return level;
    }

    /// <summary>Every file node below <paramref name="start"/> (not the folder itself).</summary>
    public IEnumerable<int> DescendantFiles(int start)
    {
        var stack = new Stack<int>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            int n = stack.Pop();
            for (int c = _first[n]; c >= 0; c = _next[c])
            {
                if ((_attrs[c] & Native.ATTR_DIRECTORY) != 0) stack.Push(c);
                else yield return c;
            }
        }
    }
}

/// <summary>Mutable tree used while an index is being filled; <see cref="Build"/> freezes it.</summary>
public sealed class FileIndexBuilder
{
    private readonly List<string> _names = new();
    private readonly List<int> _parent = new();
    private readonly List<int> _first = new();
    private readonly List<int> _next = new();
    private readonly List<int> _tail = new();
    private readonly List<long> _alloc = new();
    private readonly List<long> _logical = new();
    private readonly List<long> _modified = new();
    private readonly List<uint> _attrs = new();
    private readonly List<long> _cloud = new();

    public int Count => _names.Count;

    public int AddRoot(string rootPath, DateTime modified)
    {
        if (_names.Count != 0) throw new InvalidOperationException("root already added");
        _names.Add(rootPath);
        _parent.Add(-1);
        _first.Add(-1);
        _next.Add(-1);
        _tail.Add(-1);
        _alloc.Add(0);
        _logical.Add(0);
        _modified.Add(modified.Ticks);
        _attrs.Add(Native.ATTR_DIRECTORY);
        _cloud.Add(0);
        return 0;
    }

    public int AddChild(int parent, string name, bool isDir, long allocated, long logical, long modifiedTicks, uint attrs)
    {
        int id = _names.Count;
        _names.Add(name);
        _parent.Add(parent);
        _first.Add(-1);
        _next.Add(-1);
        _tail.Add(-1);
        _alloc.Add(isDir ? 0 : allocated);
        _logical.Add(isDir ? 0 : logical);
        _modified.Add(modifiedTicks);
        _attrs.Add(isDir ? (attrs | Native.ATTR_DIRECTORY) : attrs);
        _cloud.Add(0);
        int tail = _tail[parent];
        int parentFirst = _first[parent];
        if (tail < 0) _first[parent] = id;
        else _next[tail] = id;
        _tail[parent] = id;
        return id;
    }

    /// <summary>Adds cloud-only placeholder bytes to a folder; rolled up with the rest at <see cref="Build"/>.</summary>
    public void AddCloudBytes(int folder, long logicalBytes) => _cloud[folder] += logicalBytes;

    public void SetAllocated(int node, long bytes) => _alloc[node] = bytes;
    public long AllocatedOf(int node) => _alloc[node];
    public long LogicalOf(int node) => _logical[node];
    public long ModifiedTicksOf(int node) => _modified[node];
    public uint AttributesOf(int node) => _attrs[node];

    /// <summary>Full path of a node, built from the root name and the parent chain.</summary>
    public string PathOf(int node)
    {
        if (node <= 0) return _names[0];
        int depth = 0;
        for (int n = node; n > 0; n = _parent[n]) depth++;
        var names = new string[depth];
        int i = depth;
        for (int n = node; n > 0; n = _parent[n]) names[--i] = _names[n];
        var sb = new StringBuilder(_names[0].Length + depth * 16);
        sb.Append(_names[0]);
        bool needSep = !_names[0].EndsWith('\\');
        for (int k = 0; k < names.Length; k++)
        {
            if (k > 0 || needSep) sb.Append('\\');
            sb.Append(names[k]);
        }
        return sb.ToString();
    }

    /// <summary>Copies every node of <paramref name="sub"/> (except its root) under <paramref name="attachTo"/>.</summary>
    public void MergeSubtree(int attachTo, FileIndexBuilder sub)
    {
        int baseIdx = _names.Count - 1; // sub node i becomes baseIdx + i
        for (int i = 1; i < sub.Count; i++)
        {
            int sp = sub._parent[i];
            int parent = sp == 0 ? attachTo : baseIdx + sp;
            int id = AppendRaw(parent, sub._names[i], sub._alloc[i], sub._logical[i], sub._modified[i], sub._attrs[i], sub._cloud[i]);
            if (id != baseIdx + i) throw new InvalidOperationException("merge index mismatch");
        }
    }

    private int AppendRaw(int parent, string name, long alloc, long logical, long modifiedTicks, uint attrs, long cloud)
    {
        int id = _names.Count;
        _names.Add(name);
        _parent.Add(parent);
        _first.Add(-1);
        _next.Add(-1);
        _tail.Add(-1);
        _alloc.Add(alloc);
        _logical.Add(logical);
        _modified.Add(modifiedTicks);
        _attrs.Add(attrs);
        _cloud.Add(cloud);
        int tail = _tail[parent];
        if (tail < 0) _first[parent] = id;
        else _next[tail] = id;
        _tail[parent] = id;
        return id;
    }

    /// <summary>Rolls child totals into their parents (children always have higher ids) and freezes the tree.</summary>
    public FileIndex Build(string engine, string engineDetail)
    {
        int n = _names.Count;
        if (n == 0) throw new InvalidOperationException("empty index");
        var files = new int[n];
        for (int i = 1; i < n; i++)
            if ((_attrs[i] & Native.ATTR_DIRECTORY) == 0) files[i] = 1;

        for (int i = n - 1; i >= 1; i--)
        {
            int p = _parent[i];
            _alloc[p] += _alloc[i];
            _logical[p] += _logical[i];
            _cloud[p] += _cloud[i];
            files[p] += files[i];
        }

        return new FileIndex(_names[0], engine, engineDetail,
            _names.ToArray(), _parent.ToArray(), _first.ToArray(), _next.ToArray(),
            _alloc.ToArray(), _logical.ToArray(), _modified.ToArray(), _attrs.ToArray(), files, _cloud.ToArray());
    }
}
