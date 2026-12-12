namespace AndroidInputPad;

internal sealed class SettingsDialog : Form
{
    private KeyboardSendMode sendMode;
    private readonly ComboBox right;
    private readonly ComboBox middle;
    private readonly ComboBox side1;
    private readonly ComboBox side2;
    private readonly DeskTheme.Toggle autoRotate;
    public InputPreferences Selected => new(sendMode, new MouseShortcuts(ActionOf(right), ActionOf(middle), ActionOf(side1), ActionOf(side2)))
    {
        AutoRotate = autoRotate.Checked
    };

    public SettingsDialog(InputPreferences settings, Font font)
    {
        Text = "设置";
        Font = font;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(440, 332);
        MinimumSize = new Size(425, 365);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = false;
        DeskTheme.Apply(this);

        sendMode = settings.SendMode;
        var layout = new TableLayoutPanel
        {
            ColumnCount = 1, RowCount = 2, Dock = DockStyle.Fill, Padding = new Padding(16)
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var keyboardPage = new TabPage("键盘") { Padding = new Padding(10), BackColor = DeskTheme.Background };
        var mousePage = new TabPage("鼠标快捷键") { Padding = new Padding(10), BackColor = DeskTheme.Background };
        var windowPage = new TabPage("窗口") { Padding = new Padding(10), BackColor = DeskTheme.Background };
        tabs.TabPages.Add(keyboardPage);
        tabs.TabPages.Add(mousePage);
        tabs.TabPages.Add(windowPage);
        layout.Controls.Add(tabs, 0, 0);

        autoRotate = new DeskTheme.Toggle
        {
            Text = "随手机横竖屏自动调整窗口", Checked = settings.AutoRotate, Dock = DockStyle.Top, Height = 38
        };
        windowPage.Controls.Add(autoRotate);
        var keyboard = new GroupBox { Text = "发送消息", Dock = DockStyle.Fill, Padding = new Padding(10, 12, 10, 8) };
        var choices = new TableLayoutPanel { ColumnCount = 1, RowCount = 4, Dock = DockStyle.Fill };
        choices.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
        choices.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
        choices.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
        choices.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var description = new Label { Dock = DockStyle.Fill, ForeColor = DeskTheme.Muted, Margin = new Padding(5, 8, 4, 0) };
        AddChoice("不自动发送（保持手机原行为）", KeyboardSendMode.Native, 0);
        AddChoice("Enter 发送", KeyboardSendMode.Enter, 1);
        AddChoice("Shift+Enter 发送", KeyboardSendMode.ShiftEnter, 2);
        choices.Controls.Add(description, 0, 3);
        UpdateDescription();
        keyboard.Controls.Add(choices);
        keyboardPage.Controls.Add(keyboard);

        var bindings = new TableLayoutPanel { ColumnCount = 2, RowCount = 4, Dock = DockStyle.Top, Height = 168 };
        bindings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        bindings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        for (int row = 0; row < 4; row++)
            bindings.RowStyles.Add(new RowStyle(SizeType.Percent, 25));
        right = AddBinding("右键", settings.Mouse.Right, 0);
        middle = AddBinding("滚轮按下", settings.Mouse.Middle, 1);
        side1 = AddBinding("侧键 1", settings.Mouse.Side1, 2);
        side2 = AddBinding("侧键 2", settings.Mouse.Side2, 3);
        mousePage.Controls.Add(bindings);

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, WrapContents = false };
        var save = new DeskTheme.ActionButton(primary: true) { Text = "保存", DialogResult = DialogResult.OK, Size = new Size(84, 32) };
        var cancel = new DeskTheme.ActionButton { Text = "取消", DialogResult = DialogResult.Cancel, Size = new Size(84, 32) };
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);
        layout.Controls.Add(buttons, 0, 1);
        AcceptButton = save;
        CancelButton = cancel;
        Controls.Add(layout);

        void AddChoice(string text, KeyboardSendMode value, int row)
        {
            var choice = new RadioButton { Text = text, Checked = sendMode == value, Dock = DockStyle.Fill };
            choice.CheckedChanged += (_, _) =>
            {
                if (choice.Checked)
                {
                    sendMode = value;
                    UpdateDescription();
                }
            };
            choices.Controls.Add(choice, 0, row);
        }

        void UpdateDescription()
        {
            description.Text = sendMode switch
            {
                KeyboardSendMode.Enter => "Shift+Enter 交给手机处理。输入框支持时可换行。Enter 只触发输入框旁明确标记的发送按钮。",
                KeyboardSendMode.ShiftEnter => "Enter 交给手机处理。输入框支持时可换行。Shift+Enter 只触发输入框旁明确标记的发送按钮。",
                _ => "Enter 和 Shift+Enter 都交给手机应用处理。"
            };
        }

        ComboBox AddBinding(string label, NavigationAction action, int row)
        {
            var display = new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
            var picker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right,
                AccessibleName = label };
            picker.Items.AddRange([
                new Choice(NavigationAction.None, "无操作"), new Choice(NavigationAction.Back, "返回"),
                new Choice(NavigationAction.Home, "主屏幕"), new Choice(NavigationAction.Forward, "前进"),
                new Choice(NavigationAction.RecentApps, "最近任务")]);
            picker.SelectedItem = picker.Items.Cast<Choice>().Single(choice => choice.Action == action);
            bindings.Controls.Add(display, 0, row);
            bindings.Controls.Add(picker, 1, row);
            return picker;
        }
    }

    private static NavigationAction ActionOf(ComboBox box) => ((Choice)box.SelectedItem!).Action;
    private sealed record Choice(NavigationAction Action, string Label)
    {
        public override string ToString() => Label;
    }
}
