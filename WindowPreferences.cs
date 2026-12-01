using System.Text.Json;

namespace AndroidInputPad;

internal sealed class WindowPreferences(string? location = null)
{
    private readonly string path = location ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AndroidInputPad", "window.json");

    public bool ReadTopMost()
    {
        try
        {
            return !File.Exists(path) || JsonSerializer.Deserialize<bool>(File.ReadAllText(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return true;
        }
    }

    public void SaveTopMost(bool value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string staging = path + ".tmp";
        File.WriteAllText(staging, JsonSerializer.Serialize(value));
        File.Move(staging, path, overwrite: true);
    }
}
