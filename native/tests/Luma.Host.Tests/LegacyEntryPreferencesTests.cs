using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Luma.Host.Bridge;
using Xunit;

namespace Luma.Host.Tests;

public class LegacyEntryPreferencesTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abcdefghijklmnopqrstu")]
    [InlineData("a\nb")]
    [InlineData("a\u007fb")]
    public void RejectsInvalidEntryNames(string name) => Assert.NotEmpty(Validate("taskbarEntryName", name));

    [Theory]
    [InlineData("none")]
    [InlineData("logo")]
    [InlineData("simple")]
    [InlineData("custom")]
    public void EntryAppearanceSurvivesSerialization(string mode)
    {
        var state = State("taskbarEntryIcon", mode);
        Assert.Empty(StateValidator.Validate(state));
        Assert.Contains("\"taskbarEntryIcon\":\"" + mode + "\"", JsonSerializer.Serialize(state, ContractsJson.Options));
    }

    [Fact]
    public void RejectsUnknownMode()
    {
        Assert.NotEmpty(Validate("taskbarEntryIcon", "remote"));
    }

    [Theory]
    [InlineData("remote")]
    [InlineData("size")]
    [InlineData("width")]
    [InlineData("height")]
    [InlineData("signature")]
    [InlineData("truncated")]
    [InlineData("zero")]
    [InlineData("missing-iend")]
    [InlineData("after-iend")]
    [InlineData("iend-crc")]
    [InlineData("partial-iend")]
    [InlineData("duplicate-ihdr")]
    [InlineData("oversized-chunk")]
    public void RejectsInvalidCustomImages(string invalid)
    {
        var value = invalid switch
        {
            "remote" => "https://example.org/icon.png",
            "size" => "data:image/png;base64," + new string('A', 32768),
            "width" => Png(129, 64),
            "height" => Png(64, 129),
            "signature" => "data:image/png;base64,aGVsbG8=",
            _ => CorruptPng(invalid)
        };
        Assert.NotEmpty(Validate("taskbarEntryCustomIcon", value));
    }

    [Fact]
    public void AcceptsSmallPngAndTwentyCharacterName()
    {
        Assert.Empty(Validate("taskbarEntryCustomIcon", Png(64, 64)));
        Assert.Empty(Validate("taskbarEntryCustomIcon", Png(128, 128)));
        Assert.Empty(Validate("taskbarEntryName", "abcdefghijklmnopqrst"));
    }

    private static string CorruptPng(string invalid)
    {
        var bytes = Convert.FromBase64String(Png(64,64)["data:image/png;base64,".Length..]);
        switch (invalid)
        {
            case "zero": Array.Clear(bytes, 16, 4); break;
            case "missing-iend": bytes = bytes[..^12]; break;
            case "partial-iend": bytes = bytes[..^1]; break;
            case "after-iend": bytes = [..bytes, 0]; break;
            case "iend-crc": bytes[^1] ^= 1; break;
            case "duplicate-ihdr": bytes = [..bytes[..^12], ..bytes[8..33], ..bytes[^12..]]; break;
            case "oversized-chunk": Array.Fill(bytes, (byte)255, bytes.Length - 12, 4); break;
            default: bytes = bytes[..33]; break;
        }
        return "data:image/png;base64," + Convert.ToBase64String(bytes);
    }

    private static AppState State(string key, string value)
    {
        var json = JsonSerializer.Serialize(StateValidator.EmptyState(), ContractsJson.Options);
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        node["preferences"]![key] = value;
        return JsonSerializer.Deserialize<AppState>(node.ToJsonString(), ContractsJson.Options)!;
    }
    private static List<string> Validate(string key, string value) => StateValidator.Validate(State(key, value));
    private static string Png(int width, int height)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, new byte[width * height * 4], width * 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new System.IO.MemoryStream(); encoder.Save(stream);
        return "data:image/png;base64," + Convert.ToBase64String(stream.ToArray());
    }
}
