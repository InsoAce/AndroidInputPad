using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace AndroidInputPad;

internal static partial class EditorSendTarget
{
    internal static Point? Find(string hierarchy, Size display, string focusedWindow)
    {
        XElement root;
        try { root = XElement.Parse(hierarchy); }
        catch (XmlException) { return null; }

        var editors = root.Descendants("node").Where(node => Flag(node, "focused") && Flag(node, "enabled") &&
            !Flag(node, "password") && ((string?)node.Attribute("class"))?.EndsWith("EditText", StringComparison.Ordinal) == true)
            .Take(2).ToArray();
        if (editors.Length != 1)
            return null;
        XElement editor = editors[0];
        Rectangle editorBounds = Bounds(editor);
        var screen = new Rectangle(Point.Empty, display);
        if (editorBounds.Width <= 0 || editorBounds.Height <= 0 || !screen.IntersectsWith(editorBounds))
            return null;
        string? package = (string?)editor.Attribute("package");
        if (string.IsNullOrEmpty(package) || !focusedWindow.Contains($" {package}/", StringComparison.Ordinal))
            return null;

        foreach (XElement composer in editor.Ancestors("node").Take(4))
        {
            var nodes = composer.Descendants("node").Take(161).ToArray();
            if (nodes.Length > 160)
                return null;
            var buttons = nodes.Where(node => node != editor && (string?)node.Attribute("package") == package &&
                (IsSend((string?)node.Attribute("content-desc")) ||
                    IsButton(node) && IsSend((string?)node.Attribute("text"))))
                .Select(node => node.AncestorsAndSelf("node").TakeWhile(parent => parent != composer)
                    .FirstOrDefault(parent => Flag(parent, "clickable") && Flag(parent, "enabled")))
                .OfType<XElement>().Distinct().Select(Bounds)
                .Where(bounds => bounds.Width > 0 && bounds.Height > 0 && screen.Contains(bounds) && bounds.Height <= editorBounds.Height * 3 &&
                    Math.Max(bounds.Top - editorBounds.Bottom, editorBounds.Top - bounds.Bottom) <= editorBounds.Height)
                .Take(2).ToArray();
            if (buttons.Length == 0)
                continue;
            if (buttons.Length != 1)
                return null;
            Rectangle button = buttons[0];
            return new Point(button.X + button.Width / 2, button.Y + button.Height / 2);
        }
        return null;
    }

    private static bool Flag(XElement node, string attribute) => (string?)node.Attribute(attribute) == "true";

    private static bool IsButton(XElement node) => ((string?)node.Attribute("class"))?.EndsWith("Button", StringComparison.Ordinal) == true;

    private static bool IsSend(string? label) => label?.Trim().ToLowerInvariant() is
        "发送" or "发送消息" or "发送评论" or "傳送" or "傳送訊息" or "send" or "send message" or "send comment";

    private static Rectangle Bounds(XElement node)
    {
        Match match = RectanglePattern().Match((string?)node.Attribute("bounds") ?? "");
        if (!match.Success)
            return Rectangle.Empty;
        int Number(int index) => int.TryParse(match.Groups[index].Value, CultureInfo.InvariantCulture, out int value) ? value : 0;
        return Rectangle.FromLTRB(Number(1), Number(2), Number(3), Number(4));
    }

    [GeneratedRegex(@"^\[(\d+),(\d+)\]\[(\d+),(\d+)\]$")]
    private static partial Regex RectanglePattern();
}
