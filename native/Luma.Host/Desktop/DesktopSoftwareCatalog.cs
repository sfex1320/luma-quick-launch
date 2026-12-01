using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Luma.Host.Desktop;

public sealed record DesktopClassification(string? SoftwareId, string PurposeId, string PurposeName,
    string? IndustryId, string RecognitionSource, string LegacyCategory);

public sealed record DesktopCatalogPurpose(string Id, string Name, string Legacy, string? Industry);
public sealed record DesktopCatalogProduct(string Id, string Name, string Vendor, string[] Aliases,
    string[] Exes, string[] Metadata, string[] Domains, string[] Protocols, string[] Industries,
    string Purpose, string Subpurpose, string[] EntryTypes, string[] Sources);

/// <summary>Small offline hint catalog. Its data never participates in Shell identity or launch authorization.</summary>
public sealed class DesktopSoftwareCatalog
{
    private const int MaximumBytes = 1024 * 1024;
    private static readonly Lazy<DesktopSoftwareCatalog> Instance = new(LoadEmbedded);
    public static DesktopSoftwareCatalog Current => Instance.Value;
    public string Version { get; }
    public int Bytes { get; }
    public int ProductCount => products.Count;
    public IReadOnlyList<DesktopCatalogProduct> Products => products.AsReadOnly();
    private readonly List<DesktopCatalogProduct> products;
    private readonly Dictionary<string, DesktopCatalogPurpose> purposes;
    private readonly Dictionary<string, DesktopCatalogProduct?> names = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DesktopCatalogProduct?> exes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DesktopCatalogProduct?> metadata = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DesktopCatalogProduct?> domains = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DesktopCatalogProduct?> protocols = new(StringComparer.OrdinalIgnoreCase);

