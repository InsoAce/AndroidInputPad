using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace AndroidInputPad;

internal sealed class MainForm : Form
{
    private readonly DeskTheme.DeviceSelect devices = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed,
        BackColor = DeskTheme.Card, ForeColor = DeskTheme.Text, ItemHeight = 26, FlatStyle = FlatStyle.Flat,
        IntegralHeight = false, DropDownHeight = 190, Margin = new Padding(0, 3, 7, 3), AccessibleName = "选择手机"
    };
    private readonly DeskTheme.ActionButton refresh = new() { Text = "刷新", Dock = DockStyle.Fill, Margin = new Padding(0, 0, 5, 0) };
    private readonly DeskTheme.ActionButton wifi = new()
    {
        Text = "扫码连接", Dock = DockStyle.Fill, Margin = new Padding(7, 0, 0, 0), Symbol = DeskTheme.ButtonSymbol.Scan
    };
    private readonly DeskTheme.ActionButton connect = new(primary: true)
    {
        Text = "开始控制", Dock = DockStyle.Fill, Margin = Padding.Empty, Symbol = DeskTheme.ButtonSymbol.Start
    };
    private readonly DeskTheme.ActionButton manage = new() { Text = "管理", Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly DeskTheme.ConnectionBadge badge = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 8) };
    private readonly DeviceBook deviceBook;
    private readonly WindowPreferences preferences;
    private readonly ToolTip hints = new();
    private readonly DeskTheme.Toggle playAudio = new()
    {
        Text = "手机音频", Checked = true, AutoSize = true, FlatStyle = FlatStyle.Flat,
        Dock = DockStyle.Fill, MinimumSize = new Size(83, 0), Margin = Padding.Empty
    };
    private readonly DeskTheme.Toggle pinWindow = new()
    {
        Text = "窗口置顶", AutoSize = true, FlatStyle = FlatStyle.Flat,
        Dock = DockStyle.Fill, Margin = Padding.Empty
    };
    private readonly Label audioStatus = new()
    {
        AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = DeskTheme.Muted, Margin = new Padding(5, 0, 3, 0)
    };
    private readonly Label status = new()
    {
        AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = DeskTheme.Muted, Margin = Padding.Empty, AccessibleName = "连接详情"
    };
    private readonly PadSurface pad = new() { Dock = DockStyle.Fill, TabStop = false };
    private readonly System.Windows.Forms.Timer targetTimer = new() { Interval = 100 };
    private readonly CancellationTokenSource lifetime = new();
    private ScrcpySession? session;
    private Adb.Device? sessionDevice;
    private InputRouter? router;
    private CancellationTokenSource? reconnect;
    private Task? currentWork;
    private long connectedAt;
    private int quickDisconnects;
    private string statusMessage = "";
    private bool closing;
    private bool closed;

    public MainForm() : this(new WindowPreferences(), new DeviceBook()) { }

    internal MainForm(WindowPreferences preferences, DeviceBook deviceBook)
    {
        this.preferences = preferences;
        this.deviceBook = deviceBook;
        Text = "Android Input Pad";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(376, 682);
        StartPosition = FormStartPosition.CenterScreen;
        pinWindow.Checked = TopMost = preferences.ReadTopMost();
        MaximizeBox = false;
        Font = new Font("Microsoft YaHei UI", 9F);
        DeskTheme.Apply(this);
        connect.Font = new Font(Font.FontFamily, 10F, FontStyle.Bold);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(19, 12, 19, 11)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 4) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
        header.Controls.Add(new Label
        {
            Text = "Input Pad", Dock = DockStyle.Fill, Margin = Padding.Empty,
            TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI Semibold", 20F), AutoEllipsis = true
        }, 0, 0);
        header.Controls.Add(badge, 1, 0);

        var deviceRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 1, 0, 9)
        };
        deviceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        deviceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 53));
        deviceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 50));
        deviceRow.Controls.Add(devices, 0, 0);
        deviceRow.Controls.Add(refresh, 1, 0);
        deviceRow.Controls.Add(manage, 2, 0);
        devices.DrawItem += DrawDevice;
        var sound = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 0, 0, 4)
        };
        sound.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        sound.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        sound.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        sound.Controls.Add(playAudio, 0, 0);
        sound.Controls.Add(audioStatus, 1, 0);
        sound.Controls.Add(pinWindow, 2, 0);
        var commands = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty
        };
        commands.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        commands.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        commands.Controls.Add(connect, 0, 0);
        commands.Controls.Add(wifi, 1, 0);
        pad.Margin = new Padding(0, 0, 0, 5);
        pad.IsActive = () => router?.Active == true;
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(deviceRow, 0, 1);
        layout.Controls.Add(pad, 0, 2);
        layout.Controls.Add(sound, 0, 3);
        layout.Controls.Add(commands, 0, 4);
        layout.Controls.Add(status, 0, 5);
        Controls.Add(layout);

        devices.SelectedIndexChanged += (_, _) => UpdateButtons();
        refresh.Click += (_, _) => StartWork(() => RefreshDevicesAsync());
        wifi.Click += (_, _) => ConnectWifi();
        manage.Click += (_, _) => OpenDeviceManager();
        pinWindow.CheckedChanged += (_, _) => ChangeTopMost();
        connect.Click += (_, _) =>
        {
            if (reconnect is not null)
            {
                reconnect.Cancel();
                return;
            }
            quickDisconnects = 0;
            StartWork(ToggleControlAsync);
        };
        Shown += (_, _) => StartWork(InitializeAsync);
        targetTimer.Tick += (_, _) =>
        {
            UpdateAudioStatus();
            UpdateConnectionStatus();
        };
        targetTimer.Start();
        UpdateButtons();
        SetStatus("正在查找安卓设备…");
    }

    private void DrawDevice(object? sender, DrawItemEventArgs e)
    {
        bool highlighted = (e.State & DrawItemState.Selected) != 0 && devices.DroppedDown;
        using var surface = new SolidBrush(highlighted ? DeskTheme.Hover : DeskTheme.Card);
        e.Graphics.FillRectangle(surface, e.Bounds);
        Adb.Device? device = e.Index >= 0 && e.Index < devices.Items.Count ? devices.Items[e.Index] as Adb.Device : null;
        string label = device is null ? "选择手机" : devices.GetItemText(device) ?? "";
        var bounds = e.Bounds;
        bounds.Offset(7 * DeviceDpi / 96, 0);
        bounds.Width -= 12 * DeviceDpi / 96;
        TextRenderer.DrawText(e.Graphics, label, devices.Font, bounds,
            device?.State == "device" ? DeskTheme.Text : DeskTheme.Muted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    }

    private async Task InitializeAsync()
    {
        await RefreshDevicesAsync();
        if (closing)
            return;
        var options = devices.Items.OfType<Adb.Device>().ToArray();
        if (options.Count(device => device.State == "device") == 1)
            await ToggleControlAsync();
        else if (options is [{ State: "offline" } saved] &&
                 saved.Transports.Append(saved.Serial).Any(Adb.IsEndpoint))
            await ReconnectAsync(saved);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var work = UpdateMinimumSize();
        Size = new Size(Math.Min(Width, work.Width), Math.Min(Height, work.Height));
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateMinimumSize();
    }

    private Rectangle UpdateMinimumSize()
    {
        Rectangle work = Screen.FromControl(this).WorkingArea;
        Size minimum = SizeFromClientSize(LogicalToDeviceUnits(new Size(300, 391)));
        MinimumSize = new Size(Math.Min(minimum.Width, work.Width), Math.Min(minimum.Height, work.Height));
        return work;
    }

    private void StartWork(Func<Task> action)
    {
        if (closing || currentWork is { IsCompleted: false })
            return;
        currentWork = RunAsync();
        UpdateButtons();
        _ = UpdateAfterWorkAsync(currentWork);

        async Task RunAsync()
        {
            try { await action(); }
            catch (OperationCanceledException) when (closing) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or TimeoutException or Win32Exception or OperationCanceledException)
            {
                if (!closing)
                {
                    SetStatus("操作失败");
                    ShowDetails(error.Message);
                }
            }
        }
    }

    private async Task UpdateAfterWorkAsync(Task work)
    {
        await work;
        if (!closing)
            UpdateButtons();
    }

    private async Task RefreshDevicesAsync(string? preferredAddress = null, bool restore = false, bool showStatus = true)
    {
        if (showStatus)
            SetStatus("正在查找安卓设备…");
        string? previous = (devices.SelectedItem as Adb.Device)?.Identity;
        List<Adb.Device> found = await Adb.DevicesAsync(lifetime.Token, preferredSerial: preferredAddress);
        if (closing)
            return;

        var available = deviceBook.Refresh(found, restore ? preferredAddress : null);
        var selected = available.FirstOrDefault(device => device.Identity == sessionDevice?.Identity)
            ?? available.FirstOrDefault(device =>
                device.State == "device" && (device.Serial == preferredAddress || device.Transports.Contains(preferredAddress)))
            ?? available.FirstOrDefault(device => device.Identity == previous && device.State == "device")
            ?? available.FirstOrDefault(device => device.State == "device")
            ?? available.FirstOrDefault();
        devices.Items.Clear();
        devices.Items.AddRange(available.Cast<object>().ToArray());
        if (selected is not null)
            devices.SelectedItem = selected;

        if (showStatus)
            SetStatus(selected?.State switch
            {
                "device" => "设备就绪，点击「开始控制」",
                "unauthorized" => "请在手机上确认调试授权，再刷新",
                null => "未找到手机。请选择扫码连接或 USB",
                _ => "手机当前离线，请检查连接后刷新"
            });
        UpdateButtons();
    }

    private void ConnectWifi()
    {
        using var qr = new QrPairDialog(Font) { TopMost = TopMost };
        DialogResult result = qr.ShowDialog(this);
        if (result == DialogResult.OK && qr.PairedDevice is { } paired)
        {
            StartWork(async () =>
            {
                await RefreshDevicesAsync(paired.Serial, restore: true);
                if (devices.SelectedItem is Adb.Device selected &&
                    (selected.Serial == paired.Serial || selected.Transports.Contains(paired.Serial)))
                    await ToggleControlAsync();
            });
        }
        else if (result == DialogResult.Retry)
        {
            ConnectWifiManually();
        }
    }

    private void ConnectWifiManually()
    {
        using var dialog = new WifiDialog(Font) { TopMost = TopMost };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        string address = dialog.Address;
        string pairAddress = dialog.PairAddress;
        string code = dialog.PairCode;
        StartWork(async () =>
        {
            SetStatus("正在连接无线调试…");
            await Adb.ConnectWifiAsync(address, pairAddress, code, lifetime.Token);
            await RefreshDevicesAsync(address, restore: true);
            if (!closing && devices.SelectedItem is Adb.Device { State: "device" } selected &&
                (selected.Serial == address || selected.Transports.Contains(address)))
                await ToggleControlAsync();
        });
    }

    private async Task ToggleControlAsync()
    {
        if (session is not null)
        {
            SetStatus("正在停止控制…");
            await StopSessionAsync();
            if (!closing)
                SetStatus("已停止控制");
            return;
        }
        if (devices.SelectedItem is not Adb.Device { State: "device" } device)
            return;

        SetStatus("正在启动手机控制…");
        await StartDeviceAsync(device, lifetime.Token);
    }

    private async Task StartDeviceAsync(Adb.Device device, CancellationToken token)
    {
        var connection = await ScrcpySession.ConnectAsync(device.Serial, token, playAudio.Checked);
        if (closing || token.IsCancellationRequested)
        {
            connection.RequestStop();
            await connection.Completion;
            token.ThrowIfCancellationRequested();
            return;
        }
        try
        {
            if (!connection.Ready)
                throw new IOException(await connection.Completion ?? "手机的控制连接已断开。");
            router = new InputRouter(pad, connection);
        }
        catch
        {
            connection.RequestStop();
            await connection.Completion;
            throw;
        }
        session = connection;
        sessionDevice = device;
        connectedAt = Environment.TickCount64;
        router.UpdateTarget();
        UpdateAudioStatus();
        hints.SetToolTip(status, null);
        SetStatus("鼠标移入空白区域即可控制");
        _ = ObserveSessionAsync(connection);
    }

    private async Task ObserveSessionAsync(ScrcpySession connection)
    {
        string? reason = await connection.Completion;
        if (connection != session || closing)
            return;

        if (currentWork is { IsCompleted: false } pending)
            await pending;
        if (connection != session || closing || sessionDevice is not { } device)
            return;
        quickDisconnects = Environment.TickCount64 - connectedAt >= 15000 ? 0 : quickDisconnects + 1;
        DisconnectRouter();
        if (reason is not null)
            hints.SetToolTip(status, reason);
        if (quickDisconnects >= 3 || reason?.Contains("/dev/uhid", StringComparison.OrdinalIgnoreCase) == true)
        {
            SetStatus("连接已中断 · 点击「开始控制」重试");
            UpdateButtons();
            return;
        }
        StartWork(() => ReconnectAsync(device));
    }

    private async Task ReconnectAsync(Adb.Device device)
    {
        using var retry = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        reconnect = retry;
        SetStatus("连接中断，正在自动重连…");
        UpdateButtons();
        try
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                await Task.Delay(650 + attempt * 750, retry.Token);
                try
                {
                    if (attempt == 1 && device.Transports.Append(device.Serial).FirstOrDefault(Adb.IsEndpoint) is string endpoint)
                    {
                        try { await Adb.ConnectWifiAsync(endpoint, "", "", retry.Token); }
                        catch (IOException) { }
                    }
                    string preferred = attempt % 2 == 0 ? device.Serial :
                        device.Transports.FirstOrDefault(item => item != device.Serial) ?? device.Serial;
                    List<Adb.Device> found = await Adb.DevicesAsync(retry.Token, preferredSerial: preferred);
                    var available = deviceBook.Refresh(found).FirstOrDefault(item => item.State == "device" &&
                        (item.Identity == device.Identity || item.Serial == device.Serial));
                    if (available is not null)
                    {
                        int index = devices.SelectedIndex;
                        if (index >= 0 && devices.Items[index] is Adb.Device selected && selected.Identity == available.Identity)
                        {
                            devices.Items[index] = available;
                            devices.SelectedIndex = index;
                        }
                        await StartDeviceAsync(available, retry.Token);
                        return;
                    }
                }
                catch (Exception error) when (error is IOException or TimeoutException or Win32Exception)
                {
                    hints.SetToolTip(status, error.Message);
                }
            }
            SetStatus("重连未成功 · 可刷新设备列表");
        }
        catch (OperationCanceledException) when (retry.IsCancellationRequested)
        {
            if (!closing)
                SetStatus("已取消重连");
        }
        finally
        {
            reconnect = null;
            UpdateButtons();
        }
    }

    private void OpenDeviceManager()
    {
        using var manager = new DeviceManagerDialog(Font, () => devices.Items.OfType<Adb.Device>().ToArray(),
            () => sessionDevice?.Identity, () => RefreshDevicesAsync(showStatus: false),
            RenameDevice, RemoveDeviceAsync, (devices.SelectedItem as Adb.Device)?.Identity)
        {
            TopMost = TopMost
        };
        manager.ShowDialog(this);
        if (session is null && !closing)
            SetStatus(devices.SelectedItem is Adb.Device { State: "device" }
                ? "设备就绪，点击「开始控制」" : "请选择在线设备或扫码连接");
    }

    private void RenameDevice(Adb.Device device, string name)
    {
        var renamed = deviceBook.Rename(device, name);
        int selected = devices.SelectedIndex;
        for (int index = 0; index < devices.Items.Count; index++)
        {
            if (devices.Items[index] is not Adb.Device candidate || candidate.Identity != device.Identity)
                continue;
            devices.Items[index] = renamed;
            devices.SelectedIndex = selected;
            break;
        }
    }

    private async Task RemoveDeviceAsync(Adb.Device device)
    {
        if (sessionDevice?.Identity == device.Identity)
            await StopSessionAsync();
        deviceBook.Remove(device);
        for (int index = 0; index < devices.Items.Count; index++)
        {
            if (devices.Items[index] is Adb.Device candidate && candidate.Identity == device.Identity)
            {
                devices.Items.RemoveAt(index);
                break;
            }
        }
        if (devices.SelectedIndex < 0 && devices.Items.Count > 0)
            devices.SelectedIndex = 0;
        UpdateButtons();
    }

    private void ChangeTopMost()
    {
        TopMost = pinWindow.Checked;
        try { preferences.SaveTopMost(TopMost); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowDetails("本次置顶设置已生效，重启后可能恢复。\n" + error.Message);
        }
    }

    private async Task StopSessionAsync()
    {
        var previous = session;
        DisconnectRouter();
        if (previous is not null)
        {
            previous.RequestStop();
            await previous.Completion;
        }
    }

    private void DisconnectRouter()
    {
        session = null;
        sessionDevice = null;
        router?.Dispose();
        router = null;
        pad.Invalidate();
        UpdateAudioStatus();
    }

    private void UpdateButtons()
    {
        bool busy = currentWork is { IsCompleted: false } || closing;
        devices.Enabled = !busy && session is null;
        refresh.Enabled = devices.Enabled;
        wifi.Enabled = devices.Enabled;
        playAudio.Enabled = devices.Enabled;
        manage.Enabled = !busy;
        connect.Enabled = !closing && (reconnect is not null ||
            !busy && (session is not null || devices.SelectedItem is Adb.Device { State: "device" }));
        connect.Text = reconnect is not null ? "取消重连" : session is null ? "开始控制" : "停止控制";
        connect.Symbol = reconnect is not null || session is not null ? DeskTheme.ButtonSymbol.Stop : DeskTheme.ButtonSymbol.Start;
        wifi.Emphasized = wifi.Enabled && !connect.Enabled;
        UpdateConnectionStatus();
    }

    private void UpdateAudioStatus()
    {
        string message = session?.AudioState switch
        {
            PhoneAudioState.Starting => "连接中",
            PhoneAudioState.Playing => "正在播放",
            PhoneAudioState.Unavailable => "解锁后重连",
            PhoneAudioState.OutputError => "检查输出",
            _ => ""
        };
        if (audioStatus.Text != message)
        {
            audioStatus.Text = message;
            hints.SetToolTip(audioStatus, session?.AudioState == PhoneAudioState.OutputError
                ? "请检查 Windows 的默认声音输出设备。" : message);
        }
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (closed)
            return;

        e.Cancel = true;
        if (closing)
            return;
        closing = true;
        targetTimer.Stop();
        lifetime.Cancel();
        UpdateButtons();
        await StopSessionAsync();
        if (currentWork is not null)
            await currentWork;
        lifetime.Dispose();
        targetTimer.Dispose();
        hints.Dispose();
        closed = true;
        BeginInvoke(Close);
    }

    private void SetStatus(string message)
    {
        statusMessage = message;
        UpdateConnectionStatus();
    }

    private void UpdateConnectionStatus()
    {
        bool recoveringCursor = session is { Ready: true, CursorReady: false };
        bool controlling = session is { Ready: true } && router?.Active == true;
        string diagnostic = recoveringCursor ? session?.CursorFault ?? "等待手机光标服务重新启动。" : "";
        if (hints.GetToolTip(badge) != diagnostic)
            hints.SetToolTip(badge, diagnostic);
        if (recoveringCursor)
            badge.UpdateState("光标恢复", DeskTheme.Amber);
        else if (controlling)
            badge.UpdateState("控制中", DeskTheme.AccentOutline);
        else if (session is { Ready: true })
            badge.UpdateState("已连接", DeskTheme.Connected);
        else if (reconnect is not null)
            badge.UpdateState("重连中", DeskTheme.Amber);
        else
            badge.UpdateState("未连接", DeskTheme.Muted);
        status.Text = recoveringCursor ? "手机箭头正在重启，键鼠通道在线" :
            controlling ? "鼠标移出操作区，返回电脑" : statusMessage;
    }
    private void ShowDetails(string message) => MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private sealed class PadSurface : Control
    {
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Func<bool>? IsActive { get; set; }

        public PadSurface()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AccessibleName = "安卓键鼠控制区域";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.Clear(DeskTheme.Background);
            if (Width < 22 || Height < 22)
                return;
            float scale = DeviceDpi / 96f;
            var bounds = new RectangleF(1, 1, Width - 3, Height - 3);
            using var outline = DeskTheme.Rounded(bounds, 10 * scale);
            using var fill = new LinearGradientBrush(bounds, Color.FromArgb(47, 55, 55), Color.FromArgb(37, 43, 44),
                LinearGradientMode.Vertical);
            bool active = IsActive?.Invoke() == true;
            using var border = new Pen(Color.FromArgb(79, 86, 81), scale);
            e.Graphics.FillPath(fill, outline);
            e.Graphics.DrawPath(border, outline);
            if (Width >= 70 * scale && Height >= 70 * scale)
            {
                float inset = 10 * scale;
                float leg = 11 * scale;
                using var mark = new Pen(active ? DeskTheme.Accent : Color.FromArgb(111, 119, 114),
                    (active ? 1.8f : 1f) * scale);
                DrawCorner(bounds.Left + inset, bounds.Top + inset, 1, 1);
                DrawCorner(bounds.Right - inset, bounds.Top + inset, -1, 1);
                DrawCorner(bounds.Left + inset, bounds.Bottom - inset, 1, -1);
                DrawCorner(bounds.Right - inset, bounds.Bottom - inset, -1, -1);

                void DrawCorner(float x, float y, int horizontal, int vertical) => e.Graphics.DrawLines(mark,
                    [new PointF(x, y + vertical * leg), new PointF(x, y), new PointF(x + horizontal * leg, y)]);
            }
        }
    }
}
