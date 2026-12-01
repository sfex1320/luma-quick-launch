using Luma.Host.Desktop;
using System.IO;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Luma.Host.Tests;

public sealed class DesktopCatalogTests
{
    [Fact]
    public void GenericInstallerUsesExactProductLabelAsClassificationHint()
        => Assert.Equal("design", DesktopClassifier.Classify(new("corel", "CorelDRAW Graphics Suite 2022.lnk", "shortcut", @"C:\InstallShield\setup.exe", 0, 0, TargetKind: "app")));

    [Theory]
    [InlineData("CorelDRAW 2022", "vector-design")]
    [InlineData("Corel PHOTO-PAINT 2022", "image-editing")]
    [InlineData("Corel CAPTURE 2022", "screenshots")]
    public void InstallShieldAdvertisedShortcutResourceUsesExactProductHint(string label, string purpose)
    {
        var item = new DesktopItem("advertised", label, "shortcut",
            @"C:\WINDOWS\Installer\{28EFC694-E166-4111-A973-88C0379597CB}\NewShortcut9_2FE231FBDD474E69A2B94A03D8E98B40.exe", 0, 0,
            TargetKind:"app", Executable:new("InstallShield","InstallShield","_IsIcoRes.exe"));
        var result = DesktopClassifier.Describe(item);
        Assert.Equal(purpose,result.PurposeId); Assert.Equal("name-hint",result.RecognitionSource);
        Assert.NotNull(result.SoftwareId);
    }

    [Fact]
    public void InstallerProductLabelWithoutItsKnownOriginalResourceCannotBorrowName()
        => Assert.Equal("unknown-apps",DesktopClassifier.Describe(new("unknown","VS Code","app",@"C:\Apps\unknown.exe",0,0,
            Executable:new("InstallShield", "InstallShield", "unknown.exe"))).PurposeId);

    [Fact]
    public void SteamGameWebEntryWorksInLegacyManualClassification()
        => Assert.Equal("games",DesktopClassifier.Classify(new("steam","Palworld","web",@"C:\Desktop\Palworld.url",0,0,
            Link:new("steam","rungameid","/1623730"))));

    [Fact]
    public void UnresolvedProductShortcutUsesNameWithoutRepairingTarget()
    {
        var item = new DesktopItem("ai", "ChatGPT.lnk", "shortcut", null, 0, 0);
        Assert.Equal("ai-assistants", DesktopClassifier.Describe(item).PurposeId);
        Assert.Null(item.Target);
    }

    [Fact]
    public void ReliableUnknownExecutableDoesNotInheritVSCodeLabel()
        => Assert.Equal("apps", DesktopClassifier.Classify(new("unknown", "VS Code", "shortcut", @"C:\Apps\unknown.exe", 0, 0, TargetKind: "app")));

    [Fact]
    public void PhotoshopTutorialDocumentNeverBecomesAnApplication()
        => Assert.Equal("documents", DesktopClassifier.Classify(new("tutorial", "Adobe Photoshop", "document", @"C:\Docs\Photoshop教程.pdf", 0, 0)));

    [Fact]
    public void ConflictingExecutableAndVersionProductsFallBackSafely()
        => Assert.Equal("apps", DesktopClassifier.Classify(new("conflict", "Unrelated", "app", @"C:\Apps\Photoshop.exe", 0, 0, Executable: new("Microsoft Word"))));

    [Theory]
    [InlineData("steam", "rungameid", "/730", "game-play", "steam-protocol")]
    [InlineData("steam", "rungameid", "/not-a-game", "web-links", "unknown-link")]
    [InlineData("steam", "open", "/730", "web-links", "unknown-link")]
    [InlineData("https", "chatgpt.com", "/", "ai-assistants", "web-domain")]
    [InlineData("https", "chatgpt.com.evil.example", "/", "web-links", "unknown-link")]
    [InlineData("https", "unlisted.example", "/Photoshop", "web-links", "unknown-link")]
    [InlineData("https", "docs.google.com", "/", "web-links", "unknown-link")]
    public void ActualWebEntriesMatchExactHostsAndBoundedSteamGames(string scheme, string host, string path, string purpose, string source)
    {
        var result = DesktopClassifier.Describe(new("url", "VS Code", "web", @"C:\Desktop\game.url", 0, 0, Link: new(scheme, host, path)));
        Assert.Equal(purpose, result.PurposeId); Assert.Equal(source, result.RecognitionSource);
    }

