using System.ComponentModel;

namespace AndroidInputPad;

internal sealed class DeviceManagerDialog : Form
{
    private readonly Func<Adb.Device[]> getDevices;
    private readonly Func<string?> controlling;
    private readonly Func<Task> refresh;
    private readonly Action<Adb.Device, string> rename;
    private readonly Func<Adb.Device, Task> remove;
    private readonly ListView list = new()
    {
        View = View.Details, Dock = DockStyle.Fill, FullRowSelect = true, HideSelection = false,
        MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable, ShowItemToolTips = true, OwnerDraw = true,
        Margin = Padding.Empty, BackColor = DeskTheme.Card, ForeColor = DeskTheme.Text,
        AccessibleName = "已保存的安卓设备"
    };
    private readonly DeskTheme.ActionButton refreshButton = ActionButton("刷新", 64);
    private readonly DeskTheme.ActionButton renameButton = ActionButton("重命名", 72);
    private readonly DeskTheme.ActionButton removeButton = ActionButton("移除", 64);
    private readonly DeskTheme.ActionButton closeButton = ActionButton("关闭", 64);
    private readonly Label feedback = new()
    {
        Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = DeskTheme.Muted,
        TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty
    };
    private bool busy;

    public DeviceManagerDialog(Font font, Func<Adb.Device[]> getDevices, Func<string?> controlling,
        Func<Task> refresh, Action<Adb.Device, string> rename, Func<Adb.Device, Task> remove, string? selectedIdentity)
    {
        this.getDevices = getDevices;
        this.controlling = controlling;
        this.refresh = refresh;
        this.rename = rename;
        this.remove = remove;

        Text = "设备管理";
        Font = font;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = MinimizeBox = MaximizeBox = false;
        ClientSize = new Size(496, 388);
        DeskTheme.Apply(this);

        list.Columns.Add("设备名称");
        list.Columns.Add("型号");
        list.Columns.Add("状态");
        list.SizeChanged += (_, _) => SizeColumns();
        list.SelectedIndexChanged += (_, _) => UpdateButtons();
        list.DrawColumnHeader += (_, e) => DrawCell(e.Graphics, e.Bounds, e.Header?.Text ?? "",
            DeskTheme.Button, DeskTheme.Muted);
        list.DrawSubItem += (_, e) => DrawCell(e.Graphics, e.Bounds, e.SubItem?.Text ?? "",
            e.Item?.Selected == true ? DeskTheme.Hover : DeskTheme.Card, DeskTheme.Text);

        var actions = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Margin = Padding.Empty
        };
        for (int column = 0; column < 3; column++)
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.Controls.Add(refreshButton, 0, 0);
        actions.Controls.Add(renameButton, 1, 0);
        actions.Controls.Add(removeButton, 2, 0);
        actions.Controls.Add(closeButton, 4, 0);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(15)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
        layout.Controls.Add(list, 0, 0);
        layout.Controls.Add(feedback, 0, 1);
        layout.Controls.Add(actions, 0, 2);
        Controls.Add(layout);

