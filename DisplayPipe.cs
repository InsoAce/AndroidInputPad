using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace AndroidInputPad;

internal enum PointerAction : byte
{
    Move,
    Leave,
    Scroll,
    Hide
}

internal sealed record DisplayGeometry(int Width, int Height, int Rotation);
internal sealed record CursorFrame(Point Position, bool Visible);

internal sealed class CursorMailbox
{
    private CursorFrame current = new(Point.Empty, Visible: false);
    private readonly Channel<byte> wake = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true
    });

    public CursorFrame Current => Volatile.Read(ref current);

    public void Publish(CursorFrame value)
    {
        if (value == Current)
            return;
        Volatile.Write(ref current, value);
        Notify();
    }

    public void Notify() => wake.Writer.TryWrite(0);
    public ValueTask<byte> WaitAsync(CancellationToken token) => wake.Reader.ReadAsync(token);
}

internal sealed class DisplayPipe
{
    private readonly string serial;
    private readonly string remoteJar;
    private readonly string forwardedPort;
    private readonly Process process;
    private readonly TcpClient socket;
    private readonly Stream stream;
    private readonly StreamReader lines;
    private readonly Task<string> errors;
    private uint acknowledged;
    private uint sent;

    public DisplayGeometry Initial { get; }

    private DisplayPipe(string serial, string remoteJar, string forwardedPort, Process process, TcpClient socket,
        StreamReader lines, Task<string> errors, DisplayGeometry initial)
    {
        this.serial = serial;
        this.remoteJar = remoteJar;
        this.forwardedPort = forwardedPort;
        this.process = process;
        this.socket = socket;
        stream = socket.GetStream();
        this.lines = lines;
        this.errors = errors;
        Initial = initial;
    }

