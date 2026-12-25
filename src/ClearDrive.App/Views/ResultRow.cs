namespace ClearDrive.App.Views;

/// <summary>One row in the Clean results list.</summary>
public sealed class ResultRow : INotifyPropertyChanged
{
    public ScanResult Result { get; }
    private bool _selected;

    public ResultRow(ScanResult r)
    {
        Result = r;
        _selected = r.Selected && CanSelect;
        r.Selected = _selected;
    }

    public event EventHandler? Changed;
    /// <summary>Raised when ticking the category re-included every folder of it.</summary>
    public event EventHandler? SubsetReset;
    public event PropertyChangedEventHandler? PropertyChanged;

    public bool Selected
    {
        get => _selected;
        set
        {
            if (!CanSelect) value = false;
            if (_selected == value) return;
            _selected = value;
            // Re-ticking a category whose folders were all unticked brings its folders back.
            if (value && Result.Matched.Count > 0 && Result.IncludedPathCount == 0)
            {
                Result.IncludeAll();
                RaiseSize();
                SubsetReset?.Invoke(this, EventArgs.Empty);
            }
            Result.Selected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Call after toggling an individual folder's <see cref="MatchedPath.Included"/> flag.</summary>
    public void NotifySubsetChanged()
    {
        // A category with no ticked folders left cannot stay selected.
        if (_selected && Result.Matched.Count > 0 && Result.IncludedPathCount == 0)
        {
            _selected = false;
            Result.Selected = false;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
        }
        RaiseSize();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void RaiseSize()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AllocatedBytes)));
    }

    public string Name => Result.Rule.Name;
    public string Category => Result.Rule.Category;
    /// <summary>
    /// Size of the ticked folders — what cleaning would actually touch. Guided and explain-only
    /// rows are never measured, so they say so instead of claiming "0 B".
    /// </summary>
    public string SizeText => Result.Rule.Deletable
        ? Format.Bytes(Result.IncludedBytes)
        : Result.AllocatedBytes > 0 ? Format.Bytes(Result.AllocatedBytes) : "Not measured";
    public long AllocatedBytes => Result.IncludedBytes;
    public int Tier => Result.Rule.Tier;
    public string TierText => Result.Rule.TierName;
    public bool CanSelect => Result.Rule.Deletable && Result.AllocatedBytes > 0;
    public Visibility CheckVisibility => CanSelect ? Visibility.Visible : Visibility.Collapsed;
    public Visibility LockVisibility => CanSelect ? Visibility.Collapsed : Visibility.Visible;
}
