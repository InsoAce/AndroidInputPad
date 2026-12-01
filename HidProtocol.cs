using System.Buffers.Binary;
using System.Text;

namespace AndroidInputPad;

internal static class HidProtocol
{
    private const ushort Keyboard = 2;
    private const ushort Navigation = 4;
    private const ushort Touchscreen = 3;
    private static readonly byte[] TouchscreenDescriptor =
    [
        0x05, 0x0D, 0x09, 0x04, 0xA1, 0x01, // Touchscreen
        0x09, 0x22, 0xA1, 0x02, // Finger
        0x09, 0x42, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x01, 0x81, 0x02,
        0x75, 0x07, 0x95, 0x01, 0x81, 0x01,
        0x09, 0x51, 0x15, 0x00, 0x25, 0x01, 0x75, 0x08, 0x95, 0x01, 0x81, 0x02, // Contact ID
        0x05, 0x01, 0x09, 0x30, 0x09, 0x31, 0x15, 0x00, 0x26, 0xFF, 0x7F,
        0x75, 0x10, 0x95, 0x02, 0x81, 0x02, 0xC0, // Absolute X and Y
        0x05, 0x0D, 0x09, 0x54, 0x15, 0x00, 0x25, 0x01, 0x75, 0x08, 0x95, 0x01, 0x81, 0x02, 0xC0
    ];

    private static readonly byte[] NavigationDescriptor =
    [
        0x05, 0x0C, 0x09, 0x01, 0xA1, 0x01, // Consumer control
        0x0A, 0x24, 0x02, 0x0A, 0x23, 0x02, 0x0A, 0x25, 0x02, // Back, Home, Forward
        0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x03, 0x81, 0x02,
        0x75, 0x05, 0x95, 0x01, 0x81, 0x01, 0xC0
    ];

    // USB HID keyboard report descriptor, adapted from scrcpy v5.0.1 (Apache-2.0).
    private static readonly byte[] KeyboardDescriptor =
    [
        0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7,
        0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x08, 0x81, 0x02,
        0x75, 0x08, 0x95, 0x01, 0x81, 0x01,
        0x05, 0x08, 0x19, 0x01, 0x29, 0x05, 0x75, 0x01, 0x95, 0x05, 0x91, 0x02,
        0x75, 0x03, 0x95, 0x01, 0x91, 0x01,
        0x05, 0x07, 0x19, 0x00, 0x29, 0x65, 0x15, 0x00, 0x25, 0x65,
        0x75, 0x08, 0x95, 0x06, 0x81, 0x00, 0xC0
    ];

    // Windows scan set 1 to USB HID usages. Use physical keys so Android owns the layout and IME.
    private static readonly byte[] ScanUsages =
    [
        0x00, 0x29, 0x1E, 0x1F, 0x20, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x2D, 0x2E, 0x2A, 0x2B,
        0x14, 0x1A, 0x08, 0x15, 0x17, 0x1C, 0x18, 0x0C, 0x12, 0x13, 0x2F, 0x30, 0x28, 0xE0, 0x04, 0x16,
        0x07, 0x09, 0x0A, 0x0B, 0x0D, 0x0E, 0x0F, 0x33, 0x34, 0x35, 0xE1, 0x31, 0x1D, 0x1B, 0x06, 0x19,
        0x05, 0x11, 0x10, 0x36, 0x37, 0x38, 0xE5, 0x55, 0xE2, 0x2C, 0x39, 0x3A, 0x3B, 0x3C, 0x3D, 0x3E,
        0x3F, 0x40, 0x41, 0x42, 0x43, 0x53, 0x47, 0x5F, 0x60, 0x61, 0x56, 0x5C, 0x5D, 0x5E, 0x57, 0x59,
        0x5A, 0x5B, 0x62, 0x63, 0x00, 0x00, 0x64, 0x44, 0x45
    ];

