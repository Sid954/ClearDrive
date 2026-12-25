namespace ClearDrive.App.Dialogs;

public partial class MessageDialog : Window
{
    public MessageDialog(string title, string body, string okText, string? cancelText, bool danger)
    {
        InitializeComponent();
        TitleText.Text = title;
        BodyText.Text = body;
        OkButton.Content = okText;
        if (danger) OkButton.Style = (Style)FindResource("DangerButton");
        if (cancelText == null) CancelButton.Visibility = Visibility.Collapsed;
        else CancelButton.Content = cancelText;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    /// <summary>Information with a single OK button. Always returns true.</summary>
    public static bool Info(Window? owner, string title, string body, string okText = "OK")
    {
        var d = new MessageDialog(title, body, okText, null, false);
        if (owner != null) { d.Owner = owner; d.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        else d.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        d.ShowDialog();
        return true;
    }

    /// <summary>Yes/No confirmation. Returns true only when the user confirms.</summary>
    public static bool Confirm(Window? owner, string title, string body, string okText = "Continue", string cancelText = "Cancel", bool danger = false)
    {
        var d = new MessageDialog(title, body, okText, cancelText, danger);
        if (owner != null) { d.Owner = owner; d.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        else d.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return d.ShowDialog() == true;
    }
}