    [Fact]
    public void LinkMetadataOnDocumentCannotTurnItIntoWebSoftware()
        => Assert.Equal("documents", DesktopClassifier.Describe(new("doc", "ChatGPT", "document", @"C:\Docs\ChatGPT.pdf", 0, 0,
            Link: new("https", "chatgpt.com", "/"))).PurposeId);

    [Theory]
    [InlineData(".png", "images")]
    [InlineData(".mp4", "videos")]
    [InlineData(".flac", "audio-files")]
    [InlineData(".zip", "archives")]
    [InlineData(".ps1", "scripts")]
    [InlineData(".pdf", "documents")]
    public void DataFilePurposeUsesExtensionRatherThanProductLabel(string extension, string expected)
        => Assert.Equal(expected, DesktopClassifier.Describe(new("data", "Photoshop", "document", @"C:\Docs\tutorial" + extension, 0, 0)).PurposeId);

    // Independent hand-picked industry cases exercise realistic labels/version resources,
    // rather than enumerating the catalog and deriving expectations from its own mapping.
    [Theory]
    [InlineData("TradingView Desktop.lnk", "TradingView", "trading")]
    [InlineData("Salon reception", "Fresha", "beauty-booking")]
    [InlineData("远程教室", "ClassIn", "teaching")]
    [InlineData("计算工具", "MATLAB 2025.2", "science-computing")]
    [InlineData("游戏商城", "Steam Client Bootstrapper", "game-platforms")]
    [InlineData("三维设计", "Blender 5.2.2", "modeling")]
    [InlineData("D5 Render 2026.lnk", null, "rendering")]
    [InlineData("我的助手", "ChatGPT", "ai-assistants")]
    [InlineData("门店工具", "客满满", "beauty-booking")]
    [InlineData("数据库工具", "DBeaver", "database-tools")]
    [InlineData("Photoshop教程", "Photoshop manual converter 2026", "unknown-apps")]
    [InlineData("未收录工具", "Unlisted Quantum Salon Suite", "unknown-apps")]
    public void HeldOutIndustryLabelsAndVersionResourcesHavePrecisePurposes(string label, string? product, string expected)
    {
        var target = product is null ? @"C:\InstallShield\setup.exe" : @"C:\Apps\unknown.exe";
        var result = DesktopClassifier.Describe(new("industry", label, "app", target, 0, 0, Executable: product is null ? null : new(product)));
        Assert.Equal(expected, result.PurposeId);
        if (expected == "unknown-apps") Assert.Null(result.SoftwareId);
        else Assert.NotNull(result.SoftwareId);
    }

    [Theory]
    [InlineData("not a path")]
    [InlineData("https://example.com")]
    [InlineData(@"\\?\C:\Apps\setup.exe")]
    public void InvalidTargetsCannotAcquireProductHint(string target)
        => Assert.Equal("other", DesktopClassifier.Describe(new("bad", "ChatGPT", "shortcut", target, 0, 0, TargetKind: "app")).LegacyCategory);

    [Fact]
    public void LegacyUnresolvedAndManualOverrideRulesStayCompatible()
    {
        var item = new DesktopItem("ai", "ChatGPT", "shortcut", null, 0, 0);
        Assert.Equal("other", DesktopClassifier.Classify(item));
        Assert.Equal("coding", DesktopClassifier.Classify(item, new Dictionary<string,string>{[item.Id]="coding"}));
        Assert.Equal("system", DesktopClassifier.Classify(item with {System=true}, new Dictionary<string,string>{[item.Id]="coding"}));
    }

    [Fact]
    public void EmbeddedCatalogIsBoundedAndHasIndependentIndustryPurposes()
    {
        var catalog = DesktopSoftwareCatalog.Current;
        Assert.InRange(catalog.ProductCount, 500, 800); Assert.InRange(catalog.Bytes, 1, 1024*1024);
        Assert.Equal("beauty-booking", catalog.Describe(catalog.FindName("Fresha")!, "fixture").PurposeId);
        Assert.Equal("trading", catalog.Describe(catalog.FindName("同花顺")!, "fixture").PurposeId);
    }

    [Fact]
    public void AmbiguousKeysAreSuppressedIndependentOfRecordOrder()
    {
        var products = new[] { FixtureProduct("adobe-photoshop","Adobe Photoshop","shared editor","editor.example"), FixtureProduct("microsoft-word","Microsoft Word","shared editor","editor.example") };
        foreach (var order in new[] { products, products.Reverse().ToArray() })
        {
            var catalog = DesktopSoftwareCatalog.Parse(FixtureJson(order));
            Assert.Null(catalog.FindName("shared editor")); Assert.Null(catalog.FindDomain("editor.example"));
            Assert.Equal("adobe-photoshop", catalog.FindName("Adobe Photoshop 2026.lnk")!.Id);
        }
    }

