using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AndroidInputPad;

internal sealed class InputRouter : IDisposable, IMessageFilter
{
    private readonly Control pad;
    private readonly Form? owner;
    private readonly ScrcpySession session;
    private readonly Action<string>? sendStatus;
    private KeyboardSendMode sendMode;
    private CancellationTokenSource? pendingSend;
    private readonly System.Windows.Forms.Timer pointerTimer = new() { Interval = 16 };
    private readonly HookProcedure mouseProcedure;
    private readonly HookProcedure keyboardProcedure;
    private readonly HashSet<byte> capturedKeys = [];
    private readonly HashSet<byte> scrollKeys = [];
    private readonly HashSet<byte> localKeys = [];
    private readonly HashSet<byte> phoneKeys = [];
    private IntPtr mouseHook;
    private IntPtr keyboardHook;
    private bool refreshKeyboardHook;
    private long keyboardHookInstalledAt;
    private Point? lastPoint;
    private Point? lastSent;
    private long positionSentAt;
    private long hideAt;
    private byte capturedButtons;
    private byte localButtons;
    private byte phoneButtons;
    private int verticalWheelRemainder;
    private int horizontalWheelRemainder;

    public bool Active { get; private set; }

    public InputRouter(Control pad, ScrcpySession session, KeyboardSendMode sendMode = KeyboardSendMode.Native,
        Action<string>? sendStatus = null)
    {
        this.pad = pad;
        owner = pad.FindForm();
        this.session = session;
        this.sendMode = sendMode;
        this.sendStatus = sendStatus;
        mouseProcedure = MouseHook;
        keyboardProcedure = KeyboardHook;
        try
        {
            IntPtr module = GetModuleHandle(null);
            mouseHook = SetWindowsHookEx(14, mouseProcedure, module, 0); // WH_MOUSE_LL
            if (mouseHook == IntPtr.Zero)
                throw new Win32Exception();
            keyboardHook = SetWindowsHookEx(13, keyboardProcedure, module, 0); // WH_KEYBOARD_LL
            if (keyboardHook == IntPtr.Zero)
                throw new Win32Exception();
            keyboardHookInstalledAt = Environment.TickCount64;
            Application.AddMessageFilter(this);
            pad.MouseWheel += OnWindowWheel;
            if (owner is not null)
                owner.MouseWheel += OnWindowWheel;
            pointerTimer.Tick += (_, _) => UpdateTarget();
            pointerTimer.Start();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // Also called when the window moves, minimizes or becomes covered without a mouse event.
    public void UpdateTarget()
    {
        Point cursor = Cursor.Position;
        long now = Environment.TickCount64;
        if (UpdateTarget(cursor))
        {
            lastPoint = cursor;
            Point position = Normalize(pad.PointToClient(cursor), pad.ClientSize);
            if (position != lastSent)
                SendPosition(position, phoneButtons);
        }
        else if (hideAt != 0 && now >= hideAt)
        {
            hideAt = 0;
            session.TrySendPointer(PointerAction.Hide, Point.Empty);
        }

        if (refreshKeyboardHook)
        {
            refreshKeyboardHook = false;
            if (Active)
                ReinstallKeyboardHook();
        }
    }

    private bool UpdateTarget(Point point)
    {
        bool inside = session.Ready && pad.Visible && pad.Enabled && pad.IsHandleCreated &&
            WindowFromPoint(point) == pad.Handle;
        if (inside != Active)
        {
            Active = inside;
            pad.Invalidate();
            if (inside)
            {
                refreshKeyboardHook = true;
                lastPoint = point;
                hideAt = 0;
                SendPosition(Normalize(pad.PointToClient(point), pad.ClientSize), phoneButtons);
            }
            else
            {
                if (lastPoint is Point previous && pad.IsHandleCreated)
                {
                    Rectangle bounds = pad.RectangleToScreen(pad.ClientRectangle);
                    bool crossedEdge = !bounds.Contains(point);
                    Point stop = crossedEdge ? ExitPoint(bounds, previous, point) : previous;
                    session.TrySendPointer(PointerAction.Leave, Normalize(pad.PointToClient(stop), bounds.Size));
                    hideAt = Environment.TickCount64 + (crossedEdge ? 350 : 1);
                }
                ReleasePhoneInput();
            }
        }
        return inside;
    }

    private IntPtr MouseHook(int code, IntPtr message, IntPtr data)
    {
        if (code != 0)
            return CallNextHookEx(IntPtr.Zero, code, message, data);

        var input = Marshal.PtrToStructure<MouseInput>(data);
        bool inside = UpdateTarget(input.Position);
        int kind = message.ToInt32();
        switch (kind)
        {
            case 0x0200: // WM_MOUSEMOVE
                if (inside)
                {
                    lastPoint = input.Position;
                    // Keep hover responsive without flooding the link on high-polling-rate mice.
                    if (Stopwatch.GetElapsedTime(positionSentAt).TotalMilliseconds >= 8)
                    {
                        Point position = Normalize(pad.PointToClient(input.Position), pad.ClientSize);
                        if (position != lastSent)
                            SendPosition(position, phoneButtons);
                    }
                }
                break;
            case 0x020A: // WM_MOUSEWHEEL
            case 0x020E: // WM_MOUSEHWHEEL
                if (inside)
                {
                    session.RecordWheelInput(fromWindow: false);
                    if (HandleWheel(input.Position, kind == 0x020E, unchecked((short)(input.Data >> 16))))
                        return (IntPtr)1;
                }
                break;
            case >= 0x0201 and <= 0x0209:
            case 0x020B:
            case 0x020C:
                if (HandleButton(input.Position, kind, input.Data, inside))
                    return (IntPtr)1;
                break;
        }
        // Keep the desktop pointer free to cross the edge of the pad.
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private void OnWindowWheel(object? sender, MouseEventArgs e)
    {
        // A wheel event consumed by the low-level hook never reaches the window.
        if (sender is not Control control || e is not HandledMouseEventArgs { Handled: false } wheel)
            return;

        Point point = control.PointToScreen(wheel.Location);
        if (!UpdateTarget(point))
            return;

        session.RecordWheelInput(fromWindow: true);
        wheel.Handled = HandleWheel(point, horizontal: false, wheel.Delta);
    }

    private bool HandleWheel(Point point, bool horizontal, int delta)
    {
        ref int remainder = ref (horizontal ? ref horizontalWheelRemainder : ref verticalWheelRemainder);
        if (session.DiscardWheelWhileScrolling())
        {
            remainder = 0;
            return true;
        }

        int total = remainder + delta;
        const int ticksPerStep = 120;
        int steps = total / ticksPerStep;
        if (steps != 0)
            CancelPendingSend();
        if (steps != 0 && !session.TrySendPointer(PointerAction.Scroll,
            Normalize(pad.PointToClient(point), pad.ClientSize),
            wheel: horizontal ? 0 : steps, horizontalWheel: horizontal ? steps : 0))
            return false;

        remainder = total % ticksPerStep;
        return true;
    }

    internal static Point Normalize(Point point, Size size) =>
        new(NormalizeAxis(point.X, size.Width), NormalizeAxis(point.Y, size.Height));

    private static int NormalizeAxis(int value, int span)
    {
        int last = Math.Max(1, span - 1);
        return (int)((Math.Clamp(value, 0, last) * 65535L + last / 2) / last);
    }

    // Project a skipped outside mouse sample back to the first edge it crossed.
    internal static Point ExitPoint(Rectangle bounds, Point from, Point to)
    {
        if (bounds.Width < 1 || bounds.Height < 1)
            return bounds.Location;
        int right = bounds.Right - 1;
        int bottom = bounds.Bottom - 1;
        from.X = Math.Clamp(from.X, bounds.Left, right);
        from.Y = Math.Clamp(from.Y, bounds.Top, bottom);
        double fraction = 1;
        if (to.X < bounds.Left || to.X > right)
        {
            int edge = to.X < bounds.Left ? bounds.Left : right;
            fraction = (double)(edge - from.X) / (to.X - from.X);
        }
        if (to.Y < bounds.Top || to.Y > bottom)
        {
            int edge = to.Y < bounds.Top ? bounds.Top : bottom;
            fraction = Math.Min(fraction, (double)(edge - from.Y) / (to.Y - from.Y));
        }
        return new Point(
            Math.Clamp(from.X + (int)Math.Round((to.X - from.X) * fraction), bounds.Left, right),
            Math.Clamp(from.Y + (int)Math.Round((to.Y - from.Y) * fraction), bounds.Top, bottom));
    }

    private bool SendPosition(Point position, byte buttons)
    {
        if (!session.TrySendPointer(PointerAction.Move, position, buttons))
            return false;
        lastSent = position;
        positionSentAt = Stopwatch.GetTimestamp();
        return true;
    }

    private bool HandleButton(Point point, int kind, uint data, bool inside)
    {
        byte button = kind switch
        {
            0x0201 or 0x0202 => 1,
            0x0204 or 0x0205 => 2,
            0x0207 or 0x0208 => 4,
            0x020B or 0x020C => (byte)((data >> 16) == 1 ? 8 : 16),
            _ => 0
        };
        if (button == 0)
            return false;

        bool down = kind is 0x0201 or 0x0204 or 0x0207 or 0x020B;
        if (!down)
        {
            localButtons &= (byte)~button;
            if ((capturedButtons & button) == 0)
                return false;
            capturedButtons &= (byte)~button;
            if ((phoneButtons & button) != 0)
            {
                phoneButtons &= (byte)~button;
                SendPosition(Normalize(pad.PointToClient(point), pad.ClientSize), phoneButtons);
            }
            return true;
        }
        if (!inside || (localButtons & button) != 0)
        {
            localButtons |= button;
            return false;
        }
        CancelPendingSend();
        byte next = (byte)(phoneButtons | button);
        if (!SendPosition(Normalize(pad.PointToClient(point), pad.ClientSize), next))
            return false;
        capturedButtons |= button;
        phoneButtons = next;
        return true;
    }

    private IntPtr KeyboardHook(int code, IntPtr message, IntPtr data)
    {
        if (code == 0)
        {
            var input = Marshal.PtrToStructure<KeyboardInput>(data);
            bool down = message.ToInt32() is 0x0100 or 0x0104; // WM_KEYDOWN / WM_SYSKEYDOWN
            if (RouteKey(input.VirtualKey, input.ScanCode, (input.Flags & 1) != 0, down))
                return (IntPtr)1;
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    public bool PreFilterMessage(ref Message message)
    {
        if (message.Msg is not (0x0100 or 0x0101 or 0x0104 or 0x0105) ||
            owner is not { IsHandleCreated: true } ||
            (message.HWnd != owner.Handle && !IsChild(owner.Handle, message.HWnd)))
            return false;

        // A key consumed by the low-level hook does not reach the window's message queue.
        uint flags = unchecked((uint)message.LParam.ToInt64());
        bool down = message.Msg is 0x0100 or 0x0104;
        bool handled = RouteKey((uint)message.WParam.ToInt64(), (flags >> 16) & 0xFF,
            (flags & (1u << 24)) != 0, down, freshPress: down && (flags & (1u << 30)) == 0);
        if (handled && Active && Environment.TickCount64 - keyboardHookInstalledAt >= 1000)
            refreshKeyboardHook = true;
        return handled;
    }

    private bool RouteKey(uint virtualKey, uint scan, bool extended, bool down, bool freshPress = false)
    {
        if (scan == 0)
        {
            uint mapped = MapVirtualKey(virtualKey, 4); // MAPVK_VK_TO_VSC_EX
            scan = mapped & 0xFF;
            extended |= (mapped >> 8) == 0xE0;
        }
        byte key = HidProtocol.KeyUsage(scan, virtualKey, extended);
        if (key == 0)
            return false;

        bool inside = UpdateTarget(Cursor.Position);
        if (freshPress)
        {
            // The Windows message marks a new press even if an earlier release was missed.
            HandleKey(key, down: false, inside);
        }
        return HandleKey(key, down, inside);
    }

    private void ReinstallKeyboardHook()
    {
        keyboardHookInstalledAt = Environment.TickCount64;
        // Windows may silently remove a timed-out hook. Install the replacement before removing the old one.
        IntPtr replacement = SetWindowsHookEx(13, keyboardProcedure, GetModuleHandle(null), 0);
        if (replacement == IntPtr.Zero)
            return;
        UnhookWindowsHookEx(keyboardHook);
        keyboardHook = replacement;
    }

    private bool HandleKey(byte key, bool down, bool inside)
    {
        if (!down)
        {
            localKeys.Remove(key);
            scrollKeys.Remove(key);
            if (!capturedKeys.Remove(key))
                return false;
            if (phoneKeys.Remove(key))
                session.TrySend(HidProtocol.KeyboardInput(phoneKeys));
            return true;
        }
        int scroll = key == 0x52 ? 1 : key == 0x51 ? -1 : 0;
        if (capturedKeys.Contains(key))
        {
            if (inside && scrollKeys.Contains(key))
                session.TryScrollWithArrow(scroll);
            return true; // Android repeats native keys. Windows repeats the swipe shortcut.
        }
        if (!inside || localKeys.Contains(key))
        {
            localKeys.Add(key);
            return false;
        }
        CancelPendingSend();
        if (IsSendShortcut(sendMode, key, phoneKeys))
        {
            capturedKeys.Add(key);
            pendingSend = new CancellationTokenSource();
            _ = SendEditorAsync(pendingSend);
            return true;
        }
        if (scroll != 0 && !phoneKeys.Any(usage => usage >= 0xE0) && session.TryScrollWithArrow(scroll))
        {
            capturedKeys.Add(key);
            scrollKeys.Add(key);
            return true;
        }
        phoneKeys.Add(key);
        if (session.TrySend(HidProtocol.KeyboardInput(phoneKeys)))
        {
            capturedKeys.Add(key);
            return true;
        }
        phoneKeys.Remove(key);
        return false;
    }

    public void SetKeyboardSendMode(KeyboardSendMode value)
    {
        CancelPendingSend();
        sendMode = value;
    }

    internal static bool IsSendShortcut(KeyboardSendMode mode, byte key, HashSet<byte> keys)
    {
        if (mode == KeyboardSendMode.Native || key is not (0x28 or 0x58) ||
            keys.Any(usage => usage >= 0xE0 && usage is not (0xE1 or 0xE5)))
            return false;
        bool shift = keys.Contains(0xE1) || keys.Contains(0xE5);
        return shift ? mode == KeyboardSendMode.ShiftEnter : mode == KeyboardSendMode.Enter;
    }

    private async Task SendEditorAsync(CancellationTokenSource request)
    {
        try
        {
            sendStatus?.Invoke("正在查找手机输入框的发送按钮…");
            bool activated = await session.SendFocusedEditorAsync(request.Token);
            if (!request.IsCancellationRequested)
                sendStatus?.Invoke(activated ? "已点击手机发送按钮" : "未找到可用的发送按钮 · 请在手机上发送");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or OperationCanceledException or Win32Exception or ObjectDisposedException)
        {
            if (!request.IsCancellationRequested)
                sendStatus?.Invoke("手机未确认发送操作");
        }
        finally
        {
            if (pendingSend == request)
                pendingSend = null;
            request.Dispose();
        }
    }

    private void CancelPendingSend()
    {
        var request = pendingSend;
        pendingSend = null;
        request?.Cancel();
    }

    private void ReleasePhoneInput()
    {
        CancelPendingSend();
        scrollKeys.Clear();
        if (phoneKeys.Count > 0)
        {
            phoneKeys.Clear();
            session.TrySend(HidProtocol.KeyboardInput(phoneKeys));
        }
        phoneButtons = 0;
        lastPoint = null;
        lastSent = null;
        verticalWheelRemainder = 0;
        horizontalWheelRemainder = 0;
    }

    public void Dispose()
    {
        pointerTimer.Dispose();
        Application.RemoveMessageFilter(this);
        pad.MouseWheel -= OnWindowWheel;
        if (owner is not null)
            owner.MouseWheel -= OnWindowWheel;
        if (Active && lastSent is Point current)
            session.TrySendPointer(PointerAction.Leave, current);
        session.TrySendPointer(PointerAction.Hide, Point.Empty);
        ReleasePhoneInput();
        if (keyboardHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(keyboardHook);
            keyboardHook = IntPtr.Zero;
        }
        if (mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(mouseHook);
            mouseHook = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public Point Position;
        public uint Data;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public uint VirtualKey;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    private delegate IntPtr HookProcedure(int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int id, HookProcedure procedure, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(IntPtr parent, IntPtr window);

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? module);
}
