namespace AndroidInputPad;

internal sealed class WifiDialog : Form
{
    private readonly TextBox address = new() { PlaceholderText = "192.168.1.23:40123", Dock = DockStyle.Top };
    private readonly TextBox pairAddress = new() { PlaceholderText = "192.168.1.23:41234", Dock = DockStyle.Top };
    private readonly TextBox pairCode = new() { PlaceholderText = "六位数字", Dock = DockStyle.Top, MaxLength = 6 };

    public string Address => address.Text.Trim();
    public string PairAddress => pairAddress.Text.Trim();
    public string PairCode => pairCode.Text.Trim();

    public WifiDialog(Font font)
    {
        Text = "连接安卓无线调试";
        Font = font;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = ShowInTaskbar = false;
        ClientSize = new Size(448, 338);
        DeskTheme.Apply(this);

        var fields = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, RowCount = 7, Padding = new Padding(2, 0, 8, 6)
        };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int row = 0; row < fields.RowCount; row++)
            fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        fields.Controls.Add(new Label
        {
            Text = "手机和电脑需要在同一局域网。\n首次连接时，请打开手机上的配对码弹窗。",
            AutoSize = true, Margin = new Padding(3, 3, 3, 8)
        }, 0, 0);
        AddInput(1, "连接地址", "无线调试主页面的 IP 地址和端口", address);
        AddInput(3, "配对地址", "首次配对时填写弹窗中的地址", pairAddress);
        AddInput(5, "配对码", "首次配对时填写弹窗中的六位数字", pairCode);

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        scroll.Controls.Add(fields);

        var confirm = new DeskTheme.ActionButton(primary: true) { Text = "连接", MinimumSize = new Size(76, 32), AutoSize = true };
        var cancel = new DeskTheme.ActionButton { Text = "取消", MinimumSize = new Size(76, 32), AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttonRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, AutoSize = true, WrapContents = false
        };
        buttonRow.Controls.AddRange([confirm, cancel]);
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(12)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(scroll, 0, 0);
        layout.Controls.Add(buttonRow, 0, 1);
        Controls.Add(layout);
        AcceptButton = confirm;
        CancelButton = cancel;
        ActiveControl = address;
        confirm.Click += (_, _) => ValidateAndClose();

        void AddInput(int row, string name, string description, TextBox entry)
        {
            fields.Controls.Add(new Label
            {
                Text = $"{name} · {description}",
                AutoSize = true, Margin = new Padding(3, 6, 3, 3)
            }, 0, row);
            entry.AccessibleName = name;
            entry.AccessibleDescription = description;
            DeskTheme.StyleInput(entry);
            fields.Controls.Add(entry, 0, row + 1);
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var parent = Owner;
        Rectangle workArea = Screen.FromControl(parent ?? this).WorkingArea;
        Size ideal = SizeFromClientSize(LogicalToDeviceUnits(new Size(448, 338)));
        Size minimum = SizeFromClientSize(LogicalToDeviceUnits(new Size(324, 222)));
        MinimumSize = FitToWorkArea(minimum);
        Size = FitToWorkArea(ideal);

        Rectangle anchor = parent?.Bounds ?? workArea;
        Location = new Point(
            Math.Clamp(anchor.Left + (anchor.Width - Width) / 2, workArea.Left, workArea.Right - Width),
            Math.Clamp(anchor.Top + (anchor.Height - Height) / 2, workArea.Top, workArea.Bottom - Height));

        Size FitToWorkArea(Size size) =>
            new(Math.Min(size.Width, workArea.Width), Math.Min(size.Height, workArea.Height));
    }

    private void ValidateAndClose()
    {
        if (!Adb.IsEndpoint(Address))
        {
            ShowError("请输入无线调试主页面上的 IP 地址和端口。", address);
            return;
        }
        if ((PairAddress.Length != 0 || PairCode.Length != 0) &&
            (!Adb.IsEndpoint(PairAddress) || PairCode.Length != 6 || !PairCode.All(char.IsAsciiDigit)))
        {
            ShowError("请输入配对弹窗上的 IP 地址、端口和六位配对码。", pairAddress);
            return;
        }
        DialogResult = DialogResult.OK;
    }

    private void ShowError(string message, Control field)
    {
        MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        field.Focus();
    }
}
