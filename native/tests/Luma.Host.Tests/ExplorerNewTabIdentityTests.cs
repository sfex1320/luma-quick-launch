using Luma.Host.Services;
using Xunit;

namespace Luma.Host.Tests;

public class ExplorerNewTabIdentityTests
{
    [Fact]
    public void NewSelectedHostCanNavigateBeforeItsHomeFolderViewExists()
    {
        // Folder view registration is deliberately absent. A new tab's own
        // browser HWND and live selection provide the navigation boundary.
        Assert.Equal((nint)12,WindowsExplorerOpenPlatform.ResolveNewTabHost(
            new HashSet<nint>{11},[(11,false),(12,true)],true));
    }

    [Fact]
    public void ExistingTabOrUnselectedNewTabMustNeverBeNavigated()
    {
        Assert.Equal((nint)0,WindowsExplorerOpenPlatform.ResolveNewTabHost(
            new HashSet<nint>{11},[(11,true)],true));
        Assert.Equal((nint)0,WindowsExplorerOpenPlatform.ResolveNewTabHost(
            new HashSet<nint>{11},[(11,false),(12,true)],false));
        Assert.Equal((nint)0,WindowsExplorerOpenPlatform.ResolveNewTabHost(
            new HashSet<nint>{11},[(11,true),(12,false)],true));
    }

    [Fact]
    public void ConcurrentNewTabsAreAmbiguousEvenIfOnlyOneIsActive()
    {
        Assert.Equal((nint)0,WindowsExplorerOpenPlatform.ResolveNewTabHost(
            new HashSet<nint>{11},[(11,false),(12,true),(13,false)],true));
    }
    [Fact]
    public void ConflictingActiveHostsOrConflictingRowsMustFailClosed()
    {
        Assert.Equal((nint)0,WindowsExplorerOpenPlatform.ResolveNewTabHost(
            new HashSet<nint>{11},[(11,true),(12,true)],true));
        Assert.Equal((nint)0,WindowsExplorerOpenPlatform.ResolveNewTabHost(
            new HashSet<nint>{11},[(11,false),(12,true),(12,false)],true));
        Assert.Equal((nint)0,WindowsExplorerOpenPlatform.ResolveNewTabHost(
            new HashSet<nint>(),[(12,true)],true));
    }
    [Fact]
    public void PartialPostCreationSnapshotMustNotTurnAnOldHostIntoANewTab()
    {
        Assert.Equal((nint)0,WindowsExplorerOpenPlatform.ResolveNewTabHost(
            new HashSet<nint>{11,12},[(11,false),(13,true)],true));
    }

    [Fact]
    public void DuplicateAutomationRowsDoNotCreateAnExtraHostAndZeroHandlesFailClosed()
    {
        Assert.Equal((nint)12,WindowsExplorerOpenPlatform.ResolveNewTabHost(
            new HashSet<nint>{11},[(11,false),(12,true),(12,true),(0,true)],true));
        Assert.Equal((nint)0,WindowsExplorerOpenPlatform.ResolveNewTabHost(
            new HashSet<nint>{11},[(11,false),(0,true)],true));
    }
    [Theory]
    [InlineData(null,false)]
    [InlineData("",false)]
    [InlineData("主文件夹",false)]
    [InlineData("shell:::home",false)]
    [InlineData(@"C:\别的目录",false)]
    [InlineData(@"c:\目标 B\",true)]
    [InlineData("C:\\目标 B\0",false)]
    public void VerificationRequiresAFullyQualifiedLoadedFolder(string? loaded,bool expected)
    {
        Assert.Equal(expected,WindowsExplorerOpenPlatform.LoadedFolderMatches(loaded,@"C:\目标 B"));
    }
}
