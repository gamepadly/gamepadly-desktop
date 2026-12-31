using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DrawingColor = System.Drawing.Color;
using DrawingSolidBrush = System.Drawing.SolidBrush;

namespace Gamepadly.Desktop.Ui.Branding;

/// <summary>
/// Renders the Gamepadly pixel-pulse brand mark on an Apple Obsidian (#1C1C1E) rounded surface
/// using a 14u x 10u integer grid and orthogonal 90-degree pulse coordinates.
/// </summary>
public static class AppIconFactory
{
    private static readonly DrawingColor ObsidianBg = DrawingColor.FromArgb(28, 28, 30);      // #1C1C1E
    private static readonly DrawingColor BrandBlueDark = DrawingColor.FromArgb(10, 132, 255); // #0A84FF
    private static readonly DrawingColor ConnectedGreen = DrawingColor.FromArgb(52, 199, 89); // #34C759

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

    // Orthogonal 90-degree pixel pulse rectangles in top-right quadrant
    private static readonly RectangleF[] PulseRectsGrid =
    [
        new(11, -3, 1, 2), // top vertical pulse
        new(13, -1, 1, 1), // diagonal step 1
        new(14, -2, 1, 1), // diagonal step 2
        new(14, 1, 2, 1)   // right horizontal pulse
    ];

    public static Icon CreateTrayIcon(bool connected)
    {
        using Bitmap bmp = RenderBitmap(64, connected, isSmallTray: true);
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
        using Bitmap bmp = RenderBitmap(128, connected: false, isSmallTray: false);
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
            using Bitmap bmp = RenderBitmap(size, connected: false, isSmallTray: size <= 24);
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

    private static Bitmap RenderBitmap(int size, bool connected, bool isSmallTray)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(DrawingColor.Transparent);

        // Rounded Obsidian container matching favicon.svg proportions (14/64 = 21.875% radius)
        float radius = size * (14f / 64f);
        using (GraphicsPath bg = RoundedRect(0, 0, size, size, radius))
        using (var bgBrush = new DrawingSolidBrush(ObsidianBg))
        {
            g.FillPath(bgBrush, bg);
        }

        // Official optical sweet spot from gamepadly-app-icon-dark.svg (cell=22, ox=88, oy=178 on 512x512)
        float scale = size / 512f;
        float cell = 22f * scale;
        float ox = 88f * scale;
        float oy = 178f * scale;

        // Small icon override from favicon.svg (cell=3, ox=9, oy=22 on 64x64) for crisp low-res readability
        if (size <= 24)
        {
            float smallScale = size / 64f;
            cell = 3f * smallScale;
            ox = 9f * smallScale;
            oy = 22f * smallScale;
        }

        using (var bodyPath = new GraphicsPath(FillMode.Alternate))
        {
            bodyPath.AddPolygon(TransformGrid(BodyOuterGrid, cell, ox, oy));
            bodyPath.AddPolygon(TransformGrid(DPadCutoutGrid, cell, ox, oy));
            bodyPath.AddPolygon(TransformGrid(FaceOuterCutoutGrid, cell, ox, oy));
            bodyPath.AddRectangle(TransformRect(FaceCenterIslandGrid, cell, ox, oy));

            using var whiteBrush = new DrawingSolidBrush(DrawingColor.White);
            g.FillPath(whiteBrush, bodyPath);
        }

        // Pulses: #0A84FF brand blue (white at <=24px idle for small-icon contrast, #34C759 green when connected)
        DrawingColor pulseColor = connected
            ? ConnectedGreen
            : (isSmallTray && size <= 24 ? DrawingColor.White : BrandBlueDark);

        using (var pulseBrush = new DrawingSolidBrush(pulseColor))
        {
            foreach (RectangleF rect in PulseRectsGrid)
            {
                g.FillRectangle(pulseBrush, TransformRect(rect, cell, ox, oy));
            }
        }

        return bmp;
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

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr hObject);
}
