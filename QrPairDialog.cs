using System.ComponentModel;
using QRCoder;

namespace AndroidInputPad;

internal sealed class QrPairDialog : Form
{
    private readonly PictureBox picture = new()
    {
        BackColor = Color.White, Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom,
        Margin = new Padding(8), AccessibleName = "安卓无线配对二维码"
    };
    private readonly Label status = new()
    {
        AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = DeskTheme.Muted, Margin = Padding.Empty
    };
    private readonly DeskTheme.ActionButton retry = new() { Text = "重试", MinimumSize = new Size(66, 32), AutoSize = true, Enabled = false };
    private readonly ToolTip details = new();
    private CancellationTokenSource? pending;
    private bool closing;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Adb.Device? PairedDevice { get; private set; }

    public QrPairDialog(Font font)
    {
        Text = "扫码连接安卓";
        Font = font;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = MinimizeBox = false;
        MaximizeBox = false;
        ClientSize = new Size(728, 578);
        DeskTheme.Apply(this);

        var heading = new Label
        {
            Text = "首次无线连接", Dock = DockStyle.Fill, Margin = Padding.Empty,
            TextAlign = ContentAlignment.MiddleLeft, Font = new Font(Font.FontFamily, 13F, FontStyle.Bold)
        };
        var steps = CreateGuide(font);
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 5)
        };
        var cancel = new DeskTheme.ActionButton { Text = "取消", MinimumSize = new Size(66, 32), AutoSize = true, DialogResult = DialogResult.Cancel };
        var manual = new DeskTheme.ActionButton { Text = "手动连接…", MinimumSize = new Size(94, 32), AutoSize = true, DialogResult = DialogResult.Retry };
        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, WrapContents = false
        };
        buttons.Controls.AddRange([cancel, manual, retry]);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(15), ColumnCount = 1, RowCount = 4
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(heading, 0, 0);
        layout.Controls.Add(body, 0, 1);
        layout.Controls.Add(status, 0, 2);
        layout.Controls.Add(buttons, 0, 3);
        Controls.Add(layout);
        bool? wide = null;
        void Arrange()
        {
            bool sideBySide = body.ClientSize.Width >= LogicalToDeviceUnits(560);
            if (wide == sideBySide)
                return;
            wide = sideBySide;
            body.SuspendLayout();
            try
            {
                body.Controls.Clear();
                body.RowStyles.Clear();
                body.ColumnStyles.Clear();
                body.ColumnCount = sideBySide ? 2 : 1;
                body.RowCount = sideBySide ? 1 : 2;
                body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, sideBySide ? 59 : 100));
                body.RowStyles.Add(new RowStyle(SizeType.Percent, sideBySide ? 100 : 46));
                if (sideBySide)
                    body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 41));
                else
                    body.RowStyles.Add(new RowStyle(SizeType.Percent, 54));
                picture.Margin = sideBySide ? new Padding(12, 0, 0, 0) : new Padding(0, 10, 0, 0);
                body.Controls.Add(steps, 0, 0);
                body.Controls.Add(picture, sideBySide ? 1 : 0, sideBySide ? 0 : 1);
            }
            finally { body.ResumeLayout(); }
        }
        body.SizeChanged += (_, _) => Arrange();
        Arrange();
        CancelButton = cancel;
        ActiveControl = cancel;
        retry.Click += (_, _) => StartPairing();
        Shown += (_, _) => StartPairing();
    }

    private static RichTextBox CreateGuide(Font font)
    {
        var guide = new RichTextBox
        {
            Dock = DockStyle.Fill, Margin = Padding.Empty, ReadOnly = true, WordWrap = true,
            DetectUrls = false, BackColor = DeskTheme.Card, ForeColor = DeskTheme.Text,
            ScrollBars = RichTextBoxScrollBars.Vertical, AccessibleName = "从开启开发者选项到扫码的教程"
        };
        using var title = new Font(font, FontStyle.Bold);
        AddStep("1  先连同一个网络", "手机需为 Android 11 或以上。让手机和电脑连到同一 Wi-Fi；电脑用网线接同一路由器也可以。");
        AddStep("2  开启开发者选项", "手机打开「设置 → 关于手机」，找到「版本号」连续点 7 次，直到提示进入开发者模式。小米、红米点「OS 版本」或「MIUI 版本」，有些机型在「详细信息与规格」里。系统要求解锁时，输入手机自己的锁屏密码。");
        AddStep("3  打开无线调试", "返回设置，搜索「开发者选项」。小米、红米通常在「更多设置」里。找到并开启「无线调试」，若弹出网络授权，选择允许。再点「无线调试」这一行进入详情。");
        AddStep("4  用无线调试页面扫码", "点「使用二维码配对设备」，用弹出的扫描器对准电脑上的二维码。配对成功后电脑会继续连接。若手机没有扫码入口，点电脑上的「手动连接」，手机选择「使用配对码配对设备」。");
        guide.SelectAll();
        guide.SelectionIndent = 9;
        guide.SelectionRightIndent = 8;
        guide.Select(0, 0);
        guide.ScrollToCaret();
        return guide;

        void AddStep(string name, string detail)
        {
            guide.SelectionStart = guide.TextLength;
            guide.SelectionFont = title;
            guide.AppendText(name + "\n");
            guide.SelectionFont = font;
            guide.AppendText(detail + "\n\n");
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var parent = Owner;
        Rectangle screen = Screen.FromControl(parent ?? this).WorkingArea;
        Size ideal = SizeFromClientSize(LogicalToDeviceUnits(new Size(728, 578)));
        Size minimum = SizeFromClientSize(LogicalToDeviceUnits(new Size(354, 437)));
        MinimumSize = new Size(Math.Min(minimum.Width, screen.Width), Math.Min(minimum.Height, screen.Height));
        Size = new Size(Math.Min(ideal.Width, screen.Width), Math.Min(ideal.Height, screen.Height));
        Rectangle anchor = parent?.Bounds ?? screen;
        Location = new Point(
            Math.Clamp(anchor.Left + (anchor.Width - Width) / 2, screen.Left, screen.Right - Width),
            Math.Clamp(anchor.Top + (anchor.Height - Height) / 2, screen.Top, screen.Bottom - Height));
    }

    private async void StartPairing()
    {
        if (pending is not null || closing)
            return;
        retry.Enabled = false;
        status.Text = "等待手机扫码…";
        details.SetToolTip(status, null);
        var pairing = new WirelessPairing();
        using var data = QRCodeGenerator.GenerateQrCode(pairing.Payload, QRCodeGenerator.ECCLevel.M);
        using var png = new PngByteQRCode(data);
        using var stream = new MemoryStream(png.GetGraphic(10));
        using var decoded = Image.FromStream(stream);
        Image? previous = picture.Image;
        picture.Image = new Bitmap(decoded);
        previous?.Dispose();

        using var attempt = new CancellationTokenSource();
        pending = attempt;
        var progress = new Progress<string>(message =>
        {
            if (!closing && pending == attempt)
                status.Text = message;
        });
        try
        {
            var device = await pairing.WaitForPhoneAsync(progress, attempt.Token);
            if (closing)
                return;
            PairedDevice = device;
            DialogResult = DialogResult.OK;
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception error) when (error is IOException or TimeoutException or Win32Exception)
        {
            if (!closing)
            {
                status.Text = "扫码等待未完成，可重试或选择手动连接。";
                details.SetToolTip(status, error.Message);
            }
        }
        finally
        {
            pending = null;
            if (!closing)
                retry.Enabled = true;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (!e.Cancel)
        {
            closing = true;
            pending?.Cancel();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            picture.Image?.Dispose();
            details.Dispose();
        }
        base.Dispose(disposing);
    }
}
