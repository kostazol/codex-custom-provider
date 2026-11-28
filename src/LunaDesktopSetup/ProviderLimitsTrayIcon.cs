using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace LunaDesktopSetup;

public static class ProviderLimitsTrayIcon
{
    public static Icon Create(decimal? remainingPercent)
    {
        using var bitmap = Render(remainingPercent);
        var handle = bitmap.GetHicon();
        try
        {
            using var source = Icon.FromHandle(handle);
            return (Icon)source.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    public static Bitmap Render(decimal? remainingPercent)
    {
        var bitmap = new Bitmap(64, 64);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Transparent);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (remainingPercent is not (>= 0 and <= 100))
        {
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var font = new Font("Segoe UI", 40, FontStyle.Bold, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(Color.FromArgb(170, 170, 170));
            using var alignment = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            graphics.DrawString("?", font, brush, new RectangleF(0, -1, 64, 64), alignment);
            return bitmap;
        }

        using var marker = new SolidBrush(Color.FromArgb(160, 160, 160));
        graphics.FillEllipse(marker, 29, 29, 6, 6);
        using var pen = new Pen(Color.FromArgb(123, 222, 187), 6) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (remainingPercent == 100)
        {
            graphics.DrawEllipse(pen, 8, 8, 48, 48);
        }
        else if (remainingPercent > 0)
        {
            graphics.DrawArc(pen, 8, 8, 48, 48, -90, (float)(remainingPercent.Value * 3.6m));
        }

        return bitmap;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint handle);
}
