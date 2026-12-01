using System.Text.Json;

namespace AndroidInputPad;

internal sealed class DeviceBook
{
    private readonly string path;
    private readonly List<Entry> entries;

    public DeviceBook(string? location = null)
    {
        path = location ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AndroidInputPad", "devices.json");
        try
        {
            entries = File.Exists(path)
                ? JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(path)) ?? []
                : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            entries = [];
        }
    }

    public List<Adb.Device> Refresh(List<Adb.Device> devices, string? restoreSerial = null)
    {
        bool changed = false;
        var visible = new List<Adb.Device>();
        var present = new HashSet<Entry>();
        foreach (var device in devices.OrderBy(item => item.State == "device" ? 0 : 1))
        {
            Entry? entry = Find(device);
            if (device.State == "device")
            {
                if (entry is null)
                {
                    entry = new Entry { Serial = device.Serial, Name = device.Name, HardwareId = device.HardwareId };
                    entries.Add(entry);
                    changed = true;
                }
                string[] transports = device.Transports.Append(device.Serial).Concat(entry.Transports)
                    .Distinct(StringComparer.Ordinal).Take(12).ToArray();
                string stableId = device.HardwareId.Length > 0 ? device.HardwareId : entry.HardwareId;
                bool restore = entry.Removed && restoreSerial is not null && transports.Contains(restoreSerial);
                if (entry.Serial != device.Serial || entry.Name != device.Name || entry.HardwareId != stableId ||
                    !entry.Transports.SequenceEqual(transports) || restore)
                {
                    entry.Serial = device.Serial;
                    entry.Name = device.Name;
                    entry.HardwareId = stableId;
                    entry.Transports = transports;
                    if (restore)
                        entry.Removed = false;
                    changed = true;
                }
            }

            if (entry is null)
                visible.Add(device);
            else if (present.Add(entry) && !entry.Removed)
                visible.Add(device with { Alias = entry.Alias, HardwareId = entry.HardwareId, Transports = entry.Transports });
        }
        foreach (var entry in entries.Where(item => !item.Removed && !present.Contains(item)))
            visible.Add(new Adb.Device(entry.Serial, entry.Name, "offline")
            {
                Alias = entry.Alias, HardwareId = entry.HardwareId, Transports = entry.Transports
            });
        if (changed)
            Save();
        return visible;
    }

    public Adb.Device Rename(Adb.Device device, string alias)
    {
        var entry = GetOrAdd(device);
        entry.Alias = alias.Trim();
        Save();
        return device with { Alias = entry.Alias };
    }

    public void Remove(Adb.Device device)
    {
        GetOrAdd(device).Removed = true;
        Save();
    }

    private Entry? Find(Adb.Device device)
    {
        if (device.HardwareId.Length > 0)
        {
            var stable = entries.Find(item => item.HardwareId == device.HardwareId);
            if (stable is not null)
                return stable;
        }
        return entries.Find(item =>
            (item.HardwareId.Length == 0 || device.HardwareId.Length == 0) &&
            (item.Serial == device.Serial || item.Transports.Contains(device.Serial)));
    }

    private Entry GetOrAdd(Adb.Device device)
    {
        var entry = Find(device);
        if (entry is not null)
            return entry;
        entry = new Entry
        {
            Serial = device.Serial, Name = device.Name, HardwareId = device.HardwareId, Transports = device.Transports
        };
        entries.Add(entry);
        return entry;
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(entries));
        File.Move(temporary, path, overwrite: true);
    }

    public sealed class Entry
    {
        public string Serial { get; set; } = "";
        public string Name { get; set; } = "";
        public string HardwareId { get; set; } = "";
        public string[] Transports { get; set; } = [];
        public string Alias { get; set; } = "";
        public bool Removed { get; set; }
    }
}
