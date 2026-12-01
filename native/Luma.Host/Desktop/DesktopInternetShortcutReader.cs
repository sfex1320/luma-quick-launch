using System.IO;
using System.Text;

namespace Luma.Host.Desktop;

/// <summary>Local classification hints only; does not launch, resolve network locations or modify shortcuts.</summary>
internal static class DesktopInternetShortcutReader
{
    private const int MaxBytes=65536;
    public static DesktopLinkMetadata? Read(string path)
    {
        try
        {
            if(!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\",StringComparison.Ordinal) ||
                !Path.GetExtension(path).Equals(".url",StringComparison.OrdinalIgnoreCase))return null;
            var ancestors=new List<DirectoryInfo>();
            for(var d=new DirectoryInfo(Path.GetDirectoryName(path)!);d is not null;d=d.Parent)ancestors.Add(d);
            // Collect lexical parents first; reject each reparse ancestor before querying descendants.
            foreach(var d in ancestors.AsEnumerable().Reverse())
                if(!d.Exists || (d.Attributes&FileAttributes.ReparsePoint)!=0)return null;
            if((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)return null;
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(stream.Length is <=0 or >MaxBytes)return null;
            var bytes=new byte[MaxBytes+1];var length=0;
            while(length<bytes.Length){var read=stream.Read(bytes,length,bytes.Length-length);if(read==0)break;length+=read;}
            if(length>MaxBytes)return null;
            using var buffer=new MemoryStream(bytes,0,length,false);
            using var reader=new StreamReader(buffer,Encoding.UTF8,true);
            return Parse(reader.ReadToEnd());
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return null;}
    }
    internal static DesktopLinkMetadata? Parse(string text)
    {
        if(text.Length>MaxBytes || text.Contains('\0'))return null;
        bool section=false;string? url=null;
        foreach(var line in text.Split('\n'))
        {
            var trimmed=line.Trim();
            if(trimmed.StartsWith('[')){section=trimmed.Equals("[InternetShortcut]",StringComparison.OrdinalIgnoreCase);continue;}
            if(!section || !trimmed.StartsWith("URL=",StringComparison.OrdinalIgnoreCase))continue;
            if(url is not null)return null;url=trimmed[4..].Trim();
        }
        if(url is null || url.Length>4096 || url.Any(char.IsControl) || !Uri.TryCreate(url,UriKind.Absolute,out var uri) ||
            uri.Scheme is not ("https" or "http" or "steam") || uri.UserInfo.Length!=0 || uri.Host.Length>512 || uri.AbsolutePath.Length>2048)return null;
        return new(uri.Scheme,uri.IdnHost.ToLowerInvariant(),uri.AbsolutePath);
    }
}
