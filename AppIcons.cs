using System.Diagnostics;
using System.Globalization;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MediaBrush = System.Windows.Media.SolidColorBrush;
using MediaColor = System.Windows.Media.Color;

namespace AudioSwitcher;

internal static class AppIcons
{
    private static readonly Dictionary<string, ImageSource> Images = new(StringComparer.OrdinalIgnoreCase);

    internal static ImageSource Get(string key, string name, uint? pid)
    {
        if (Images.TryGetValue(key, out var cached)) return cached;
        ImageSource? image = null;
        try
        {
            string? path = key;
            if (!Path.IsPathFullyQualified(path) && pid.HasValue)
            {
                using var process = Process.GetProcessById((int)pid.Value);
                path = process.MainModule?.FileName;
            }
            if (!string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") && File.Exists(path))
            {
                using var icon = Icon.ExtractAssociatedIcon(path);
                if (icon != null) image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle,
                    System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException
            or System.Runtime.InteropServices.ExternalException) { }

        if (image == null)
        {
            var drawing = new DrawingGroup();
            using (var context = drawing.Open())
            {
                context.DrawRoundedRectangle(new MediaBrush(MediaColor.FromRgb(111, 85, 154)), null,
                    new System.Windows.Rect(0, 0, 40, 40), 10, 10);
                var initial = string.IsNullOrWhiteSpace(name) ? "♪" : StringInfo.GetNextTextElement(name.Trim());
                var text = new FormattedText(initial, CultureInfo.CurrentUICulture, System.Windows.FlowDirection.LeftToRight,
                    new Typeface("Microsoft YaHei UI"), 22, System.Windows.Media.Brushes.White, 1);
                context.DrawText(text, new System.Windows.Point((40 - text.Width) / 2, (40 - text.Height) / 2));
            }
            image = new DrawingImage(drawing);
        }
        image.Freeze();
        Images[key] = image;
        return image;
    }
}
