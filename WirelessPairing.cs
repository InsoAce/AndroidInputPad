using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AndroidInputPad;

internal sealed class WirelessPairing
{
    private readonly string instance = "studio-" + RandomNumberGenerator.GetHexString(10, lowercase: true);
    private readonly string password = RandomNumberGenerator.GetHexString(20, lowercase: true);

    public string Payload => $"WIFI:T:ADB;S:{instance};P:{password};;";

    public async Task<Adb.Device> WaitForPhoneAsync(IProgress<string> progress, CancellationToken token)
    {
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(token);
        scan.CancelAfter(TimeSpan.FromMinutes(2));
        Service? pairing = null;
        try
        {
            while (pairing is null)
            {
                pairing = (await ServicesAsync(scan.Token)).FirstOrDefault(service =>
                    service.Kind == "_adb-tls-pairing._tcp" &&
                    service.Name.Equals(instance, StringComparison.OrdinalIgnoreCase));
                if (pairing is null)
                    await Task.Delay(650, scan.Token);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("没有发现扫码请求。请确认手机和电脑在同一局域网，然后重试。");
        }

        progress.Report("已发现手机，正在配对…");
        string result = await Adb.PairAsync(pairing.Address.ToString(), password, token);
        string guid = Regex.Match(result, @"\[guid=([^\]]+)\]").Groups[1].Value;
        progress.Report("配对成功，正在连接手机…");

        using var connect = CancellationTokenSource.CreateLinkedTokenSource(token);
        connect.CancelAfter(TimeSpan.FromSeconds(15));
        var attempted = new HashSet<IPEndPoint>();
        try
        {
            while (true)
            {
                List<Adb.Device> devices = await Adb.DevicesAsync(connect.Token, collapseDuplicates: false);
                var device = devices.FirstOrDefault(item => item.State == "device" &&
                    (MatchesGuid(item.Serial, guid) ||
                        IPEndPoint.TryParse(item.Serial, out var endpoint) && endpoint.Address.Equals(pairing.Address.Address)));
                if (device is not null)
                    return device;

                foreach (var service in await ServicesAsync(connect.Token))
                {
                    if (service.Kind != "_adb-tls-connect._tcp" ||
                        !(MatchesGuid(service.Name, guid) || service.Address.Address.Equals(pairing.Address.Address)) ||
                        !attempted.Add(service.Address))
                        continue;
                    try { await Adb.ConnectWifiAsync(service.Address.ToString(), "", "", connect.Token); }
                    catch (IOException) { } // The matching transport may still be appearing in ADB.
                }
                await Task.Delay(650, connect.Token);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("扫码配对已完成，但没找到手机的连接端口。可点击「刷新」，或用手动连接填写连接地址。");
        }
    }

    private static bool MatchesGuid(string name, string guid) =>
        guid.Length > 0 && (name.Equals(guid, StringComparison.OrdinalIgnoreCase) ||
            name.Equals(guid + "._adb-tls-connect._tcp", StringComparison.OrdinalIgnoreCase));

    private static async Task<List<Service>> ServicesAsync(CancellationToken token)
    {
        string output = await Adb.RunAsync(["mdns", "services"], token);
        var services = new List<Service>();
        foreach (string line in output.Split('\n'))
        {
            string[] fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 3 && IPEndPoint.TryParse(fields[2], out var endpoint) && endpoint.Port > 0)
                services.Add(new Service(fields[0], fields[1].TrimEnd('.'), endpoint));
        }
        return services;
    }

    private sealed record Service(string Name, string Kind, IPEndPoint Address);
}
