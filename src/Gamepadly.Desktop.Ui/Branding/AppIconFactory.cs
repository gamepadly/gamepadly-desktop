using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using DrawingColor = System.Drawing.Color;
using DrawingSolidBrush = System.Drawing.SolidBrush;

namespace Gamepadly.Desktop.Ui.Branding;

/// <summary>
/// Renders Gamepadly's pixel-pulse icons from the canonical 14u x 10u integer grid:
/// - Window / taskbar / EXE icons use the Apple Obsidian (#1C1C1E) rounded app surface.
/// - System tray icons use a transparent, taskbar-theme-adaptive silhouette rendered at exact
///   Windows SM_CXSMICON DPI dimensions with integer pixel snapping for razor-sharp readability.
/// </summary>
public static class AppIconFactory
{
    private const int SmCxSmIcon = 49;

    private static readonly DrawingColor ObsidianBg = DrawingColor.FromArgb(28, 28, 30);           // #1C1C1E
    private static readonly DrawingColor BrandBlueLight = DrawingColor.FromArgb(0, 122, 255);      // #007AFF
    private static readonly DrawingColor BrandBlueDark = DrawingColor.FromArgb(10, 132, 255);      // #0A84FF
    private static readonly DrawingColor ConnectedGreenDark = DrawingColor.FromArgb(52, 199, 89);  // #34C759
    private static readonly DrawingColor ConnectedGreenLight = DrawingColor.FromArgb(36, 138, 61); // #248A3D

    // Canonical 14u x 10u pixel grid (matches the official Gamepadly brand mark)
    private static readonly string[] GamepadSolidRows =
    [
        "   ###  ###   ",
        "  ##########  ",
        " ############ ",
        " ###C####C### ",
        "###CCC##C#C###",
        "####C####C####",
        "##############",
        "#####    #####",
        "####      ####",
        " ###      ### "
    ];

    // 1px-grid opaque pulse hints for 16px/20px (avoids <1px rotated AA washout)
    private static readonly (int X, int Y)[] SmallGridPulseCells =
    [
        (11, -3), (11, -2),
        (13, -1), (14, -2),
        (14, 1),  (15, 1)
    ];

    private static readonly (int X, int Y)[] CompactFramedPulseCells =
    [
        (10, -3), (10, -2),
        (12, -2), (13, -3),
        (12, 0),  (13, 0)
    ];

    // M1 angled vector pulse bars anchored in the 14u x 10u gamepad grid
    private const float PulseFocalX = 10.5f;
    private const float PulseFocalY = 1.6f;
    private const float PulseInnerRadius = 3.4f;
    private const float PulseWidth = 0.90f;
    private const float PulseCornerRadius = 0.22f;
    private static readonly (float AngleDeg, float LengthU)[] VectorPulseBars =
    [
        (-68f, 1.9f),
        (-44f, 2.1f),
        (-20f, 1.9f)
    ];

    // Official 14u x 10u gamepad silhouette polygon on integer grid (gx in [0..14], gy in [0..10])
    private static readonly PointF[] BodyOuterGrid =
    [
        new(6, 0), new(6, 1), new(8, 1), new(8, 0), new(11, 0), new(11, 1), new(12, 1), new(12, 2),
        new(13, 2), new(13, 4), new(14, 4), new(14, 9), new(13, 9), new(13, 10), new(10, 10), new(10, 8),
        new(9, 8), new(9, 7), new(5, 7), new(5, 8), new(4, 8), new(4, 10), new(1, 10), new(1, 9),
        new(0, 9), new(0, 4), new(1, 4), new(1, 2), new(2, 2), new(2, 1), new(3, 1), new(3, 0)
    ];

    // Left D-pad negative-space cutout (evenodd)
    private static readonly PointF[] DPadCutoutGrid =
    [
        new(5, 3), new(4, 3), new(4, 4), new(3, 4), new(3, 5), new(4, 5),
        new(4, 6), new(5, 6), new(5, 5), new(6, 5), new(6, 4), new(5, 4)
    ];

    // Right 4-button diamond negative-space cutout + 1u x 1u solid center island (evenodd)
    private static readonly PointF[] FaceOuterCutoutGrid =
    [
        new(11, 5), new(11, 4), new(10, 4), new(10, 3), new(9, 3), new(9, 4),
        new(8, 4), new(8, 5), new(9, 5), new(9, 6), new(10, 6), new(10, 5)
    ];

    private static readonly RectangleF FaceCenterIslandGrid = new(9, 4, 1, 1);

