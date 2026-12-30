# Draws the MaxaBackup icon (variant "M in a round arrow")
# into installer\maxabackup.ico with 16..256 px images. Same drawing as installer\maxabackup.svg.
# Run: powershell -ExecutionPolicy Bypass -File installer\make-icon.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class MaxaIcon
{
    static readonly Color Blue = Color.FromArgb(0x1F, 0x6F, 0xB2);

    // Drawing in a 100 x 100 box, scaled to the size.
    public static byte[] Png(int size)
    {
        using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            float k = size / 100f;
            g.ScaleTransform(k, k);

            using (var tile = RoundRect(4, 4, 92, 92, 20))
            using (var b = new SolidBrush(Blue)) g.FillPath(b, tile);

            // Small sizes get slightly thicker lines so they stay readable.
            float w = size <= 16 ? 9f : size <= 32 ? 8f : 7f;
            using (var pen = new Pen(Color.White, w))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                g.DrawArc(pen, 20, 20, 60, 60, -40, 310);
                g.DrawLines(pen, new[] { new PointF(36, 63), new PointF(36, 39), new PointF(50, 53), new PointF(64, 39), new PointF(64, 63) });
            }
            using (var white = new SolidBrush(Color.White))
                g.FillPolygon(white, new[] { new PointF(47, 9), new PointF(62, 20), new PointF(47, 31) });

            using (var ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); return ms.ToArray(); }
        }
    }

    static GraphicsPath RoundRect(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        float d = r * 2;
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // .ico with PNG images (Windows Vista and later).
    public static void Ico(string path, int[] sizes)
    {
        var images = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++) images[i] = Png(sizes[i]);
        using (var w = new BinaryWriter(File.Create(path)))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                int s = sizes[i];
                w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s));
                w.Write((byte)0); w.Write((byte)0);
                w.Write((short)1); w.Write((short)32);
                w.Write(images[i].Length); w.Write(offset);
                offset += images[i].Length;
            }
            foreach (var img in images) w.Write(img);
        }
    }
}
'@
$out = Join-Path $PSScriptRoot 'maxabackup.ico'
[MaxaIcon]::Ico($out, @(16, 20, 24, 32, 40, 48, 64, 128, 256))
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'maxabackup-256.png'), [MaxaIcon]::Png(256))
Write-Host "Icon: $out"
