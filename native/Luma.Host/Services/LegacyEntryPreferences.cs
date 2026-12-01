namespace Luma.Host.Services;

/// <summary>Validation only for inert legacy JSON fields; never creates or configures an entry.</summary>
internal static class LegacyEntryPreferences
{
    internal static bool ValidName(string name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 20 && !name.Any(char.IsControl);
    internal static System.Windows.Media.Imaging.BitmapSource? DecodeIcon(string? value)
    {
        const string prefix = "data:image/png;base64,";
        if (value is null || value.Length > 32768 || !value.StartsWith(prefix, StringComparison.Ordinal)) return null;
        try
        {
            var bytes = Convert.FromBase64String(value[prefix.Length..]);
            if (bytes.Length < 33 || !bytes.AsSpan(0,8).SequenceEqual(new byte[] { 137,80,78,71,13,10,26,10 }) ||
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(8,4)) != 13 ||
                !bytes.AsSpan(12,4).SequenceEqual("IHDR"u8)) return null;
            var width = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16,4));
            var height = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20,4));
            if (width is < 1 or > 128 || height is < 1 or > 128) return null;
            if (!CompletePng(bytes)) return null;
            using var stream = new System.IO.MemoryStream(bytes, false);
            var frame = System.Windows.Media.Imaging.BitmapFrame.Create(stream,
                System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            if (frame.PixelWidth != width || frame.PixelHeight != height) return null;
            frame.Freeze(); return frame;
        }
        catch (Exception ex) when (ex is FormatException or System.IO.IOException or NotSupportedException or ArgumentException or System.Runtime.InteropServices.COMException)
        { return null; }
    }

    // WIC/WPF can render truncated streams (including missing IEND). Validate the bounded
    // container and CRCs before decoding, rather than relying on decoder tolerance.
    private static bool CompletePng(ReadOnlySpan<byte> bytes)
    {
        var offset = 8; var dataSeen = false; var dataEnded = false; var paletteSeen = false;
        while (offset <= bytes.Length - 12)
        {
            var length = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(offset,4));
            if (length > bytes.Length - offset - 12) return false;
            var size = (int)length;
            var type = bytes.Slice(offset + 4,4);
            foreach (var value in type)
                if (!(value is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z')) return false;
            if ((type[2] & 32) != 0) return false;
            uint crc = uint.MaxValue;
            foreach (var value in bytes.Slice(offset + 4,size + 4))
            {
                crc ^= value;
                for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
            }
            if (~crc != System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(offset + 8 + size,4))) return false;
            var end = offset + size + 12;
            if (type.SequenceEqual("IHDR"u8))
            { if (offset != 8 || size != 13) return false; }
            else if (type.SequenceEqual("IDAT"u8))
            { if (dataEnded) return false; dataSeen = true; }
            else
            {
                if (type.SequenceEqual("IEND"u8)) return size == 0 && dataSeen && end == bytes.Length;
                if (type.SequenceEqual("PLTE"u8))
                { if (paletteSeen || dataSeen || size == 0 || size > 768 || size % 3 != 0) return false; paletteSeen = true; }
                else if ((type[0] & 32) == 0) return false; // Unknown critical chunk.
                if (dataSeen) dataEnded = true;
            }
            offset = end;
        }
        return false;
    }
}
