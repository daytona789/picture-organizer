using System.Runtime.InteropServices;
using PictureOrganizer.Core.Media;

namespace PictureOrganizer.Infrastructure.Metadata;

/// <summary>
/// Reads video properties (duration, dimensions, encoded date) using the native Windows Shell Property System (ADR 0042).
/// Does not require external codecs or ffmpeg binaries.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class ShellPropertyReader
{
    private static readonly Guid ShellItem2Guid = new("7e9fb0d3-919f-4307-ab2e-9b1860316693");

    // System.Media.Duration: 100-nanosecond units (uint64)
    private static readonly PropertyKey PkeyMediaDuration =
        new(new Guid("64440490-4c8b-11d0-a520-000000000000"), 3);

    // System.Media.DateEncoded: FILETIME
    private static readonly PropertyKey PkeyMediaDateEncoded =
        new(new Guid("2e4b640d-5037-4072-b8e0-47b5b9d799f1"), 100);

    // System.Video.FrameWidth: uint32
    private static readonly PropertyKey PkeyVideoFrameWidth =
        new(new Guid("64440492-4c8b-11d0-a520-000000000000"), 3);

    // System.Video.FrameHeight: uint32
    private static readonly PropertyKey PkeyVideoFrameHeight =
        new(new Guid("64440492-4c8b-11d0-a520-000000000000"), 4);

    public static bool TryGetVideoProperties(
        string filePath,
        out double? durationSeconds,
        out DateTimeOffset? dateTakenUtc,
        out int? widthPx,
        out int? heightPx)
    {
        durationSeconds = null;
        dateTakenUtc = null;
        widthPx = null;
        heightPx = null;

        if (string.IsNullOrWhiteSpace(filePath) || !OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            var hr = SHCreateItemFromParsingName(filePath, IntPtr.Zero, ShellItem2Guid, out var shellItem);
            if (hr != 0 || shellItem is null)
            {
                return false;
            }

            try
            {
                var pkeyDuration = PkeyMediaDuration;
                if (shellItem.GetUInt64(ref pkeyDuration, out var duration100ns) == 0 && duration100ns > 0)
                {
                    durationSeconds = (double)duration100ns / 10_000_000.0;
                }

                var pkeyDate = PkeyMediaDateEncoded;
                if (shellItem.GetFileTime(ref pkeyDate, out var ft) == 0)
                {
                    long fileTime = ((long)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;
                    if (fileTime > 0)
                    {
                        dateTakenUtc = DateTimeOffset.FromFileTime(fileTime).ToUniversalTime();
                    }
                }

                var pkeyWidth = PkeyVideoFrameWidth;
                if (shellItem.GetUInt32(ref pkeyWidth, out var w) == 0 && w > 0)
                {
                    widthPx = (int)w;
                }

                var pkeyHeight = PkeyVideoFrameHeight;
                if (shellItem.GetUInt32(ref pkeyHeight, out var h) == 0 && h > 0)
                {
                    heightPx = (int)h;
                }

                return durationSeconds.HasValue || dateTakenUtc.HasValue || widthPx.HasValue;
            }
            finally
            {
                Marshal.ReleaseComObject(shellItem);
            }
        }
        catch
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid fmtid;
        public uint pid;

        public PropertyKey(Guid fmtid, uint pid)
        {
            this.fmtid = fmtid;
            this.pid = pid;
        }
    }

    [ComImport]
    [Guid("7e9fb0d3-919f-4307-ab2e-9b1860316693")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem2
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IntPtr ppsi);
        void GetDisplayName(uint sigdnName, out IntPtr ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IntPtr psi, uint hint, out int piOrder);

        [PreserveSig]
        int GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig]
        int GetPropertyStoreWithCredentials(int flags, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig]
        int GetProperty(IntPtr key, IntPtr pv);
        [PreserveSig]
        int GetCLSID(IntPtr key, out Guid pclsid);
        [PreserveSig]
        int GetFileTime(ref PropertyKey key, out System.Runtime.InteropServices.ComTypes.FILETIME pft);
        [PreserveSig]
        int GetInt32(ref PropertyKey key, out int pi);
        [PreserveSig]
        int GetString(ref PropertyKey key, [MarshalAs(UnmanagedType.LPWStr)] out string ppsz);
        [PreserveSig]
        int GetUInt32(ref PropertyKey key, out uint pui);
        [PreserveSig]
        int GetUInt64(ref PropertyKey key, out ulong pull);
        [PreserveSig]
        int GetBool(ref PropertyKey key, out bool pf);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        IntPtr pbc,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        out IShellItem2 ppv);
}
