namespace Luma.Host.Desktop;

public sealed record DesktopPoint(int X, int Y);

/// <summary>Half-open monitor work rectangle in Shell desktop view coordinates (not WPF DIP).</summary>
public sealed record DesktopArea(string Id, int Left, int Top, int Right, int Bottom,
    int? GridOriginX = null, int? GridOriginY = null);

/// <summary>
/// Kind is app, folder, document, shortcut or unknown. For a shortcut the adapter supplies
/// Target and TargetKind only after reliable read-only resolution; missing metadata is unknown.
/// TargetKind uses app, folder or document. Names alone never repair an unresolved shortcut.
/// </summary>
public sealed record DesktopItem(string Id, string Name, string Kind, string? Target, int X, int Y,
    bool System = false, string? TargetKind = null, DesktopExecutableMetadata? Executable = null,
    DesktopLinkMetadata? Link = null);

/// <summary>Bounded, read-only internet shortcut hints. Never used as Shell identity or launch authorization.</summary>
public sealed record DesktopLinkMetadata(string Scheme, string Host, string Path);

/// <summary>Read-only local executable version resource; never derived from desktop display labels.</summary>
public sealed record DesktopExecutableMetadata(string? ProductName = null, string? FileDescription = null,
    string? OriginalFilename = null);

public sealed record DesktopScene(string Identity, int SpacingX, int SpacingY, int OriginX, int OriginY,
    IReadOnlyList<DesktopArea> Areas, IReadOnlyList<DesktopItem> Items, bool AutoArrange);

/// <summary>A target position in Shell desktop view coordinates.</summary>
public sealed record DesktopPlacement(string Id, int X, int Y);

/// <summary>Grid cell coordinates: view X = the area's effective grid origin + Left * SpacingX, likewise Y.</summary>
public sealed record DesktopRegion(string Category, string AreaId, int Left, int Top, int Columns, int Rows);

public sealed record DesktopPlan(IReadOnlyList<DesktopPlacement> Placements, IReadOnlyList<DesktopRegion> Regions);

public interface IDesktopPlatform : IDisposable
{
    DesktopScene Capture();
    void Position(IReadOnlyList<DesktopPlacement> placements);
    void SetAutoArrange(bool enabled);
    // Adapters that perform preparation must override these overloads and authorize only after
    // preparation, immediately before native mutation. Defaults preserve direct-write adapters.
    void Position(IReadOnlyList<DesktopPlacement> placements,Action beforeCommit) { beforeCommit();Position(placements); }
    void SetAutoArrange(bool enabled,Action beforeCommit) { beforeCommit();SetAutoArrange(enabled); }
}
