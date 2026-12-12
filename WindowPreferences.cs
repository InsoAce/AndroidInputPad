using System.Text.Json;

namespace AndroidInputPad;

internal enum KeyboardSendMode { Native, Enter, ShiftEnter }

internal enum NavigationAction : byte { None = 0, Back = 1, Home = 2, Forward = 4, RecentApps = 8 }

internal sealed record MouseShortcuts(NavigationAction Right, NavigationAction Middle, NavigationAction Side1, NavigationAction Side2)
{
    public static MouseShortcuts Default { get; } = new(NavigationAction.Back, NavigationAction.Home,
        NavigationAction.Back, NavigationAction.Forward);

    public byte Map(byte buttons) => (byte)(((buttons & 2) != 0 ? Right : NavigationAction.None) |
        ((buttons & 4) != 0 ? Middle : NavigationAction.None) |
        ((buttons & 8) != 0 ? Side1 : NavigationAction.None) |
        ((buttons & 16) != 0 ? Side2 : NavigationAction.None));

    public bool Valid => Enum.IsDefined(Right) && Enum.IsDefined(Middle) && Enum.IsDefined(Side1) && Enum.IsDefined(Side2);
}

internal sealed record InputPreferences(KeyboardSendMode SendMode, MouseShortcuts Mouse)
{
    public bool AutoRotate { get; init; } = true;
    public static InputPreferences Default { get; } = new(KeyboardSendMode.Native, MouseShortcuts.Default);
}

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

    public void SaveTopMost(bool value) => Save(path, value);

    public InputPreferences ReadInput()
    {
        try
        {
            var value = JsonSerializer.Deserialize<InputPreferences>(File.ReadAllText(path + ".input"));
            return value is { Mouse.Valid: true } && Enum.IsDefined(value.SendMode) ? value : InputPreferences.Default;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return InputPreferences.Default;
        }
    }

    public void SaveInput(InputPreferences value) => Save(path + ".input", value);

    private static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string staging = path + ".tmp";
        File.WriteAllText(staging, JsonSerializer.Serialize(value));
        File.Move(staging, path, overwrite: true);
    }
}
