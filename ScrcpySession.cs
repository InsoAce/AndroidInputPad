using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace AndroidInputPad;

internal sealed class ScrcpySession
{
    private const string Version = "5.0.1";
    private readonly string serial;
    private readonly string port;
    private readonly string remoteJar;
    private readonly TcpClient socket;
    private readonly TcpClient? audioSocket;
    private readonly Process server;
    private readonly Channel<ControlOutput> outgoing = Channel.CreateBounded<ControlOutput>(128);
    private readonly CancellationTokenSource stopped = new();
    private int stopping;
    private int audioState;
    private int cursorReady = 1;
    private string? cursorFault;
    private DisplayGeometry geometry;
    private readonly object scrollGate = new();
    private readonly WheelDiagnostics wheelDiagnostics = new();
    private ScrollGesture? activeScroll;
    private int douyinArrowScroll;
    private byte pointerButtons;
    private byte navigationActions;
    public MouseShortcuts MouseShortcuts { get; set; } = MouseShortcuts.Default;
    private readonly CursorMailbox cursor = new();
    private string? stopReason;

    public Task<string?> Completion { get; }
    public bool Ready => Volatile.Read(ref stopping) == 0;
    public PhoneAudioState AudioState => (PhoneAudioState)Volatile.Read(ref audioState);
    public bool CursorReady => Volatile.Read(ref cursorReady) != 0;
    public string? CursorFault => Volatile.Read(ref cursorFault);
    public DisplayGeometry Display => Volatile.Read(ref geometry);