    public static bool IsLightTaskbar()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            object? raw = key?.GetValue("SystemUsesLightTheme");
            return raw is int value && value != 0;
        }
        catch
        {
            return false;
        }
    }

    public static int GetSystemTrayIconSize()
    {
        int size = GetSystemMetrics(SmCxSmIcon);
        return size is >= 16 and <= 64 ? size : 16;
    }

    public static Icon CreateTrayIcon(bool connected) => CreateTrayIcon(connected, null, null);

    public static Icon CreateTrayIcon(bool connected, bool? lightTaskbar = null, int? targetSize = null)
    {
        bool isLight = lightTaskbar ?? IsLightTaskbar();
        int size = Math.Clamp(targetSize ?? GetSystemTrayIconSize(), 16, 64);
        using Bitmap bmp = RenderTransparentTrayBitmap(size, connected, isLight);
        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using Icon temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    public static ImageSource CreateWindowIcon()
    {
        using Bitmap bmp = RenderAppBitmap(128);
        IntPtr hBitmap = bmp.GetHbitmap();
        try
        {
            return Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
        }
        finally
        {
            DeleteObject(hBitmap);
        }
    }

    public static void WriteMultiSizeIco(string filePath)
    {
        int[] sizes = [16, 32, 48, 64, 256];
        var pngs = new List<(int Size, byte[] Data)>(sizes.Length);
        foreach (int size in sizes)
        {
            using Bitmap bmp = RenderAppBitmap(size);
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            pngs.Add((size, ms.ToArray()));
        }

        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using var fs = File.Create(filePath);
        using var bw = new BinaryWriter(fs);
        bw.Write((ushort)0);              // reserved
        bw.Write((ushort)1);              // type = ICO
        bw.Write((ushort)pngs.Count);     // image count

        int offset = 6 + pngs.Count * 16;
        foreach (var (size, data) in pngs)
        {
            bw.Write((byte)(size >= 256 ? 0 : size));
            bw.Write((byte)(size >= 256 ? 0 : size));
            bw.Write((byte)0);            // palette
            bw.Write((byte)0);            // reserved
            bw.Write((ushort)1);          // color planes
            bw.Write((ushort)32);         // bits per pixel
            bw.Write((uint)data.Length);
            bw.Write((uint)offset);
            offset += data.Length;
        }

        foreach (var (_, data) in pngs)
        {
            bw.Write(data);
        }
    }

    private static Bitmap RenderTransparentTrayBitmap(int size, bool connected, bool lightTaskbar)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(bmp);
        g.Clear(DrawingColor.Transparent);

        DrawingColor bodyColor = lightTaskbar ? ObsidianBg : DrawingColor.White;
        DrawingColor pulseColor = connected
            ? (lightTaskbar ? ConnectedGreenLight : ConnectedGreenDark)
            : (lightTaskbar ? BrandBlueLight : BrandBlueDark);

        // Exact integer pixel-grid body + crisp pulses (opaque 1px hints at 16/20px, M1 angled bars at 32px+)
        if (size == 16 || size == 20 || (size >= 32 && size % 16 == 0))
        {
            int cell = size < 32 ? 1 : size / 16;
            int ox = (size - 16 * cell) / 2;
            int oy = size == 20 ? 6 : 4 * cell;
            DrawIntegerGridBody(g, cell, ox, oy, bodyColor);
            if (cell == 1)
            {
                DrawIntegerGridPulses(g, cell, ox, oy, pulseColor, SmallGridPulseCells);
            }
            else
            {
                DrawVectorPulses(g, cell, ox, oy, pulseColor, VectorPulseBars, PulseFocalX, PulseFocalY, PulseInnerRadius);
            }
            return bmp;
        }

        // Smooth full-width vector rendering for intermediate HiDPI sizes (e.g. 24px @ 150% DPI)
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        float fCell = size / 16f;
        float fOx = 0f;
        float fOy = (size - 13f * fCell) / 2f + 3f * fCell;
        DrawVectorMark(g, fCell, fOx, fOy, bodyColor, pulseColor);
        return bmp;
    }

    private static Bitmap RenderAppBitmap(int size)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(DrawingColor.Transparent);

        // Rounded Obsidian container matching app icon proportions (14/64 = 21.875% radius)
        float radius = size * (14f / 64f);
        using (GraphicsPath bg = RoundedRect(0, 0, size, size, radius))
        using (var bgBrush = new DrawingSolidBrush(ObsidianBg))
        {
            g.FillPath(bgBrush, bg);
        }

        // Crisp 1px integer-snapped compact body + opaque brand-blue pulses for 16px EXE/file-explorer icon layer
        if (size == 16)
        {
            DrawIntegerGridBody(g, cell: 1, ox: 1, oy: 5, DrawingColor.White);
            DrawIntegerGridPulses(g, cell: 1, ox: 1, oy: 5, BrandBlueDark, CompactFramedPulseCells);
            return bmp;
        }

        // Official optical sweet spot from gamepadly-app-icon-dark.svg (cell=22, ox=88, oy=178 on 512x512)
        float scale = size / 512f;
        float cell = 22f * scale;
        float ox = 88f * scale;
        float oy = 178f * scale;
        DrawVectorMark(g, cell, ox, oy, DrawingColor.White, BrandBlueDark);
        return bmp;
    }

    private static void DrawIntegerGridBody(Graphics g, int cell, int ox, int oy, DrawingColor bodyColor)
    {
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.None;

        using var bodyBrush = new DrawingSolidBrush(bodyColor);
        for (int gy = 0; gy < GamepadSolidRows.Length; gy++)
        {
            string row = GamepadSolidRows[gy];
            for (int gx = 0; gx < row.Length; gx++)
            {
                if (row[gx] == '#')
                {
                    g.FillRectangle(bodyBrush, ox + gx * cell, oy + gy * cell, cell, cell);
                }
            }
        }
    }

    private static void DrawIntegerGridPulses(
        Graphics g,
        int cell,
        int ox,
        int oy,
        DrawingColor pulseColor,
        (int X, int Y)[] pulseCells)
    {
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.None;

        using var pulseBrush = new DrawingSolidBrush(pulseColor);
        foreach (var (px, py) in pulseCells)
        {
            g.FillRectangle(pulseBrush, ox + px * cell, oy + py * cell, cell, cell);
        }
    }

    private static void DrawVectorPulses(
        Graphics g,
        float cell,
        float ox,
        float oy,
        DrawingColor pulseColor,
        (float AngleDeg, float LengthU)[] bars,
        float focalX,
        float focalY,
        float innerRadiusU)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        float fx = ox + focalX * cell;
        float fy = oy + focalY * cell;
        float rIn = innerRadiusU * cell;
        float w = PulseWidth * cell;
        float rx = PulseCornerRadius * cell;

        using var pulseBrush = new DrawingSolidBrush(pulseColor);
        foreach (var (angleDeg, lengthU) in bars)
        {
            float len = lengthU * cell;
            float rad = angleDeg * (MathF.PI / 180f);
            float cx = fx + (rIn + len * 0.5f) * MathF.Cos(rad);
            float cy = fy + (rIn + len * 0.5f) * MathF.Sin(rad);

            GraphicsState state = g.Save();
            g.TranslateTransform(cx, cy);
            g.RotateTransform(angleDeg);
            if (rx >= 0.5f)
            {
                using GraphicsPath bar = RoundedRect(-len * 0.5f, -w * 0.5f, len, w, rx);
                g.FillPath(pulseBrush, bar);
            }
            else
            {
                g.FillRectangle(pulseBrush, -len * 0.5f, -w * 0.5f, len, w);
            }
            g.Restore(state);
        }
    }

    private static void DrawVectorMark(
        Graphics g,
        float cell,
        float ox,
        float oy,
        DrawingColor bodyColor,
        DrawingColor pulseColor)
    {
        using (var bodyPath = new GraphicsPath(FillMode.Alternate))
        {
            bodyPath.AddPolygon(TransformGrid(BodyOuterGrid, cell, ox, oy));
            bodyPath.AddPolygon(TransformGrid(DPadCutoutGrid, cell, ox, oy));
            bodyPath.AddPolygon(TransformGrid(FaceOuterCutoutGrid, cell, ox, oy));
            bodyPath.AddRectangle(TransformRect(FaceCenterIslandGrid, cell, ox, oy));

            using var bodyBrush = new DrawingSolidBrush(bodyColor);
            g.FillPath(bodyBrush, bodyPath);
        }

        DrawVectorPulses(g, cell, ox, oy, pulseColor, VectorPulseBars, PulseFocalX, PulseFocalY, PulseInnerRadius);
    }

    private static PointF[] TransformGrid(PointF[] gridPoints, float cell, float ox, float oy)
    {
        var pts = new PointF[gridPoints.Length];
        for (int i = 0; i < gridPoints.Length; i++)
        {
            pts[i] = new PointF(ox + gridPoints[i].X * cell, oy + gridPoints[i].Y * cell);
        }
        return pts;
    }

    private static RectangleF TransformRect(RectangleF gridRect, float cell, float ox, float oy) =>
        new(ox + gridRect.X * cell, oy + gridRect.Y * cell, gridRect.Width * cell, gridRect.Height * cell);

    private static GraphicsPath RoundedRect(float x, float y, float w, float h, float r)
    {
        float d = r * 2f;
        var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr hObject);
}
