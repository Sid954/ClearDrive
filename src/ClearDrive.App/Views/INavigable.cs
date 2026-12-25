namespace ClearDrive.App.Views;

/// <summary>A page that wants to do something when the sidebar navigates to it.</summary>
public interface INavigable
{
    /// <summary>Called every time the page becomes the visible page. Arg is optional context, e.g. "scan".</summary>
    void OnNavigated(object? arg);
}