    private ScrcpySession(string serial, string id, string port, string remoteJar, TcpClient socket, Process server,
        TcpClient? audioSocket, DisplayPipe display, ConcurrentQueue<string> serverOutput)
    {
        this.serial = serial;
        this.port = port;
        this.remoteJar = remoteJar;
        this.socket = socket;
        this.audioSocket = audioSocket;
        this.server = server;
        geometry = display.Initial;
        audioState = (int)(audioSocket is null ? PhoneAudioState.Off : PhoneAudioState.Starting);
        Completion = RunAsync();

        async Task<string?> RunAsync()
        {
            NetworkStream stream = socket.GetStream();
            Task writer = WriteAsync(stream, stopped.Token);
            Task reader = ReadAsync(stream, stopped.Token);
            Task serverExit = server.WaitForExitAsync(stopped.Token);
            Task displayWatch = WatchDisplayAsync(display, id, stopped.Token);
            Task windowWatch = WatchArrowContextAsync(stopped.Token);
            Task wheelWatch = Task.Run(() => wheelDiagnostics.RunAsync(stopped.Token));
            Task audio = audioSocket is null ? Task.CompletedTask : PhoneAudio.PlayAsync(
                audioSocket, value => Volatile.Write(ref audioState, (int)value), stopped.Token);
            try
            {
                Task first = await Task.WhenAny(writer, reader, serverExit).ConfigureAwait(false);
                await first.ConfigureAwait(false);
                RequestStop(DescribeFailure(serverOutput, "手机的控制连接已断开。"));
            }
            catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                string message = error is IOException && !stopped.IsCancellationRequested
                    ? "手机的控制连接已断开。\n" + error.Message : "手机的控制连接已断开。";
                RequestStop(DescribeFailure(serverOutput, message));
            }
            finally
            {
                try { await Task.WhenAll(writer, reader, serverExit, audio, displayWatch, windowWatch, wheelWatch).ConfigureAwait(false); }
                catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
                wheelDiagnostics.Close(stopReason is not null);
                Adb.Stop(server);
                server.Dispose();
                await CleanUpAsync(serial, port, remoteJar).ConfigureAwait(false);
                stopped.Dispose();
            }
            return stopReason;
        }
    }

    public static async Task<ScrcpySession> ConnectAsync(string serial, CancellationToken token, bool withAudio)
    {
        string id = Random.Shared.Next(1, int.MaxValue).ToString("x8", CultureInfo.InvariantCulture);
        string remoteJar = $"/data/local/tmp/android-input-pad-{id}.jar";
        string localJar = Path.Combine(AppContext.BaseDirectory, "deps", $"scrcpy-server-v{Version}.jar");
        string? port = null;
        Process? server = null;
        TcpClient? socket = null;
        TcpClient? audioSocket = null;
        DisplayPipe? display = null;
        var serverOutput = new ConcurrentQueue<string>();
        try
        {
            display = await DisplayPipe.ConnectAsync(serial, id, token).ConfigureAwait(false);
            await Adb.RunAsync(["-s", serial, "push", localJar, remoteJar], token).ConfigureAwait(false);
            port = await Adb.RunAsync(["-s", serial, "forward", "tcp:0", $"localabstract:scrcpy_{id}"], token)
                .ConfigureAwait(false);
            if (!int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out int portNumber) ||
                portNumber is <= 0 or > 65535)
                throw new IOException("ADB 没有返回有效的端口。");

            server = Adb.Start(["-s", serial, "shell", $"CLASSPATH={remoteJar}", "app_process", "/",
                "com.genymobile.scrcpy.Server", Version, $"scid={id}", "tunnel_forward=true", "video=false",
                withAudio ? "audio=true" : "audio=false", "audio_codec=raw", "audio_source=output",
                "control=true", "send_device_meta=false", "send_dummy_byte=true",
                "clipboard_autosync=false", "power_on=false", "log_level=warn"]);
            server.OutputDataReceived += (_, args) => RecordLine(serverOutput, args.Data);
            server.ErrorDataReceived += (_, args) => RecordLine(serverOutput, args.Data);
            server.BeginOutputReadLine();
            server.BeginErrorReadLine();

            socket = await ConnectSocketAsync(portNumber, server, token).ConfigureAwait(false);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(3));
            if (withAudio)
            {
                // scrcpy accepts audio before control. The first socket alone carries the dummy byte.
                audioSocket = socket;
                socket = new TcpClient { NoDelay = true };
                await socket.ConnectAsync(IPAddress.Loopback, portNumber, deadline.Token).ConfigureAwait(false);
            }
            await socket.GetStream().WriteAsync(HidProtocol.CreateKeyboard(), deadline.Token).ConfigureAwait(false);
            await socket.GetStream().WriteAsync(HidProtocol.CreateNavigation(), deadline.Token).ConfigureAwait(false);
            await socket.GetStream().WriteAsync(HidProtocol.CreateTouchscreen(), deadline.Token).ConfigureAwait(false);
            return new ScrcpySession(serial, id, port, remoteJar, socket, server, audioSocket, display, serverOutput);
        }
        catch (Exception error)
        {
            socket?.Dispose();
            audioSocket?.Dispose();
            if (server is not null)
            {
                Adb.Stop(server);
                server.Dispose();
            }
            await CleanUpAsync(serial, port, remoteJar).ConfigureAwait(false);
            if (display is not null)
                await display.CloseAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            throw new IOException(DescribeFailure(serverOutput, error.Message), error);
        }
    }

    public bool TrySend(byte[] message)
    {
        if (!Ready)
            return false;
        if (outgoing.Writer.TryWrite(new ControlOutput(message, null)))
            return true;
        RequestStop("控制连接拥堵，已暂停转发。请重新连接。");
        return false;
    }

    public async Task<bool> SendFocusedEditorAsync(CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, stopped.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        token = deadline.Token;
        var current = Volatile.Read(ref geometry);
        var size = new Size(current.Width, current.Height);
        const string focus = "dumpsys window | grep -m1 'mCurrentFocus=Window'";
        string original = await Adb.RunAsync(["-s", serial, "shell", focus], token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(original))
            return false;

        string file = $"/data/local/tmp/android-input-pad-editor-{Guid.NewGuid():N}.xml";
        string hierarchy = await Adb.RunAsync(["-s", serial, "shell",
            $"trap 'rm -f {file}' EXIT; uiautomator dump {file} >/dev/null && cat {file}"], token).ConfigureAwait(false);
        if (EditorSendTarget.Find(hierarchy, size, original) is not Point pixel)
            return false;
        if (await Adb.RunAsync(["-s", serial, "shell", focus], token).ConfigureAwait(false) != original ||
            current != Volatile.Read(ref geometry) || (Volatile.Read(ref pointerButtons) & 1) != 0)
            return false;

        token.ThrowIfCancellationRequested();
        Point target = InputRouter.Normalize(pixel, size);
        return TrySend([.. HidProtocol.TouchInput(target, current.Rotation, contact: true),
            .. HidProtocol.TouchInput(target, current.Rotation, contact: false)]);
    }

    public bool TrySendPointer(PointerAction action, Point position, byte buttons = 0, int wheel = 0,
        int horizontalWheel = 0)
    {
        if (!Ready)
            return false;
        if (action == PointerAction.Hide)
        {
            CancelScrolls();
            cursor.Publish(new CursorFrame(position, Visible: false));
            return true;
        }
        cursor.Publish(new CursorFrame(position, Visible: true));
        if (action == PointerAction.Scroll)
            return TryQueueScroll(position, new Point(horizontalWheel, wheel));

        byte previous = pointerButtons;
        byte next = action == PointerAction.Leave ? (byte)0 : buttons;
        bool wasPressed = (previous & 1) != 0;
        bool pressed = (next & 1) != 0;
        bool edge = action == PointerAction.Leave;
        if (edge || (next & ~previous) != 0)
            CancelScrolls();

        int rotation = Volatile.Read(ref geometry).Rotation;
        if (wasPressed && !pressed)
        {
            byte[] move = HidProtocol.TouchInput(position, rotation, contact: true);
            byte[] up = HidProtocol.TouchInput(position, rotation, contact: false);
            if (!TrySend([.. move, .. up]))
                return false;
        }
        else if (pressed && !wasPressed)
        {
            if (!TrySend(HidProtocol.TouchInput(position, rotation, contact: true)))
                return false;
        }
        else if (pressed && outgoing.Reader.Count < 16)
        {
            outgoing.Writer.TryWrite(new ControlOutput(HidProtocol.TouchInput(position, rotation, contact: true), null));
        }

        byte actions = MouseShortcuts.Map(next);
        if (actions != navigationActions && !TrySend(HidProtocol.NavigationInput(actions)))
            return false;
        navigationActions = actions;
        pointerButtons = next;
        return true;
    }

    public bool TryScrollWithArrow(int direction)
    {
        if (!Ready || Volatile.Read(ref douyinArrowScroll) == 0 || !cursor.Current.Visible)
            return false;

        // The comments sheet covers the lower part of the video, regardless of the cursor position.
        var start = new Point(32768, direction < 0 ? 50500 : 38800);
        return TryQueueScroll(start, new Point(0, Math.Sign(direction)));
    }

    public void RecordWheelInput(bool fromWindow) => wheelDiagnostics.Received(fromWindow);

    public bool DiscardWheelWhileScrolling()
    {
        lock (scrollGate)
        {
            if (activeScroll is null)
                return false;
            wheelDiagnostics.Discarded();
            return true;
        }
    }

    private bool TryQueueScroll(Point position, Point scroll)
    {
        if (scroll.IsEmpty)
            return true;
        // A wheel swipe and a held left drag share the same Android touch contact.
        if ((pointerButtons & 1) != 0)
        {
            wheelDiagnostics.Blocked();
            return true;
        }

        lock (scrollGate)
        {
            if (activeScroll is not null)
            {
                wheelDiagnostics.Discarded();
                return true;
            }

            var gesture = new ScrollGesture(position, scroll);
            if (!outgoing.Writer.TryWrite(new ControlOutput(null, gesture)))
                return false;
            activeScroll = gesture;
            wheelDiagnostics.Queued();
            return true;
        }
    }

    private void CancelScrolls()
    {
        lock (scrollGate)
        {
            if (activeScroll is not { } gesture)
                return;
            Volatile.Write(ref gesture.Cancelled, 1);
            activeScroll = null;
        }
    }

    public void RequestStop(string? reason = null)
    {
        if (Interlocked.Exchange(ref stopping, 1) != 0)
            return;
        stopReason = reason;
        CancelScrolls();
        outgoing.Writer.TryComplete();
        stopped.Cancel();
        socket.Dispose();
        audioSocket?.Dispose();
    }

    private async Task WriteAsync(NetworkStream stream, CancellationToken token)
    {
        await foreach (var item in outgoing.Reader.ReadAllAsync(token).ConfigureAwait(false))
        {
            if (item.Report is byte[] message)
                await stream.WriteAsync(message, token).ConfigureAwait(false);
            else if (item.Scroll is { } gesture)
                await WriteQueuedScrollAsync(stream, gesture, token).ConfigureAwait(false);
        }
    }

    private async Task WriteQueuedScrollAsync(NetworkStream stream, ScrollGesture gesture, CancellationToken token)
    {
        try
        {
            if (await WriteScrollAsync(stream, gesture, token).ConfigureAwait(false))
                wheelDiagnostics.Sent();
            else
                wheelDiagnostics.Interrupted();
        }
        finally
        {
            lock (scrollGate)
            {
                if (activeScroll == gesture)
                    activeScroll = null;
            }
        }
    }

    private async Task<bool> WriteScrollAsync(NetworkStream stream, ScrollGesture gesture, CancellationToken token)
    {
        if (Volatile.Read(ref gesture.Cancelled) != 0)
            return false;

        const int singleSwipe = 18000;
        const int multiSwipe = 25000;
        Point wheel = gesture.Wheel;
        Point position = gesture.Position;
        int dx = -Math.Sign(wheel.X) * singleSwipe;
        int dy = Math.Sign(wheel.Y) * (wheel.Y is < -1 or > 1 ? multiSwipe : singleSwipe);
        var start = new Point(
            Math.Clamp(position.X, 3500 + Math.Max(0, -dx), 62035 - Math.Max(0, dx)),
            Math.Clamp(position.Y, 3500 + Math.Max(0, -dy), 62035 - Math.Max(0, dy)));
        int rotation = Volatile.Read(ref geometry).Rotation;
        Point last = start;
        const int intervals = 5;
        bool contact = false;
        for (int step = 0; step <= intervals; step++)
        {
            if (Volatile.Read(ref gesture.Cancelled) != 0)
                break;
            last = new Point(start.X + dx * step / intervals, start.Y + dy * step / intervals);
            await stream.WriteAsync(HidProtocol.TouchInput(last, rotation, contact: true), token)
                .ConfigureAwait(false);
            contact = true;
            if (step < intervals)
                await Task.Delay(17, token).ConfigureAwait(false);
        }
        if (contact)
            await stream.WriteAsync(HidProtocol.TouchInput(last, rotation, contact: false), token).ConfigureAwait(false);
        return contact && Volatile.Read(ref gesture.Cancelled) == 0;
    }

    private async Task WatchDisplayAsync(DisplayPipe initial, string id, CancellationToken token)
    {
        DisplayPipe? display = initial;
        int retryDelay = 250;
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (display is null)
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(5));
                    display = await DisplayPipe.ConnectAsync(serial, id, deadline.Token).ConfigureAwait(false);
                }
                Volatile.Write(ref geometry, display.Initial);
                await display.WatchAsync(cursor, value =>
                {
                    Volatile.Write(ref geometry, value);
                    Volatile.Write(ref cursorReady, 1);
                    retryDelay = 250;
                }, token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException or
                ObjectDisposedException or System.ComponentModel.Win32Exception)
            {
                if (!token.IsCancellationRequested)
                    Volatile.Write(ref cursorFault, error.Message);
                Volatile.Write(ref cursorReady, 0);
            }
            finally
            {
                if (display is not null)
                    await display.CloseAsync().ConfigureAwait(false);
                display = null;
            }
            await Task.Delay(retryDelay, token).ConfigureAwait(false);
            retryDelay = Math.Min(retryDelay * 2, 4000);
        }
    }

    private async Task WatchArrowContextAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            bool scroll = false;
            if (cursor.Current.Visible)
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(1));
                try
                {
                    string window = await Adb.RunAsync(["-s", serial, "shell",
                        "dumpsys window displays | grep -E 'mCurrentFocus=|type=ime .*visible='"], deadline.Token)
                        .ConfigureAwait(false);
                    if (IsDouyinArrowContext(window))
                    {
                        // Read only the active editor's input type. The IME may be hidden with a hardware keyboard.
                        string editor = await Adb.RunAsync(["-s", serial, "shell", """
                            dumpsys input_method | awk '/^[[:space:]]*(curEditorInfo|mCurAttribute):/ && !seen {
                                seen=1; if ($2=="null") print "inputType=0x0"; else editor=1
                            }
                            editor && /^[[:space:]]*inputType=/ { print $1; editor=0 }'
                            """], deadline.Token).ConfigureAwait(false);
                        scroll = editor.Trim() == "inputType=0x0";
                    }
                }
                catch (Exception error) when (error is IOException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
            }
            Volatile.Write(ref douyinArrowScroll, scroll ? 1 : 0);
            await Task.Delay(700, token).ConfigureAwait(false);
        }
    }

    internal static bool IsDouyinArrowContext(string state)
    {
        string[] lines = state.Split('\n');
        string? focus = lines.FirstOrDefault(line => line.Contains("mCurrentFocus=", StringComparison.Ordinal));
        return focus?.Contains(" com.ss.android.ugc.aweme/", StringComparison.Ordinal) == true &&
            !lines.Any(line => line.Contains("type=ime ", StringComparison.Ordinal) &&
                line.Contains("visible=true", StringComparison.Ordinal));
    }

    private sealed class ScrollGesture(Point position, Point wheel)
    {
        public Point Position { get; } = position;
        public Point Wheel { get; } = wheel;
        public int Cancelled;
    }

    private readonly record struct ControlOutput(byte[]? Report, ScrollGesture? Scroll);

    private static async Task ReadAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[1024];
        while (await stream.ReadAsync(buffer, token).ConfigureAwait(false) != 0)
        {
            // UHID output, such as keyboard LED state. Drain to keep the control channel responsive.
        }
    }

    private static async Task<TcpClient> ConnectSocketAsync(int port, Process server, CancellationToken token)
    {
        for (int attempt = 0; attempt < 28 && !server.HasExited; attempt++)
        {
            var client = new TcpClient { NoDelay = true };
            bool connected = false;
            using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            readTimeout.CancelAfter(TimeSpan.FromMilliseconds(600));
            try
            {
                await client.ConnectAsync(IPAddress.Loopback, port, readTimeout.Token).ConfigureAwait(false);
                var hello = new byte[1];
                await client.GetStream().ReadExactlyAsync(hello, readTimeout.Token).ConfigureAwait(false);
                connected = hello[0] == 0;
                if (connected)
                    return client;
            }
            catch (Exception error) when (error is IOException or SocketException ||
                error is OperationCanceledException && !token.IsCancellationRequested) { }
            finally
            {
                if (!connected)
                    client.Dispose();
            }
            await Task.Delay(150, token).ConfigureAwait(false);
        }
        throw new IOException("安卓控制服务未响应。请解锁手机并确认无线调试或 USB 调试已授权。");
    }

    private static async Task CleanUpAsync(string serial, string? port, string remoteJar)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            if (port is not null && int.TryParse(port, out _))
                await Adb.RunAsync(["-s", serial, "forward", "--remove", $"tcp:{port}"], deadline.Token).ConfigureAwait(false);
            await Adb.RunAsync(["-s", serial, "shell", "rm", "-f", remoteJar], deadline.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
    }

    private static void RecordLine(ConcurrentQueue<string> lines, string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;
        lines.Enqueue(line);
        while (lines.Count > 8)
            lines.TryDequeue(out _);
    }

    private static string DescribeFailure(ConcurrentQueue<string> lines, string fallback)
    {
        string detail = string.Join(Environment.NewLine, lines);
        return detail.Length == 0 ? fallback : fallback + Environment.NewLine + detail;
    }
}
