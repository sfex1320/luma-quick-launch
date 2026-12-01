using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Luma.Host.Services;
using Xunit;

namespace Luma.Host.Tests;

public sealed class ShortcutImportServiceTests
{
    [Fact]
    public async Task ActionImportBindsShortcutToExecutableWithoutKeepingDesktopLink()
    {
        var directory = Path.Combine(Path.GetTempPath(), "luma-action-link-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await Sta(() =>
            {
                var executable = Path.Combine(directory, "Installed App.exe");
                File.WriteAllText(executable, "fixture never executed");
                var link = Path.Combine(directory, "Desktop App.lnk");
                CreateLink(link, executable, "", directory);
                var entry = Assert.Single(new ShortcutImportService().ResolveForAction([link]));
                Assert.Equal("Desktop App", entry.Name);
                Assert.Equal(executable, entry.Path, StringComparer.OrdinalIgnoreCase);
                Assert.Equal("app", entry.Kind);
                File.Delete(link);
                Assert.True(File.Exists(entry.Path));
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData("--unsafe", false)]
    [InlineData("", true)]
    public async Task ActionImportRejectsArgumentBearingAndMissingShortcutTargets(string arguments, bool deleteTarget)
    {
        var directory = Path.Combine(Path.GetTempPath(), "luma-action-link-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await Sta(() =>
            {
                var executable = Path.Combine(directory, "Installed.exe");
                File.WriteAllText(executable, "fixture never executed");
                var link = Path.Combine(directory, "Shortcut.lnk");
                CreateLink(link, executable, arguments, directory);
                if (deleteTarget) File.Delete(executable);
                var error = Assert.Throws<ArgumentException>(() => new ShortcutImportService().ResolveForAction([link]));
                Assert.Contains("EXE", error.Message, StringComparison.OrdinalIgnoreCase);
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task ActionImportRejectsShortcutWhoseWorkingDirectoryCannotBePreserved()
    {
        var directory = Path.Combine(Path.GetTempPath(), "luma-action-link-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var other = Path.Combine(directory, "different-working-dir");
        Directory.CreateDirectory(other);
        try
        {
            await Sta(() =>
            {
                var executable = Path.Combine(directory, "Installed.exe");
                File.WriteAllText(executable, "fixture never executed");
                var link = Path.Combine(directory, "Shortcut.lnk");
                CreateLink(link, executable, "", other);
                Assert.Throws<ArgumentException>(() => new ShortcutImportService().ResolveForAction([link]));
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    private static Task Sta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => { try { action(); completion.SetResult(); } catch (Exception ex) { completion.SetException(ex); } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static void CreateLink(string path, string target, string arguments, string workingDirectory)
    {
        object? shell = null, link = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!);
            link = shell!.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, [path]);
            link!.GetType().InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, [target]);
            link.GetType().InvokeMember("Arguments", BindingFlags.SetProperty, null, link, [arguments]);
            link.GetType().InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, [workingDirectory]);
            link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        }
        finally
        {
            if (link is not null) Marshal.FinalReleaseComObject(link);
            if (shell is not null) Marshal.FinalReleaseComObject(shell);
        }
    }
    [Fact]
    public void ImportsActualFilesAndFoldersWithoutLaunchingAndRejectsInvalidPaths()
    {
        var directory = Path.Combine(Path.GetTempPath(), "luma-import-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var files = new[] { "程序.exe", "链接.lnk", "发布.appref-ms", "说明.txt" }.Select(n => Path.Combine(directory, n)).ToArray();
            foreach (var file in files) File.WriteAllText(file, "");
            var paths = files.Concat(new[] { directory, files[0] }).ToArray();
            var result = new ShortcutImportService().Resolve(paths);
            Assert.Equal(5, result.Count);
            Assert.Equal(new[] { "app", "app", "app", "file", "folder" }, result.Select(r => r.Kind));
            Assert.All(result, r => Assert.True(File.Exists(r.Path) || Directory.Exists(r.Path)));
            foreach (var invalid in new[] { "https://example.com", "cmd /c calc", Path.Combine(directory, "missing") })
                Assert.Throws<ArgumentException>(() => new ShortcutImportService().Resolve(new[] { files[0], invalid }));
            Assert.Throws<ArgumentException>(() => new ShortcutImportService().Resolve(Enumerable.Repeat(directory, 101).ToArray()));
        }
        finally { Directory.Delete(directory, true); }
    }
}
