using System.Diagnostics;
using System.Net;

namespace AndroidInputPad;

internal static class Adb
{
    internal static readonly string Exe = Path.Combine(AppContext.BaseDirectory, "deps", "adb", "adb.exe");

    public record Device(string Serial, string Name, string State)
    {
        public string HardwareId { get; init; } = "";
        public string[] Transports { get; init; } = [];
        public string Alias { get; init; } = "";
        public string Identity => HardwareId.Length > 0 ? "hardware:" + HardwareId : "transport:" + Serial;
        public string DisplayName => Alias.Length > 0 ? Alias : Name;
        public override string ToString() => State switch
        {
            "device" => DisplayName,
            "unauthorized" => $"{DisplayName}（待授权）",
            _ => $"{DisplayName}（离线）"
        };
    }

    public static async Task<List<Device>> DevicesAsync(CancellationToken token, bool collapseDuplicates = true,
        string? preferredSerial = null)
    {
        string output = await RunAsync(["devices", "-l"], token);
        var devices = new List<Device>();
        foreach (string line in output.Split('\n').Skip(1))
        {
            string[] fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 2 || fields[0].StartsWith('*'))
                continue;
            string name = fields.FirstOrDefault(field => field.StartsWith("model:", StringComparison.Ordinal))?[6..]
                .Replace('_', ' ') ?? fields[0];
            devices.Add(new Device(fields[0], name, fields[1]));
        }
        var connected = devices.Where(device => device.State == "device").ToArray();
        if (!collapseDuplicates || connected.Length == 0)
            return devices;

        var identified = await Task.WhenAll(connected.Select(async device =>
            device with { HardwareId = await HardwareIdAsync(device.Serial, token) }));
        var known = new List<Device>();
        foreach (var group in identified.GroupBy(item => item.Identity, StringComparer.Ordinal))
        {
            string[] transports = group.Select(item => item.Serial).ToArray();
            var primary = group.OrderBy(item => item.Serial == preferredSerial ? -1 : ConnectionPriority(item.Serial)).First();
            known.Add(primary with { Transports = transports });
        }
        known.AddRange(devices.Where(item => item.State != "device"));
        return known;
    }

    public static bool IsEndpoint(string value) =>
        value.Contains(':') &&
        IPEndPoint.TryParse(value, out var endpoint) &&
        endpoint.Port > 0 &&
        (endpoint.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork || value.StartsWith('['));

    public static async Task ConnectWifiAsync(string address, string pairAddress, string code, CancellationToken token)
    {
        if (pairAddress.Length > 0)
        {
            await PairAsync(pairAddress, code, token);
        }

        string connect = await RunAsync(["connect", address], token);
        if (!connect.StartsWith("connected to ", StringComparison.OrdinalIgnoreCase) &&
            !connect.StartsWith("already connected to ", StringComparison.OrdinalIgnoreCase))
            throw new IOException("无线连接失败。请检查无线调试主页面的 IP 和端口。\n" + connect);
    }

    public static async Task<string> PairAsync(string address, string code, CancellationToken token)
    {
        string result = await RunAsync(["pair", address], token, input: code);
        if (!result.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase))
            throw new IOException("配对失败。请重新打开手机上的配对页面，再试一次。");
        return result;
    }

    private static int ConnectionPriority(string serial) =>
        serial.Contains("._adb-tls-connect.", StringComparison.OrdinalIgnoreCase) ? 0 :
        IsEndpoint(serial) ? 1 : 2;

    private static async Task<string> HardwareIdAsync(string serial, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            string value = await RunAsync(["-s", serial, "shell", "getprop", "ro.serialno"], deadline.Token);
            return value.Equals("unknown", StringComparison.OrdinalIgnoreCase) ? "" : value;
        }
        catch (Exception error) when (error is IOException or TimeoutException ||
            error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return "";
        }
    }

    public static Process Start(string[] args, bool input = false)
    {
        var settings = new ProcessStartInfo(Exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = input
        };
        foreach (string arg in args)
            settings.ArgumentList.Add(arg);

        return Process.Start(settings) ?? throw new IOException("无法启动 ADB。");
    }

    public static async Task<string> RunAsync(string[] args, CancellationToken token, string? input = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var process = Start(args, input is not null);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            if (input is not null)
            {
                await process.StandardInput.WriteLineAsync(input.AsMemory(), deadline.Token);
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(deadline.Token);
            string output = (await stdout).Trim();
            string error = (await stderr).Trim();
            if (process.ExitCode != 0)
                throw new IOException(error.Length == 0 ? output : error);
            return output;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("ADB 操作超时。请检查设备连接后再试。");
        }
        finally
        {
            Stop(process);
        }
    }

    public static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill();
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