    [Fact]
    public void DuplicateIdsUnknownPurposesInvalidSourcesAndOversizeInputReject()
    {
        var product = FixtureProduct("adobe-photoshop","Adobe Photoshop","Photoshop","photoshop.example");
        Assert.Throws<InvalidDataException>(() => DesktopSoftwareCatalog.Parse(FixtureJson([product,product])));
        Assert.Throws<InvalidDataException>(() => DesktopSoftwareCatalog.Parse(FixtureJson([product with { Purpose="missing" }])));
        Assert.Throws<InvalidDataException>(() => DesktopSoftwareCatalog.Parse(FixtureJson([product with { Purpose=null! }])));
        Assert.Throws<InvalidDataException>(() => DesktopSoftwareCatalog.Parse(FixtureJson([product with { Sources=["javascript:alert(1)"] }])));
        Assert.Throws<InvalidDataException>(() => DesktopSoftwareCatalog.Parse(new byte[1024*1024+1]));
    }

    [Fact]
    public void MissingTargetWithExistingUnknownExecutableMetadataCannotInheritLabel()
        => Assert.Equal("unknown-apps", DesktopClassifier.Describe(new("metadata", "VS Code", "app", null, 0, 0,
            Executable: new("Unlisted tool",null,"unknown.exe"))).PurposeId);

    [Fact]
    public void UnresolvedShortcutWithUnknownExecutableMetadataCannotInheritLabel()
        => Assert.Null(DesktopClassifier.Describe(new("unresolved-metadata", "VS Code", "shortcut", null, 0, 0,
            Executable: new("Unlisted tool",null,"unknown.exe"))).SoftwareId);

    [Theory]
    [InlineData("Docker Desktop.exe", "Docker Desktop Launcher", "Docker Desktop.exe", "containers")]
    [InlineData("DesktopEditors.exe", "ONLYOFFICE Editors", "projicons.exe", "office-suites")]
    [InlineData("Doubao.exe", "Doubao Launcher", "Doubao Launcher.exe", "ai-assistants")]
    [InlineData("Feishu.exe", "Feishu Launcher", "Feishu Launcher.exe", "messaging")]
    [InlineData("DSAssistant.exe", null, null, "network-tools")]
    public void IndependentlyObservedClientResourcesRetainSpecificProductPurpose(string file, string? product, string? original, string purpose)
    {
        var result=DesktopClassifier.Describe(new("observed","Renamed unknown", "app",@"C:\Apps\"+file,0,0,
            Executable: product is null ? null : new(product,null,original)));
        Assert.Equal(purpose,result.PurposeId); Assert.NotNull(result.SoftwareId);
    }

    [Fact]
    public void GenericProjiconsResourceDoesNotGloballyIdentifyOnlyOffice()
        => Assert.Null(DesktopClassifier.Describe(new("generic","ONLYOFFICE", "app",@"C:\Apps\unknown.exe",0,0,
            Executable:new("Unknown suite",null,"projicons.exe"))).SoftwareId);

    [Theory]
    [InlineData("Eagle.exe", "Eagle")]
    [InlineData("unknown.exe", "Origin")]
    public void RealSharedProductNamesDoNotClaimTheWrongVendor(string file, string product)
        => Assert.Null(DesktopClassifier.Describe(new("collision","Asset Library","app",@"C:\Apps\"+file,0,0,
            Executable:new(product))).SoftwareId);

    [Theory]
    [InlineData("Zoho Assist", "remote-access")]
    [InlineData("Zoho Lens", "remote-access")]
    [InlineData("Zoho Analytics", "business-analytics")]
    [InlineData("Zoho Sign", "digital-signatures")]
    [InlineData("Zoho Creator", "app-platforms")]
    [InlineData("Zoho Catalyst", "app-platforms")]
    public void VendorProductDescriptionsSeparateRemoteAccessAnalyticsAndApplicationPlatforms(string product, string purpose)
        => Assert.Equal(purpose, DesktopClassifier.Describe(new("business","Renamed business tool","app",@"C:\Apps\unknown.exe",0,0,
            Executable:new(product))).PurposeId);

