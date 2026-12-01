using Luma.Host.Desktop;
using Xunit;
namespace Luma.Host.Tests;
public sealed class DesktopIndustryIntegrationTests
{
    [Fact]
    public void AutomaticPurposeGroupsCanExceedManualTwelveWithoutDuplicatingIcons()
    {
        string[] names=["Adobe Photoshop 2026.lnk","Adobe Illustrator 2026.lnk","Adobe InDesign 2024.lnk","Microsoft Word","Microsoft Excel","Microsoft PowerPoint",
            "Microsoft Outlook","Microsoft Teams","Visual Studio Code","PyCharm","GitHub Desktop","Docker Desktop","MetaTrader 5","ClassIn","MATLAB","Blender","D5 Render","ChatGPT","Steam","7-Zip"];
        var items=names.Select((name,n)=>new DesktopItem(n.ToString(),name,"app",null,0,0)).Append(new DesktopItem("system","Recycle Bin","system",null,0,0,true)).ToArray();
        var automatic=DesktopAdaptiveGrouping.Assign(items,automatic:true);
        Assert.True(automatic.Groups.Count>12,string.Join(",",automatic.Groups.Select(g=>g.Name)));
        Assert.Equal(names.Length,automatic.Assignments.Count);Assert.Equal(names.Length,automatic.Groups.Sum(g=>g.Count));
        Assert.DoesNotContain("system",automatic.Assignments.Keys);Assert.All(automatic.Groups,g=>Assert.True(g.Count>0));
        Assert.Equal(6,DesktopAdaptiveGrouping.Assign(items).Groups.Count);
        Assert.Equal(12,DesktopAdaptiveGrouping.Assign(items,12).Groups.Count);
    }
    [Fact]
    public void OldStoredOptionsDefaultToFixedNoCrossAndKeepSchemaOne()
    {
        var dir=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"luma-tests",Guid.NewGuid().ToString("N"));System.IO.Directory.CreateDirectory(dir);
        System.IO.File.WriteAllText(System.IO.Path.Combine(dir,"desktop-organizer.json"),"""{"Version":1,"Revision":3,"Overrides":{},"Undo":null,"LastResult":null,"CategoryCount":12}""");
        var store=new DesktopLayoutStore(dir);var state=store.Read();
        Assert.Equal("fixed",state.SelectionMode);Assert.False(state.AllowCrossScreen);Assert.Equal(12,state.CategoryCount);Assert.Equal(1,state.Version);
        store.Write(state with{SelectionMode="automatic",AllowCrossScreen=true});
        Assert.Equal(1,store.Read().Version);Assert.Equal(3,store.Read().Revision);
    }
    [Fact]
    public void InvalidStoredModeIsRejectedWithoutRewritingUserData()
    {
        var dir=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"luma-tests",Guid.NewGuid().ToString("N"));System.IO.Directory.CreateDirectory(dir);
        var path=System.IO.Path.Combine(dir,"desktop-organizer.json");var bytes=System.Text.Encoding.UTF8.GetBytes("""{"Version":1,"Revision":3,"Overrides":{},"Undo":null,"LastResult":null,"CategoryCount":6,"SelectionMode":"random"}""");
        System.IO.File.WriteAllBytes(path,bytes);Assert.Throws<System.IO.InvalidDataException>(()=>new DesktopLayoutStore(dir).Read());Assert.Equal(bytes,System.IO.File.ReadAllBytes(path));
    }
    [Theory]
    [InlineData("[InternetShortcut]\nURL=https://chatgpt.com/", "https", "chatgpt.com", "/")]
    [InlineData("[InternetShortcut]\r\nURL=steam://rungameid/1623730", "steam", "rungameid", "/1623730")]
    public void InternetShortcutReadsActualBoundedDestination(string text,string scheme,string host,string path)
        => Assert.Equal(new DesktopLinkMetadata(scheme,host,path),DesktopInternetShortcutReader.Parse(text));
    [Theory]
    [InlineData("URL=https://chatgpt.com/")]
    [InlineData("[InternetShortcut]\nURL=file:///C:/private.txt")]
    [InlineData("[InternetShortcut]\nURL=https://user:password@example.org/")]
    [InlineData("[InternetShortcut]\nURL=https://example.org/\nURL=https://chatgpt.com/")]
    [InlineData("[InternetShortcut]\nURL=javascript:alert(1)")]
    public void UnsafeAmbiguousOrWrongSectionHintsStayUnknown(string text)=>Assert.Null(DesktopInternetShortcutReader.Parse(text));
    [Fact]
    public void LocalReaderRejectsOversizedFileAndKeepsOriginalBytes()
    {
        var dir=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"luma-tests",Guid.NewGuid().ToString("N"));System.IO.Directory.CreateDirectory(dir);
        var path=System.IO.Path.Combine(dir,"large.url");var bytes=System.Text.Encoding.UTF8.GetBytes("[InternetShortcut]\nURL=https://chatgpt.com/\n"+new string('a',65536));
        System.IO.File.WriteAllBytes(path,bytes);Assert.Null(DesktopInternetShortcutReader.Read(path));Assert.Equal(bytes,System.IO.File.ReadAllBytes(path));
    }
    [Fact]
    public void LinkHintsDoNotInvalidateShellIdentityOrOldSnapshots()
    {
        var old=new DesktopItem("a","site.url","web",@"C:\Desktop\site.url",100,100);
        var fresh=old with{Link=new("https","example.org","/")};
        Assert.True(DesktopSceneChecks.ItemIdentity(old,fresh));
        var scene=new DesktopScene("fixture",100,100,0,0,[new("screen",0,0,1000,1000)],[old],false);
        Assert.True(DesktopSceneChecks.Same(scene,scene with{Items=[fresh]}));
    }
}
