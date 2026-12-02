using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using VpnZapretTray.Core.Domain;

namespace VpnZapretTray.UI.Services;

/// <summary>
/// Renders crisp vector tray icons in the ORBIT visual language (orbital sphere,
/// tilted orbit ring, and Discord-style bottom-right status badge) for both
/// Avalonia WindowIcon and native 32bpp ARGB Win32 HICON handles.
/// </summary>
public static class TrayIconRenderer
{
    private const uint DibRgbColors = 0;
    private const uint BiBitfields = 3;

    private static readonly StreamGeometry SparkBoltGeometry = StreamGeometry.Parse(
        "M17.1,10.6 L12.9,16.4 H15.8 L14.7,21.4 L19.1,15.4 H16.1 Z");

    public static byte[]? RenderPngBytes(OperationMode mode, bool isBusy, bool hasError, int pixelSize = 32)
    {
        try
        {
            using RenderTargetBitmap rtb = RenderToBitmap(mode, isBusy, hasError, pixelSize);
            using MemoryStream ms = new();
            rtb.Save(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static RenderTargetBitmap RenderToBitmap(OperationMode mode, bool isBusy, bool hasError, int pixelSize)
    {
        PixelSize size = new(pixelSize, pixelSize);
        RenderTargetBitmap rtb = new(size, new Vector(96, 96));
        double scale = pixelSize / 32.0;

        using (DrawingContext ctx = rtb.CreateDrawingContext())
        using (ctx.PushTransform(Matrix.CreateScale(scale, scale)))
        {
            Color accent = mode switch
            {
                OperationMode.Zapret => Color.Parse("#38E1FF"),
                OperationMode.Hybrid => Color.Parse("#FFB020"),
                OperationMode.Vpn => Color.Parse("#2EE8A5"),
                _ => Color.Parse("#9D7BFF")
            };

            Color sphereCenter = mode switch
            {
                OperationMode.Zapret => Color.Parse("#FF15384B"),
                OperationMode.Hybrid => Color.Parse("#FF3E2B11"),
                OperationMode.Vpn => Color.Parse("#FF123D31"),
                _ => Color.Parse("#FF221B38")
            };

            Color sphereEdge = Color.Parse("#FF0B0E17");

            RadialGradientBrush sphereFill = new()
            {
                Center = new RelativePoint(0.36, 0.34, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.36, 0.34, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.75, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.75, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(sphereCenter, 0.0),
                    new GradientStop(sphereEdge, 1.0)
                ]
            };

            // Back-half glow behind orb
            RadialGradientBrush ambientGlow = new()
            {
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(92, accent.R, accent.G, accent.B), 0.35),
                    new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1.0)
                ]
            };
            ctx.DrawEllipse(ambientGlow, null, new Point(16, 16), 15.2, 15.2);

            // Tilted elliptical orbital ring emerging from behind the central sphere
            Matrix orbitMatrix =
                Matrix.CreateTranslation(-16, -16) *
                Matrix.CreateRotation(-28.0 * Math.PI / 180.0) *
                Matrix.CreateTranslation(16, 16);

            using (ctx.PushTransform(orbitMatrix))
            {
                Pen orbitPen = new(new SolidColorBrush(Color.FromArgb(245, accent.R, accent.G, accent.B)), 2.4);
                ctx.DrawEllipse(null, orbitPen, new Point(16, 16), 14.4, 5.4);
            }

            // Central ORBIT glass sphere occluding the ring pass-behind for clean symbol contrast
            Pen sphereRim = new(new SolidColorBrush(Color.FromArgb(240, accent.R, accent.G, accent.B)), 2.2);
            ctx.DrawEllipse(sphereFill, sphereRim, new Point(16, 16), 9.6, 9.6);

            // Inner core symbol matching active mode
            if (mode == OperationMode.Zapret)
            {
                ctx.DrawGeometry(new SolidColorBrush(Color.Parse("#FF9AF2FF")), null, SparkBoltGeometry);
            }
            else if (mode == OperationMode.Hybrid)
            {
                ctx.DrawEllipse(new SolidColorBrush(Color.FromArgb(95, 56, 225, 255)), null, new Point(16, 16), 5.4, 5.4);
                ctx.DrawGeometry(new SolidColorBrush(Color.Parse("#FFFFD670")), null, SparkBoltGeometry);
            }
            else if (mode == OperationMode.Vpn)
            {
                ctx.DrawEllipse(new SolidColorBrush(Color.FromArgb(95, accent.R, accent.G, accent.B)), null, new Point(16, 16), 5.2, 5.2);
                ctx.DrawEllipse(new SolidColorBrush(Color.Parse("#FF7DFFCE")), null, new Point(16, 16), 3.0, 3.0);
            }
            else
            {
                ctx.DrawEllipse(new SolidColorBrush(Color.Parse("#FFC9B5FF")), null, new Point(16, 16), 2.8, 2.8);
            }

            // Discord-style status dot in bottom-right corner with dark cutout ring
            Color badgeColor = hasError
                ? Color.Parse("#FFF06565")
                : isBusy
                    ? Color.Parse("#FFF5A524")
                    : mode switch
                    {
                        OperationMode.Zapret => Color.Parse("#FF38E1FF"),
                        OperationMode.Hybrid => Color.Parse("#FFFFB020"),
                        OperationMode.Vpn => Color.Parse("#FF2EE8A5"),
                        _ => Color.Parse("#FF9EA6BA")
                    };

            ctx.DrawEllipse(
                new SolidColorBrush(badgeColor),
                new Pen(new SolidColorBrush(Color.Parse("#FF0B0D14")), 1.9),
                new Point(25.2, 25.2),
                4.0,
                4.0);
        }

        return rtb;
    }