    public static byte KeyUsage(uint scan, uint virtualKey, bool extended)
    {
        // Windows also reports these virtual keys for the number pad with Num Lock off.
        if (virtualKey is >= 0x25 and <= 0x28)
            return virtualKey switch
            {
                0x25 => 0x50, // Left
                0x26 => 0x52, // Up
                0x27 => 0x4F, // Right
                _ => 0x51     // Down
            };
        if (virtualKey == 0x13)
            return 0x48; // Pause
        if (virtualKey == 0x2C)
            return 0x46; // Print Screen
        if (!extended)
            return scan < ScanUsages.Length ? ScanUsages[scan] : (byte)0;

        return scan switch
        {
            0x1C => 0x58, 0x1D => 0xE4, 0x35 => 0x54, 0x38 => 0xE6,
            0x45 => 0x53, 0x47 => 0x4A, 0x48 => 0x52, 0x49 => 0x4B,
            0x4B => 0x50, 0x4D => 0x4F, 0x4F => 0x4D, 0x50 => 0x51,
            0x51 => 0x4E, 0x52 => 0x49, 0x53 => 0x4C,
            0x5B => 0xE3, 0x5C => 0xE7, 0x5D => 0x65,
            _ => 0
        };
    }

    public static byte[] CreateKeyboard() => Create(Keyboard, "Android Input Pad Keyboard", KeyboardDescriptor);
    public static byte[] CreateNavigation() => Create(Navigation, "Android Input Pad Navigation", NavigationDescriptor);
    public static byte[] CreateTouchscreen() => Create(Touchscreen, "Android Input Pad Touchscreen", TouchscreenDescriptor);

    private static byte[] Create(ushort id, string label, byte[] descriptor)
    {
        var name = Encoding.ASCII.GetBytes(label);
        var message = new byte[10 + name.Length + descriptor.Length];
        message[0] = 12;
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(1), id);
        // Distinct product IDs keep Android from merging the three input devices.
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(5), id);
        message[7] = (byte)name.Length;
        name.CopyTo(message, 8);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(8 + name.Length), (ushort)descriptor.Length);
        descriptor.CopyTo(message, 10 + name.Length);
        return message;
    }

    public static byte[] TouchInput(Point position, int rotation, bool contact)
    {
        Point natural = rotation switch
        {
            1 => new Point(65535 - position.Y, position.X),
            2 => new Point(65535 - position.X, 65535 - position.Y),
            3 => new Point(position.Y, 65535 - position.X),
            _ => position
        };
        static ushort Axis(int value) => (ushort)((value * 32767L + 32767) / 65535);
        Span<byte> report = stackalloc byte[7];
        report[0] = report[6] = contact ? (byte)1 : (byte)0;
        report[1] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(report[2..], Axis(natural.X));
        BinaryPrimitives.WriteUInt16LittleEndian(report[4..], Axis(natural.Y));
        return Input(Touchscreen, report);
    }

    public static byte[] NavigationInput(byte buttons) => Input(Navigation,
        [(byte)(((buttons & 0x0A) != 0 ? 1 : 0) | ((buttons & 4) != 0 ? 2 : 0) | ((buttons & 16) != 0 ? 4 : 0))]);

    public static byte[] KeyboardInput(HashSet<byte> keys)
    {
        Span<byte> report = stackalloc byte[8];
        report.Clear();
        int index = 2;
        foreach (byte key in keys)
        {
            if (key >= 0xE0)
                report[0] |= (byte)(1 << (key - 0xE0));
            else if (index < report.Length)
                report[index++] = key;
            else
                index = report.Length + 1;
        }
        if (index > report.Length)
            report[2..].Fill(1); // USB HID ErrorRollOver
        return Input(Keyboard, report);
    }

    private static byte[] Input(ushort id, ReadOnlySpan<byte> report)
    {
        var message = new byte[5 + report.Length];
        message[0] = 13;
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(1), id);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(3), (ushort)report.Length);
        report.CopyTo(message.AsSpan(5));
        return message;
    }
}