    private DesktopSoftwareCatalog(CatalogDocument document, int bytes)
    {
        if (document.Version is null || !ValidText(document.Version, 64) || document.Purposes is null || document.Products is null ||
            document.Purposes.Length is < 1 or > 512 || document.Products.Length is < 1 or > 800)
            throw new InvalidDataException("软件库结构超出限制。");
        Version = document.Version; Bytes = bytes;
        purposes = new(StringComparer.Ordinal);
        foreach (var p in document.Purposes)
            if (p is null || !ValidId(p.Id) || !ValidText(p.Name, 128) ||
                !DesktopClassifier.Categories.Contains(p.Legacy, StringComparer.Ordinal) ||
                (p.Industry is not null && !ValidId(p.Industry)) || !purposes.TryAdd(p.Id, p))
                throw new InvalidDataException("软件库用途无效或重复。");
        products = [];
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in document.Products)
        {
            if (p is null || !ValidId(p.Id) || !ids.Add(p.Id) || !ValidText(p.Name, 128) || !ValidText(p.Vendor, 128) ||
                !ValidId(p.Purpose) || !purposes.ContainsKey(p.Purpose) || !ValidId(p.Subpurpose) || p.Subpurpose != p.Purpose ||
                !ValidArray(p.Aliases, 24, s => ValidText(s, 128)) || !ValidArray(p.Exes, 16, ValidExe) ||
                !ValidArray(p.Metadata, 24, s => ValidText(s, 128)) || !ValidArray(p.Domains, 16, ValidDomain) ||
                !ValidArray(p.Protocols, 8, ValidId) || !ValidArray(p.Industries, 16, ValidId) || p.Industries.Length == 0 ||
                !ValidArray(p.EntryTypes, 4, s => s is "desktop" or "web" or "plugin" or "mobile") || p.EntryTypes.Length == 0 ||
                !ValidArray(p.Sources, 8, ValidSource) || p.Sources.Length == 0)
                throw new InvalidDataException("软件库产品无效或重复。");
            products.Add(p);
            Add(names, Normalize(p.Name), p);
            foreach (var s in p.Aliases) Add(names, Normalize(s), p);
            foreach (var s in p.Exes) Add(exes, s, p);
            foreach (var s in p.Metadata.Append(p.Name)) Add(metadata, Normalize(s), p);
            foreach (var s in p.Domains) Add(domains, s, p);
            foreach (var s in p.Protocols) Add(protocols, s, p);
        }
    }

    public static DesktopSoftwareCatalog Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 1 or > MaximumBytes) throw new InvalidDataException("软件库大小超出限制。");
        try
        {
            var document = JsonSerializer.Deserialize<CatalogDocument>(bytes, new JsonSerializerOptions
            { PropertyNameCaseInsensitive = true, MaxDepth = 16, UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow });
            return new(document ?? throw new InvalidDataException("软件库为空。"), bytes.Length);
        }
        catch (JsonException e) { throw new InvalidDataException("软件库JSON无效。", e); }
    }

    private static DesktopSoftwareCatalog LoadEmbedded()
    {
        using var stream = typeof(DesktopSoftwareCatalog).Assembly.GetManifestResourceStream("Luma.Host.Desktop.SoftwareCatalog.json")
            ?? throw new InvalidDataException("缺少嵌入软件库。");
        if (stream.Length is < 1 or > MaximumBytes) throw new InvalidDataException("软件库大小超出限制。");
        var bytes = new byte[(int)stream.Length]; stream.ReadExactly(bytes);
        return Parse(bytes);
    }

    public DesktopCatalogProduct? FindName(string? value) => Find(names, Normalize(value));
    public DesktopCatalogProduct? FindExecutable(string? value) => Find(exes, value);
    public DesktopCatalogProduct? FindMetadata(string? value) => Find(metadata, Normalize(value));
    public DesktopCatalogProduct? FindDomain(string? value) => Find(domains, value);
    public DesktopCatalogProduct? FindProtocol(string? value) => Find(protocols, value);
    public DesktopClassification Describe(DesktopCatalogProduct product, string source)
    {
        var p = purposes[product.Purpose];
        return new(product.Id, p.Id, p.Name, product.Industries[0], source, p.Legacy);
    }

    public static string? Normalize(string? value)
    {
        if (value is null || !ValidText(value, 512)) return null;
        var result = value.Trim();
        if (result.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) result = result[..^4].TrimEnd();
        // Only conventional numeric suffixes disappear. "Photoshop tutorial" remains an exact unknown name.
        var match = Regex.Match(result, @"^(.*?)(?: (?:CC|Professional|Community|Enterprise|Pro))? [vV]?\d+(?:\.\d+){0,4}(?: \(64[- ]bit\)| x64| 64 bit)?$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
        return match.Success ? match.Groups[1].Value : result;
    }

    private static DesktopCatalogProduct? Find(Dictionary<string, DesktopCatalogProduct?> index, string? value) =>
        value is not null && ValidText(value, 512) && index.TryGetValue(value.Trim(), out var p) ? p : null;
    private static void Add(Dictionary<string, DesktopCatalogProduct?> index, string? key, DesktopCatalogProduct value)
    {
        if (key is null) throw new InvalidDataException("软件库索引无效。");
        if (index.TryGetValue(key, out var old)) { if (old?.Id != value.Id) index[key] = null; }
        else index.Add(key, value);
    }
    private static bool ValidText(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max && !value.Any(char.IsControl);
    private static bool ValidId(string? value) => value is { Length: >= 1 and <= 64 } && value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');
    private static bool ValidArray(string[]? values, int max, Func<string, bool> valid) => values is not null && values.Length <= max && values.All(valid);
    private static bool ValidExe(string value) => ValidText(value, 128) && value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && value.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) < 0;
    private static bool ValidDomain(string value) => ValidText(value, 253) && Uri.CheckHostName(value) == UriHostNameType.Dns && !value.Contains('/') && value.Contains('.');
    private static bool ValidSource(string value) => ValidText(value, 1024) && Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" && string.IsNullOrEmpty(uri.UserInfo) && uri.Host.Length > 0;
    private sealed record CatalogDocument(string? Version, DesktopCatalogPurpose[]? Purposes, DesktopCatalogProduct[]? Products);
}
