using System.IO;
using System.Runtime.InteropServices;

namespace Luma.Host.Desktop;

internal static class DesktopExecutableMetadataReader
{
    private const int MaxResourceBytes = 256 * 1024;

    internal static DesktopExecutableMetadata? Read(string path)
    {
        nint buffer = 0;
        try
        {
            // Only local executable files. No reparse traversal, remote resources, registrations or execution.
            if (string.IsNullOrWhiteSpace(path) || path.Length > 32768 || path.Any(char.IsControl) || path.IndexOfAny(['"', '*', '?', '|', '<', '>']) >= 0 ||
                path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
                !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                GetDriveType(path[..3]) is not (2 or 3 or 6)) return null;
            var file = new FileInfo(path);
            var ancestors = new List<DirectoryInfo>();
            for (var directory = file.Directory; directory is not null; directory = directory.Parent)
                ancestors.Add(directory);
            // Reject a junction/symlink before descending through it or querying the target file.
            foreach (var directory in ancestors.AsEnumerable().Reverse())
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || !file.Exists || file.Length is <= 0 or > 536870912) return null;
            var size = GetFileVersionInfoSize(path, out _);
            if (size is 0 or > MaxResourceBytes) return null;
            buffer = Marshal.AllocHGlobal((int)size);
            if (!GetFileVersionInfo(path, 0, size, buffer)) return null;
            if (!VerQueryValue(buffer, @"\VarFileInfo\Translation", out var translations, out var translationBytes) ||
                translationBytes < 4 || !Inside(translations, translationBytes, buffer, size)) return null;
            var translationsToRead = Math.Min(32, (int)(translationBytes / 4));
            for (var n = 0; n < translationsToRead; n++)
            {
                var language = (ushort)Marshal.ReadInt16(translations, n * 4);
                var codepage = (ushort)Marshal.ReadInt16(translations, n * 4 + 2);
                string? Field(string key)
                {
                    if (!VerQueryValue(buffer, $@"\StringFileInfo\{language:X4}{codepage:X4}\{key}", out var text, out var length) ||
                        length is <= 1 or > 513 || !Inside(text, length * 2, buffer, size)) return null;
                    var value = Marshal.PtrToStringUni(text, (int)length - 1)?.Trim();
                    return string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl) ? null : value;
                }
                var result = new DesktopExecutableMetadata(Field("ProductName"), Field("FileDescription"), Field("OriginalFilename"));
                if (result.ProductName is not null || result.FileDescription is not null || result.OriginalFilename is not null) return result;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { }
        finally { if (buffer != 0) Marshal.FreeHGlobal(buffer); }
        return null;
    }

    private static bool Inside(nint pointer, uint bytes, nint buffer, uint size) => pointer >= buffer &&
        (ulong)(pointer - buffer) <= size && bytes <= size - (ulong)(pointer - buffer);
    [DllImport("kernel32.dll", EntryPoint = "GetDriveTypeW", CharSet = CharSet.Unicode)] private static extern uint GetDriveType(string root);
    [DllImport("version.dll", EntryPoint = "GetFileVersionInfoSizeW", CharSet = CharSet.Unicode)] private static extern uint GetFileVersionInfoSize(string path, out uint handle);
    [DllImport("version.dll", EntryPoint = "GetFileVersionInfoW", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetFileVersionInfo(string path, uint handle, uint length, nint buffer);
    [DllImport("version.dll", EntryPoint = "VerQueryValueW", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool VerQueryValue(nint buffer, string key, out nint value, out uint length);
}

internal sealed class DesktopExecutableMetadataCache(Func<string, DesktopExecutableMetadata?>? reader = null)
{
    private readonly Func<string, DesktopExecutableMetadata?> read = reader ?? DesktopExecutableMetadataReader.Read;
    private readonly Dictionary<string, DesktopExecutableMetadata?> values = new(StringComparer.OrdinalIgnoreCase);
    internal DesktopExecutableMetadata? Get(string path)
    {
        if (values.TryGetValue(path, out var cached)) return cached;
        if (values.Count >= 128) return null;
        var result = read(path); values.Add(path, result); return result;
    }
}