    public static WindowIcon? Render(OperationMode mode, bool isBusy, bool hasError)
    {
        byte[]? pngBytes = RenderPngBytes(mode, isBusy, hasError, 32);
        if (pngBytes is null)
        {
            return null;
        }

        try
        {
            using MemoryStream ms = new(pngBytes);
            return new WindowIcon(ms);
        }
        catch
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    public static IntPtr CreateWin32Icon(OperationMode mode, bool isBusy, bool hasError, int pixelSize = 32)
    {
        if (pixelSize <= 0)
        {
            pixelSize = 32;
        }

        try
        {
            using RenderTargetBitmap rtb = RenderToBitmap(mode, isBusy, hasError, pixelSize);
            int stride = pixelSize * 4;
            int byteCount = stride * pixelSize;

            BITMAPV5HEADER bi = new()
            {
                bV5Size = (uint)Marshal.SizeOf<BITMAPV5HEADER>(),
                bV5Width = pixelSize,
                bV5Height = -pixelSize, // top-down DIB matching Avalonia pixel buffer
                bV5Planes = 1,
                bV5BitCount = 32,
                bV5Compression = BiBitfields,
                bV5RedMask = 0x00FF0000,
                bV5GreenMask = 0x0000FF00,
                bV5BlueMask = 0x000000FF,
                bV5AlphaMask = 0xFF000000
            };

            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr hColorBitmap = CreateDIBSection(screenDc, ref bi, DibRgbColors, out IntPtr pBits, IntPtr.Zero, 0);
            _ = ReleaseDC(IntPtr.Zero, screenDc);

            if (hColorBitmap == IntPtr.Zero || pBits == IntPtr.Zero)
            {
                if (hColorBitmap != IntPtr.Zero)
                {
                    _ = DeleteObject(hColorBitmap);
                }

                return IntPtr.Zero;
            }

            int maskStride = ((pixelSize + 31) / 32) * 4;
            byte[] maskZeroBits = new byte[maskStride * pixelSize];
            IntPtr hMaskBitmap = CreateBitmap(pixelSize, pixelSize, 1, 1, maskZeroBits);
            if (hMaskBitmap == IntPtr.Zero)
            {
                _ = DeleteObject(hColorBitmap);
                return IntPtr.Zero;
            }

            try
            {
                rtb.CopyPixels(new PixelRect(0, 0, pixelSize, pixelSize), pBits, byteCount, stride);

                ICONINFO iconInfo = new()
                {
                    fIcon = true,
                    xHotspot = 0,
                    yHotspot = 0,
                    hbmMask = hMaskBitmap,
                    hbmColor = hColorBitmap
                };

                return CreateIconIndirect(ref iconInfo);
            }
            finally
            {
                _ = DeleteObject(hColorBitmap);
                _ = DeleteObject(hMaskBitmap);
            }
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPV5HEADER
    {
        public uint bV5Size;
        public int bV5Width;
        public int bV5Height;
        public ushort bV5Planes;
        public ushort bV5BitCount;
        public uint bV5Compression;
        public uint bV5SizeImage;
        public int bV5XPelsPerMeter;
        public int bV5YPelsPerMeter;
        public uint bV5ClrUsed;
        public uint bV5ClrImportant;
        public uint bV5RedMask;
        public uint bV5GreenMask;
        public uint bV5BlueMask;
        public uint bV5AlphaMask;
        public uint bV5CSType;
        public CIEXYZTRIPLE bV5Endpoints;
        public uint bV5GammaRed;
        public uint bV5GammaGreen;
        public uint bV5GammaBlue;
        public uint bV5Intent;
        public uint bV5ProfileData;
        public uint bV5ProfileSize;
        public uint bV5Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CIEXYZ
    {
        public int ciexyzX;
        public int ciexyzY;
        public int ciexyzZ;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CIEXYZTRIPLE
    {
        public CIEXYZ ciexyzRed;
        public CIEXYZ ciexyzGreen;
        public CIEXYZ ciexyzBlue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public uint xHotspot;
        public uint yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [SupportedOSPlatform("windows")]
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BITMAPV5HEADER pbmi,
        uint usage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint offset);

    [SupportedOSPlatform("windows")]
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, byte[]? lpBits);

    [SupportedOSPlatform("windows")]
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr ho);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);
}