        closeButton.DialogResult = DialogResult.Cancel;
        CancelButton = closeButton;
        refreshButton.Click += (_, _) => RunAsync(refresh, "已刷新设备列表");
        renameButton.Click += (_, _) => RenameSelected();
        removeButton.Click += (_, _) => RemoveSelected();
        Populate(selectedIdentity);
    }

    private static DeskTheme.ActionButton ActionButton(string text, int width) => new()
    {
        Text = text, Dock = DockStyle.Fill, MinimumSize = new Size(width, 33), Margin = new Padding(0, 0, 6, 0)
    };

    private void DrawCell(Graphics graphics, Rectangle bounds, string text, Color surface, Color ink)
    {
        using var brush = new SolidBrush(surface);
        graphics.FillRectangle(brush, bounds);
        int inset = LogicalToDeviceUnits(7);
        bounds.X += inset;
        bounds.Width -= inset;
        if (bounds.Width > 0)
            TextRenderer.DrawText(graphics, text, list.Font, bounds, ink, TextFormatFlags.NoPadding |
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    private Adb.Device? Selected => list.SelectedItems.Count == 1 ? list.SelectedItems[0].Tag as Adb.Device : null;

    private void Populate(string? selectedIdentity)
    {
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            string? active = controlling();
            ListViewItem? desired = null;
            foreach (Adb.Device device in getDevices())
            {
                string state = device.Identity == active ? "控制中" : device.State switch
                {
                    "device" => "在线",
                    "unauthorized" => "待授权",
                    _ => "离线"
                };
                var row = new ListViewItem([device.DisplayName, device.Name, state])
                {
                    Tag = device, ToolTipText = device.DisplayName
                };
                list.Items.Add(row);
                if (device.Identity == selectedIdentity)
                    desired = row;
            }
            if (desired is null && list.Items.Count > 0)
                desired = list.Items[0];
            if (desired is not null)
                desired.Selected = true;
        }
        finally { list.EndUpdate(); }
        feedback.Text = list.Items.Count == 0 ? "暂无设备。可在主界面扫码添加。" : "";
        SizeColumns();
        UpdateButtons();
    }

    private void SizeColumns()
    {
        int width = list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
        int state = LogicalToDeviceUnits(74);
        int model = Math.Max(LogicalToDeviceUnits(91), width / 3);
        list.Columns[0].Width = Math.Max(LogicalToDeviceUnits(105), width - state - model);
        list.Columns[1].Width = model;
        list.Columns[2].Width = state;
    }

    private void UpdateButtons()
    {
        refreshButton.Enabled = closeButton.Enabled = !busy;
        renameButton.Enabled = removeButton.Enabled = !busy && Selected is not null;
    }

    private void RenameSelected()
    {
        if (busy || Selected is not { } device)
            return;
        using var dialog = new DeviceNameDialog(Font, device.DisplayName) { TopMost = TopMost };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        RunAsync(() =>
        {
            rename(device, dialog.DeviceName);
            return Task.CompletedTask;
        }, "名称已保存");
    }

    private void RemoveSelected()
    {
        if (busy || Selected is not { } device)
            return;
        string message = $"从设备列表中移除「{device.DisplayName}」？";
        if (device.Identity == controlling())
            message += "\n这台手机的控制连接会结束。";
        if (MessageBox.Show(this, message, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            RunAsync(() => remove(device), "设备已移除");
    }

    private async void RunAsync(Func<Task> action, string success)
    {
        if (busy)
            return;
        busy = true;
        string? selection = Selected?.Identity;
        feedback.Text = "处理中…";
        UpdateButtons();
        try
        {
            await action();
            Populate(selection);
            feedback.Text = success;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            Win32Exception or TimeoutException or OperationCanceledException)
        {
            feedback.Text = "操作未完成";
            MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            busy = false;
            UpdateButtons();
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Rectangle screen = Screen.FromControl(Owner ?? this).WorkingArea;
        Size minimum = SizeFromClientSize(LogicalToDeviceUnits(new Size(350, 216)));
        MinimumSize = new Size(Math.Min(minimum.Width, screen.Width), Math.Min(minimum.Height, screen.Height));
        Size = new Size(Math.Min(Width, screen.Width), Math.Min(Height, screen.Height));
        if (Owner is { } owner)
        {
            Rectangle bounds = owner.Bounds;
            Location = new Point(Math.Clamp(bounds.Left + (bounds.Width - Width) / 2, screen.Left, screen.Right - Width),
                Math.Clamp(bounds.Top + (bounds.Height - Height) / 2, screen.Top, screen.Bottom - Height));
        }
        UpdateButtons();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (busy && e.CloseReason == CloseReason.UserClosing)
            e.Cancel = true;
    }
}