    [Theory]
    [InlineData("Visual Studio 2026", "ide", "coding")]
    [InlineData("Visual Studio Code 2026", "code-editors", "coding")]
    [InlineData("Android Studio 2026", "ide", "coding")]
    [InlineData("Microsoft Access 2024", "database-apps", "office")]
    [InlineData("Microsoft Power BI 2026", "business-analytics", "office")]
    [InlineData("Microsoft Excel 2024", "spreadsheets", "office")]
    [InlineData("Datalore", "science-computing", "apps")]
    [InlineData("Google Calendar", "calendar-scheduling", "communication")]
    [InlineData("Microsoft Power Apps", "app-platforms", "coding")]
    [InlineData("AppSheet", "app-platforms", "coding")]
    [InlineData("Microsoft SharePoint", "content-collaboration", "office")]
    [InlineData("Autodesk Flow Production Tracking", "project-management", "office")]
    [InlineData("PowerToys", "system-tools", "utilities")]
    public void IndependentlyDocumentedProductPurposesDoNotBorrowAdjacentSpreadsheetOrEditorGroups(string resource, string purpose, string legacy)
    {
        var result=DesktopClassifier.Describe(new("vendor-purpose","Renamed work tool","app",@"C:\Apps\unknown.exe",0,0,
            Executable:new(resource)));
        Assert.Equal(purpose,result.PurposeId); Assert.Equal(legacy,result.LegacyCategory); Assert.NotNull(result.SoftwareId);
    }

    [Theory]
    [InlineData("Microsoft Word", "desktop|web")]
    [InlineData("Microsoft Editor", "plugin|web")]
    [InlineData("Microsoft Excel", "desktop|web")]
    [InlineData("Microsoft Access", "desktop")]
    [InlineData("Microsoft Power BI", "desktop|web")]
    [InlineData("Microsoft PowerPoint", "desktop|web")]
    [InlineData("Microsoft Sway", "desktop|web")]
    [InlineData("Microsoft OneNote", "desktop|web")]
    [InlineData("Microsoft Loop", "desktop|web")]
    [InlineData("Microsoft Outlook", "desktop|web")]
    [InlineData("Microsoft Exchange", "web")]
    [InlineData("Microsoft Teams", "desktop|web")]
    [InlineData("Microsoft OneDrive", "desktop|web")]
    [InlineData("Microsoft SharePoint", "web")]
    [InlineData("Microsoft Project", "desktop")]
    [InlineData("Microsoft Planner", "plugin|web")]
    [InlineData("Microsoft To Do", "desktop|web")]
    [InlineData("Microsoft Lists", "plugin|web")]
    [InlineData("Microsoft Visio", "desktop|web")]
    [InlineData("Microsoft Whiteboard", "desktop|plugin|web")]
    [InlineData("Microsoft Power Apps", "desktop|plugin|web")]
    [InlineData("Microsoft Power Automate", "desktop|web")]
    [InlineData("Microsoft Forms", "web")]
    [InlineData("Microsoft Bookings", "plugin|web")]
    [InlineData("Datalore", "web")]
    [InlineData("YouTrack", "plugin|web")]
    [InlineData("TeamCity", "web")]
    [InlineData("Qodana", "desktop|plugin|web")]
    [InlineData("Google Drive", "desktop|web")]
    [InlineData("Google Earth", "desktop|web")]
    [InlineData("Microsoft Copilot", "desktop|web")]
    [InlineData("Autodesk Fusion Manage", "web")]
    [InlineData("Autodesk Build", "web")]
    [InlineData("Autodesk BIM Collaborate", "plugin|web")]
    [InlineData("Autodesk Flow Production Tracking", "desktop|plugin|web")]
    [InlineData("Autodesk Vault", "desktop|web")]
    [InlineData("AutoCAD", "desktop|web")]
    public void DocumentedBrowserAndIntegratedServicesDoNotAcquireStandaloneDesktopDefaults(string product, string entries)
    {
        var family=DesktopSoftwareCatalog.Current.FindName(product);
        Assert.NotNull(family);
        Assert.Equal(entries.Split('|').Order(StringComparer.Ordinal),family.EntryTypes.Order(StringComparer.Ordinal));
    }

    private static DesktopCatalogProduct FixtureProduct(string id, string name, string alias, string domain) =>
        new(id,name,"Fixture",[alias],[],[name],[domain],[],["creative"],"image-editing","image-editing",["desktop"],["https://www.adobe.com/products/photoshop.html"]);
    private static byte[] FixtureJson(DesktopCatalogProduct[] products) => JsonSerializer.SerializeToUtf8Bytes(new
        { version="fixture", purposes=new[]{new DesktopCatalogPurpose("image-editing","修图","design","creative")}, products });
}
