using System.Text.Encodings.Web;
using System.Text.Json;

namespace AudioSwitcher;

internal sealed class SettingsStore(string filePath)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AudioSwitcher", "settings.json");

    internal SwitcherConfig Read()
    {
        try
        {
            using var input = File.OpenRead(filePath);
            return (JsonSerializer.Deserialize<SwitcherConfig>(input, Options)
                ?? throw new InvalidDataException("配置为空。")).Copy();
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
    }

    internal void Write(SwitcherConfig settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var temp = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, settings, Options);
                output.Flush(flushToDisk: true);
            }
            File.Move(temp, filePath, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
