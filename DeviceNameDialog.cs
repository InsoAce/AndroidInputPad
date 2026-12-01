namespace AndroidInputPad;

internal sealed class DeviceNameDialog : Form
{
    private readonly TextBox name = new() { Dock = DockStyle.Top, MaxLength = 50, AccessibleName = "设备名称" };
    public string DeviceName => name.Text.Trim();

    public DeviceNameDialog(Font font, string oldName)
    {
        Font = font;
        Text = "重命名设备";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(320, 126);
        DeskTheme.Apply(this);
        name.Text = oldName;
        DeskTheme.StyleInput(name);

        var save = new DeskTheme.ActionButton(primary: true) { Text = "保存", MinimumSize = new Size(76, 32), AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new DeskTheme.ActionButton { Text = "取消", MinimumSize = new Size(76, 32), AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.AddRange([cancel, save]);
        var layout = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, Dock = DockStyle.Fill, Padding = new Padding(10) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label { Text = "设备名称", AutoSize = true }, 0, 0);
        layout.Controls.Add(name, 0, 1);
        layout.Controls.Add(buttons, 0, 2);
        Controls.Add(layout);
        AcceptButton = save;
        CancelButton = cancel;
        ActiveControl = name;
        name.TextChanged += (_, _) => save.Enabled = DeviceName.Length > 0;
        Shown += (_, _) => name.SelectAll();
    }
}
