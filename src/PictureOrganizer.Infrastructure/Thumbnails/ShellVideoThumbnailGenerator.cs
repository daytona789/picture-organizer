using System.IO;
using System.Runtime.InteropServices;
using ImageMagick;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Media;

namespace PictureOrganizer.Infrastructure.Thumbnails;

/// <summary>
/// Renders video poster thumbnails via the native Windows Shell IShellItemImageFactory (ADR 0042).
/// Uses Windows Media Foundation hardware-accelerated decoders without requiring external ffmpeg binaries.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class ShellVideoThumbnailGenerator : IThumbnailGenerator
{
    private const int JpegQuality = 85;
    private static readonly Guid ShellItemImageFactoryGuid = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    public async Task<GeneratedThumbnail?> GenerateAsync(
        string sourcePath,
        string destinationPath,
        int maxEdgePixels,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEdgePixels, 1);

        if (!File.Exists(sourcePath) || !OperatingSystem.IsWindows())
        {
            return null;
        }

        return await Task.Run(() => ExtractAndSaveThumbnail(sourcePath, destinationPath, maxEdgePixels, cancellationToken), cancellationToken);
    }

    public async Task<GeneratedThumbnail?> GenerateCropAsync(
        string sourcePath,
        string destinationPath,
        int x,
        int y,
        int width,
        int height,
        int maxEdgePixels,
        CancellationToken cancellationToken = default)
    {
        var baseThumb = await GenerateAsync(sourcePath, destinationPath, maxEdgePixels * 2, cancellationToken);
        if (baseThumb is null)
        {
            return null;
        }

        try
        {
            using var image = new MagickImage();
            await image.ReadAsync(destinationPath, cancellationToken);
            image.Crop(new MagickGeometry(x, y, (uint)width, (uint)height));
            image.Resize(new MagickGeometry((uint)maxEdgePixels, (uint)maxEdgePixels) { Greater = true });
            image.Quality = JpegQuality;
            await image.WriteAsync(destinationPath, MagickFormat.Jpeg, cancellationToken);

            return new GeneratedThumbnail(
                checked((int)image.Width),
                checked((int)image.Height),
                baseThumb.SourceWidthPx,
                baseThumb.SourceHeightPx);
        }
        catch
        {
            return baseThumb;
        }
    }

    private static GeneratedThumbnail? ExtractAndSaveThumbnail(
        string sourcePath,
        string destinationPath,
        int maxEdgePixels,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var hr = NativeMethods.SHCreateItemFromParsingName(
            sourcePath,
            IntPtr.Zero,
            ShellItemImageFactoryGuid,
            out var factory);

        if (hr != 0 || factory is null)
        {
            return null;
        }

        IntPtr hBitmap = IntPtr.Zero;
        try
        {
            var size = new NativeMethods.SIZE(maxEdgePixels, maxEdgePixels);
            var flags = NativeMethods.SIIGBF.SIIGBF_RESIZETOFIT | NativeMethods.SIIGBF.SIIGBF_BIGGERSIZEOK;

            var getImgHr = factory.GetImage(size, flags, out hBitmap);
            if (getImgHr != 0 || hBitmap == IntPtr.Zero)
            {
                // Fall back to RESIZETOFIT without BIGGERSIZEOK
                getImgHr = factory.GetImage(size, NativeMethods.SIIGBF.SIIGBF_RESIZETOFIT, out hBitmap);
            }

            if (getImgHr != 0 || hBitmap == IntPtr.Zero)
            {
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();

            var hdc = NativeMethods.CreateCompatibleDC(IntPtr.Zero);
            if (hdc == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                var bmi = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>()
                };

                // Query dimensions
                if (NativeMethods.GetDIBits(hdc, hBitmap, 0, 0, null, ref bmi, 0) == 0)
                {
                    return null;
                }

                int width = bmi.biWidth;
                int height = Math.Abs(bmi.biHeight);
                if (width <= 0 || height <= 0)
                {
                    return null;
                }

                // Force 32-bit uncompressed top-down BGRA
                bmi.biBitCount = 32;
                bmi.biCompression = 0; // BI_RGB
                bmi.biHeight = -height; // Top-down
                bmi.biPlanes = 1;
                bmi.biSizeImage = (uint)(width * height * 4);

                var rawPixels = new byte[width * height * 4];
                var linesCopied = NativeMethods.GetDIBits(hdc, hBitmap, 0, (uint)height, rawPixels, ref bmi, 0);
                if (linesCopied == 0)
                {
                    return null;
                }

                var readSettings = new MagickReadSettings
                {
                    Format = MagickFormat.Bgra,
                    Width = (uint)width,
                    Height = (uint)height,
                };

                using var image = new MagickImage(rawPixels, readSettings);
                image.Quality = JpegQuality;

                var destinationDirectory = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrEmpty(destinationDirectory))
                {
                    Directory.CreateDirectory(destinationDirectory);
                }

                image.Write(destinationPath, MagickFormat.Jpeg);
                return new GeneratedThumbnail(width, height, width, height);
            }
            finally
            {
                NativeMethods.DeleteDC(hdc);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero)
            {
                NativeMethods.DeleteObject(hBitmap);
            }

            Marshal.ReleaseComObject(factory);
        }
    }

    private static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct SIZE
        {
            public int cx;
            public int cy;
            public SIZE(int cx, int cy) { this.cx = cx; this.cy = cy; }
        }

        [Flags]
        internal enum SIIGBF
        {
            SIIGBF_RESIZETOFIT = 0x00,
            SIIGBF_BIGGERSIZEOK = 0x01,
            SIIGBF_MEMORYONLY = 0x02,
            SIIGBF_ICONONLY = 0x04,
            SIIGBF_THUMBNAILONLY = 0x08,
            SIIGBF_INCACHEONLY = 0x10,
            SIIGBF_CROPTOSQUARE = 0x20,
            SIIGBF_WIDETHUMBNAILS = 0x40,
            SIIGBF_ICONBACKGROUND = 0x80,
            SIIGBF_SCALEUP = 0x100,
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [ComImport]
        [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage(
                [In] SIZE size,
                [In] SIIGBF flags,
                [Out] out IntPtr phbm);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
            out IShellItemImageFactory ppv);

        [DllImport("gdi32.dll", SetLastError = true)]
        internal static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll", SetLastError = true)]
        internal static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll", SetLastError = true)]
        internal static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll", SetLastError = true)]
        internal static extern int GetDIBits(
            IntPtr hdc,
            IntPtr hbm,
            uint start,
            uint lines,
            [Out] byte[]? lpvBits,
            ref BITMAPINFOHEADER lpbmi,
            uint usage);
    }
}
