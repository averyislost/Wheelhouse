using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Wheelhouse.SelfTest;

/// <summary>A music file's details as Windows itself reads them (the property system that File Explorer's columns use).
/// Only reads the file.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsProperties
{
    internal readonly record struct Details(string Title, string Artist, string Album, double Seconds);

    private static readonly PropertyKey Title = new("F29F85E0-4FF9-1068-AB91-08002B27B3D9", 2);       // System.Title
    private static readonly PropertyKey Artist = new("56A3372E-CE9C-11D2-9F0E-006097C686F6", 2);      // System.Music.Artist
    private static readonly PropertyKey Album = new("56A3372E-CE9C-11D2-9F0E-006097C686F6", 4);       // System.Music.AlbumTitle
    private static readonly PropertyKey Duration = new("64440490-4C8B-11D1-8B70-080036B11A03", 3);    // System.Media.Duration (100 ns)

    public static Details Read(string path)
    {
        var id = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, id, out var store) < 0) return default;
        try { return new Details(Text(store, Title), Text(store, Artist), Text(store, Album), ulong.TryParse(Text(store, Duration), out var ticks) ? ticks / 1e7 : 0); }
        finally { Marshal.ReleaseComObject(store); }
    }

    private static string Text(IPropertyStore store, PropertyKey key)
    {
        if (store.GetValue(key, out var value) < 0) return "";   // above 0 is success too (a FLAC's artist comes with one)
        try
        {
            if (PropVariantToStringAlloc(value, out var text) < 0) return "";
            try { return Marshal.PtrToStringUni(text) ?? ""; }
            finally { Marshal.FreeCoTaskMem(text); }
        }
        finally { PropVariantClear(ref value); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct PropertyKey(string format, int id)
    {
        public readonly Guid Format = new(format);
        public readonly int Id = id;
    }

    /// <summary>A PROPVARIANT: the type, and room for the largest value (a counted array).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type, Reserved1, Reserved2, Reserved3;
        public IntPtr Value1, Value2;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(in PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(in PropertyKey key, in PropVariant value);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr context, int flags, in Guid id, out IPropertyStore store);

    [DllImport("propsys.dll")]
    private static extern int PropVariantToStringAlloc(in PropVariant value, out IntPtr text);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);
}
