using System.Drawing;
using System.Drawing.Imaging;

namespace MinShell.Core;

/// <summary>HICON to PNG bytes (keeps the alpha channel of 32-bit icons). Does not destroy the HICON.</summary>
internal static class IconPng
{
    public static byte[]? FromHIcon(IntPtr hIcon)
    {
        if (hIcon == IntPtr.Zero) return null;
        using var icon = Icon.FromHandle(hIcon);
        using var bitmap = icon.ToBitmap();
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
}
