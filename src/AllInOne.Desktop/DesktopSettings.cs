using System.IO;
using System.Text.Json;

namespace AllInOne.Desktop;

public sealed class DesktopSettings
{
    public string ServerUrl { get; set; } = "http://localhost:5080";

    private static string DirectoryPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Expertex");

    private static string FilePath => Path.Combine(DirectoryPath, "desktop.json");

    private static string LegacyFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AllInOne", "desktop.json");

    public static DesktopSettings Load()
    {
        try
        {
            var path = File.Exists(FilePath) ? FilePath : LegacyFilePath;
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<DesktopSettings>(json) ?? new DesktopSettings();
            }
        }
        catch
        {
            // Fall back to defaults if the settings file is unreadable.
        }

        return new DesktopSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(DirectoryPath);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static bool Exists() => File.Exists(FilePath) || File.Exists(LegacyFilePath);
}
