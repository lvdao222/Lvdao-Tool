<#
生成 Lvdao ToolBox 自己的图标（不复制上游 VioletToolBox 的 logo）。

图形为程序化绘制的几何形状：蓝紫渐变圆角方块 + 白色猫头剪影 + 粉色鼻尖。
本脚本按 GPL-3.0 随仓库分发，任何人都能复现同样的图标。
#>

param(
    [string]$OutDir = (Join-Path $PSScriptRoot '..\VioletToolBox'),
    [string]$PreviewDir = (Join-Path $PSScriptRoot '..\artifacts')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class LvdaoIcon
{
    static Bitmap Render(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Color.Transparent);

            float s = size;
            float margin = s * 0.03f;
            float radius = s * 0.23f;
            var rect = new RectangleF(margin, margin, s - 2 * margin, s - 2 * margin);
            using (var path = RoundedRect(rect, radius * 2))
            using (var brush = new LinearGradientBrush(rect,
                       Color.FromArgb(255, 0x9D, 0xC2, 0xF0),
                       Color.FromArgb(255, 0x4F, 0x6F, 0xAE), 45f))
            {
                g.FillPath(brush, path);
            }

            using (var white = new SolidBrush(Color.White))
            {
                g.FillPolygon(white, new[]
                {
                    new PointF(s * 0.250f, s * 0.400f),
                    new PointF(s * 0.305f, s * 0.135f),
                    new PointF(s * 0.490f, s * 0.360f)
                });
                g.FillPolygon(white, new[]
                {
                    new PointF(s * 0.750f, s * 0.400f),
                    new PointF(s * 0.695f, s * 0.135f),
                    new PointF(s * 0.510f, s * 0.360f)
                });
                g.FillEllipse(white, s * 0.255f, s * 0.335f, s * 0.49f, s * 0.45f);
            }

            using (var eye = new SolidBrush(Color.FromArgb(255, 0x3B, 0x57, 0x92)))
            {
                g.FillEllipse(eye, s * 0.375f, s * 0.505f, s * 0.075f, s * 0.095f);
                g.FillEllipse(eye, s * 0.550f, s * 0.505f, s * 0.075f, s * 0.095f);
            }

            using (var pink = new SolidBrush(Color.FromArgb(255, 0xF2, 0xA7, 0xC3)))
            {
                g.FillPolygon(pink, new[]
                {
                    new PointF(s * 0.465f, s * 0.635f),
                    new PointF(s * 0.535f, s * 0.635f),
                    new PointF(s * 0.500f, s * 0.700f)
                });
            }
        }
        return bmp;
    }

    static GraphicsPath RoundedRect(RectangleF r, float d)
    {
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void SavePreview(string path)
    {
        using (var bmp = Render(256))
            bmp.Save(path, ImageFormat.Png);
    }

    public static void SaveIco(string path, int[] sizes)
    {
        var frames = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++)
        {
            using (var bmp = Render(sizes[i]))
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                frames[i] = ms.ToArray();
            }
        }

        using (var fs = File.Create(path))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write((ushort)0);
            bw.Write((ushort)1);
            bw.Write((ushort)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                byte dim = sizes[i] >= 256 ? (byte)0 : (byte)sizes[i];
                bw.Write(dim);
                bw.Write(dim);
                bw.Write((byte)0);
                bw.Write((byte)0);
                bw.Write((ushort)1);
                bw.Write((ushort)32);
                bw.Write((uint)frames[i].Length);
                bw.Write((uint)offset);
                offset += frames[i].Length;
            }
            foreach (var frame in frames)
                bw.Write(frame);
        }
    }
}
'@

$sizes = [int[]](16, 24, 32, 48, 64, 128, 256)
if (-not (Test-Path $PreviewDir)) { New-Item -ItemType Directory -Path $PreviewDir | Out-Null }
[LvdaoIcon]::SavePreview((Join-Path $PreviewDir 'icon-preview.png'))
[LvdaoIcon]::SaveIco((Join-Path $OutDir 'Lvdao.ico'), $sizes)
[LvdaoIcon]::SaveIco((Join-Path $OutDir 'logo2.ico'), $sizes)

Write-Output "icons written to $OutDir; preview in $PreviewDir"
