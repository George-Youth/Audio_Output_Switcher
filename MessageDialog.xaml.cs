using System.Windows;
using System.Windows.Media;

namespace AudioSwitcher;

internal partial class MessageDialog : GlassDialog
{
    private MessageDialog(Visual? owner, string title, string message, string action, bool confirmation)
    {
        InitializeComponent();
        if (owner != null) AttachOwner(owner);
        else ShowInTaskbar = true;
        Title = title;
        MessageText.Text = message;
        ConfirmButton.Content = action;
        CancelButton.Visibility = confirmation ? Visibility.Visible : Visibility.Collapsed;
        ConfirmButton.IsDefault = !confirmation;
        CancelButton.IsDefault = confirmation;
        Loaded += (_, _) => (confirmation ? CancelButton : ConfirmButton).Focus();
    }

    internal static bool Confirm(Visual owner, string title, string message, string action) =>
        new MessageDialog(owner, title, message, action, confirmation: true).ShowDialog() == true;

    internal static void ShowError(Visual? owner, string title, string message) =>
        new MessageDialog(owner, title, message, "确定", confirmation: false).ShowDialog();

    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
