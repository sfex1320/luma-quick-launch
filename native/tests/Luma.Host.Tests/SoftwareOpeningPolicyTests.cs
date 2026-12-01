using Luma.Host.Services;
using Xunit;
namespace Luma.Host.Tests;

public class SoftwareOpeningPolicyTests
{
    private sealed class Desktop(bool safeExecutable) : IWindowReusePlatform
    {
        public int Finds, Activations;
        public List<string> Launched = new();
        public ReuseTarget Identify(string path) => safeExecutable ? new("exe:editor", Executable: @"C:\Editor.exe") : new("shell:lnk-with-arguments");
        public nint Find(ReuseTarget target) { Finds++; return safeExecutable ? 11 : 0; }
        public bool Activate(nint window) { Activations++; return true; }
        public string? Launch(string path) { Launched.Add(path); return null; }
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryNewSoftwareRequestBypassesReuseAndStartupMergePreservingOriginalShellPath(bool safe)
    {
        var os = new Desktop(safe); var service = new WindowReuseService(os);
        var policy = new ShellOpenPolicy(AppRepeat: "new");
        service.OpenDetailed(@"C:\Editor-with-args.lnk", policy);
        service.OpenDetailed(@"C:\Editor-with-args.lnk", policy);
        Assert.Equal(new[] { @"C:\Editor-with-args.lnk", @"C:\Editor-with-args.lnk" }, os.Launched);
        Assert.Equal(0, os.Finds); Assert.Equal(0, os.Activations);
    }
    [Fact]
    public void CancelledNewRequestCannotLaunch()
    {
        var os = new Desktop(true); var service = new WindowReuseService(os);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => service.OpenDetailed(@"C:\Editor.exe", new(AppRepeat: "new"), cancellation.Token));
        Assert.Empty(os.Launched);
    }
}
