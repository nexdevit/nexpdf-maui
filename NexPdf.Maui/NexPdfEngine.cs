using System.Runtime.InteropServices;

namespace Nexdevit.NexPdf.Maui;

/// <summary>Engine-wide calls: licensing, page geometry and errors.</summary>
public static class NexPdfEngine
{
#if IOS || MACCATALYST
    private const string Lib = "__Internal";
#else
    private const string Lib = "nexpdf_ffi";
#endif

    [DllImport(Lib)] private static extern int nexpdf_license_activate(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string key,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string platform,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string appId);
    [DllImport(Lib)] private static extern IntPtr nexpdf_last_error();
    [DllImport(Lib)] private static extern void nexpdf_free_string(IntPtr s);
    [DllImport(Lib)] internal static extern double nexpdf_page_width(IntPtr doc, nuint page);
    [DllImport(Lib)] internal static extern double nexpdf_page_height(IntPtr doc, nuint page);

    /// <summary>The platform id a license must be issued for on this device.</summary>
    public static string Platform =>
        OperatingSystem.IsIOS() || OperatingSystem.IsMacCatalyst() ? "ios"
        : OperatingSystem.IsAndroid() ? "android"
        : OperatingSystem.IsWindows() ? "windows"
        : OperatingSystem.IsMacOS() ? "macos"
        : "linux";

    /// <summary>Activates a license (key or XML). <paramref name="appId"/> is the bundle id / package name.
    /// True for a commercial license (engine status 2) or a trial (1).</summary>
    public static bool Activate(string license, string appId)
    {
        if (nexpdf_license_activate(license, Platform, appId) >= 1) return true;
        LastError = TakeError();
        return false;
    }

    /// <summary>The error message of the last failed call, if any.</summary>
    public static string? LastError { get; private set; }

    internal static string? TakeError()
    {
        var p = nexpdf_last_error();
        if (p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(p); } finally { nexpdf_free_string(p); }
    }
}