    public static async Task<DisplayPipe> ConnectAsync(string serial, string id, CancellationToken token)
    {
        string local = Path.Combine(AppContext.BaseDirectory, "deps", "android-input-pad-display.jar");
        string remote = $"/data/local/tmp/android-input-pad-display-{id}.jar";
        string socketName = $"android_input_pad_cursor_{id}";
        string? port = null;
        Process? process = null;
        Task<string>? errors = null;
        try
        {
            await Adb.RunAsync(["-s", serial, "push", local, remote], token).ConfigureAwait(false);
            port = await Adb.RunAsync(["-s", serial, "forward", "tcp:0", $"localabstract:{socketName}"], token)
                .ConfigureAwait(false);
            if (!int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out int portNumber) ||
                portNumber is <= 0 or > 65535)
                throw new IOException("ADB 没有为手机光标服务返回有效端口。");

            process = Adb.Start(["-s", serial, "shell", $"CLASSPATH={remote}", "app_process", "/",
                "com.androidinputpad.DisplayInfoFeed", socketName]);
            errors = process.StandardError.ReadToEndAsync();
            _ = process.StandardOutput.ReadToEndAsync();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(4));
            while (!process.HasExited)
            {
                var connection = new TcpClient { NoDelay = true };
                StreamReader? reader = null;
                bool connected = false;
                try
                {
                    await connection.ConnectAsync(IPAddress.Loopback, portNumber, deadline.Token).ConfigureAwait(false);
                    reader = new StreamReader(connection.GetStream(), Encoding.ASCII, detectEncodingFromByteOrderMarks: false);
                    DisplayGeometry? initial = Parse(await reader.ReadLineAsync(deadline.Token).ConfigureAwait(false));
                    if (initial is not null)
                    {
                        connected = true;
                        return new DisplayPipe(serial, remote, port, process, connection, reader, errors, initial);
                    }
                }
                catch (Exception error) when (error is IOException or SocketException) { }
                finally
                {
                    if (!connected)
                    {
                        reader?.Dispose();
                        connection.Dispose();
                    }
                }
                await Task.Delay(65, deadline.Token).ConfigureAwait(false);
            }
            throw new IOException("手机光标服务未启动。");
        }
        catch (Exception error)
        {
            if (process is not null)
            {
                Adb.Stop(process);
                process.Dispose();
            }
            string detail = errors is { IsCompletedSuccessfully: true } ? errors.Result.Trim() : "";
            await CleanAsync(serial, port, remote).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            throw new IOException(detail.Length == 0 ? error.Message : error.Message + "\n" + detail, error);
        }
    }

    public async Task WatchAsync(CursorMailbox cursor, Action<DisplayGeometry> update, CancellationToken token)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task writer = WriteFramesAsync(cursor, attempt.Token);
        Task reader = ReadUpdatesAsync(cursor, update, attempt.Token);
        try
        {
            await (await Task.WhenAny(writer, reader).ConfigureAwait(false)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            throw new IOException("手机光标服务已停止响应。");
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException))
        {
            string detail = "";
            try { detail = (await errors.WaitAsync(TimeSpan.FromMilliseconds(100)).ConfigureAwait(false)).Trim(); }
            catch (TimeoutException) { }
            string reason = error is OperationCanceledException ? "超过 3 秒未收到手机绘制状态。" : error.Message;
            throw new IOException(detail.Length == 0 ? reason : reason + "\n" + detail, error);
        }
        finally
        {
            attempt.Cancel();
            socket.Dispose();
            try { await Task.WhenAll(writer, reader).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
        }
    }

    private async Task WriteFramesAsync(CursorMailbox cursor, CancellationToken token)
    {
        const uint credits = 3;
        var request = new byte[9];
        CursorFrame? previous = null;
        while (!token.IsCancellationRequested)
        {
            CursorFrame latest = cursor.Current;
            uint sequence = Volatile.Read(ref sent);
            if (latest != previous && unchecked(sequence - Volatile.Read(ref acknowledged)) < credits)
            {
                sequence = unchecked(sequence + 1);
                BinaryPrimitives.WriteUInt32BigEndian(request, sequence);
                request[4] = latest.Visible ? (byte)1 : (byte)0;
                BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(5), (ushort)latest.Position.X);
                BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(7), (ushort)latest.Position.Y);
                Volatile.Write(ref sent, sequence);
                await stream.WriteAsync(request, token).ConfigureAwait(false);
                previous = latest;
                continue;
            }
            await cursor.WaitAsync(token).ConfigureAwait(false);
        }
    }

    private async Task ReadUpdatesAsync(CursorMailbox cursor, Action<DisplayGeometry> update, CancellationToken token)
    {
        using var health = CancellationTokenSource.CreateLinkedTokenSource(token);
        var deadline = TimeSpan.FromSeconds(3);
        health.CancelAfter(deadline);
        while (!health.IsCancellationRequested)
        {
            string? line = await lines.ReadLineAsync(health.Token).ConfigureAwait(false);
            if (Parse(line) is { } geometry)
            {
                health.CancelAfter(deadline);
                update(geometry);
                continue;
            }
            if (line is null)
                throw new IOException("手机光标服务关闭了输出连接。");
            if (!line.StartsWith("ACK ", StringComparison.Ordinal) ||
                !uint.TryParse(line.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out uint sequence))
                throw new IOException("手机光标服务返回了未知状态。");

            uint previous = Volatile.Read(ref acknowledged);
            if (unchecked(sequence - previous) > unchecked(Volatile.Read(ref sent) - previous))
                throw new IOException("手机光标服务返回了无效序号。");
            Volatile.Write(ref acknowledged, sequence);
            cursor.Notify();
        }
    }

    public async Task CloseAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            socket.Dispose();
            lines.Dispose();
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            Adb.Stop(process);
        }
        finally
        {
            process.Dispose();
            await CleanAsync(serial, forwardedPort, remoteJar).ConfigureAwait(false);
        }
    }

    internal static DisplayGeometry? Parse(string? line)
    {
        string[]? parts = line?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts is ["DISPLAY", var w, var h, var r] && int.TryParse(w, out int width) &&
            int.TryParse(h, out int height) && int.TryParse(r, out int rotation) &&
            width > 0 && height > 0 && rotation is >= 0 and <= 3
            ? new DisplayGeometry(width, height, rotation) : null;
    }

    private static async Task CleanAsync(string serial, string? port, string path)
    {
        List<string[]> commands = [];
        if (port is not null)
            commands.Add(["forward", "--remove", $"tcp:{port}"]);
        commands.Add(["shell", "rm", "-f", path]);
        foreach (string[] command in commands)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await Adb.RunAsync(["-s", serial, .. command], deadline.Token).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
        }
    }
}
