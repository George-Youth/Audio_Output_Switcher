using System.Windows;

namespace AudioSwitcher;

internal partial class AppAliasDialog : GlassDialog
{
    internal string Alias => AliasInput.Text.Trim();

    internal AppAliasDialog(string originalName, string? alias)
    {
        InitializeComponent();
        OriginalName.Text = originalName;
        AliasInput.Text = alias ?? "";
        Loaded += (_, _) =>
        {
            AliasInput.Focus();
            AliasInput.SelectAll();
        };
    }

    private void Confirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
