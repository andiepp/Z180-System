using Xunit.Abstractions;
using Z180.Core.Build;
using Z180.Core.Machine;

namespace Z180.Core.Tests;

/// <summary>A fresh clone builds programs: the toolchain of the repository is found without any setting.</summary>
[Trait("Category", "Toolchain")]
public class ToolchainTests(ITestOutputHelper output)
{
    private static string StudioDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Z180Studio.slnx"))) return d.FullName;
        throw new DirectoryNotFoundException("Z180-Studio");
    }

    private static string TempDir(string name = "")
    {
        string dir = Path.Combine(Path.GetTempPath(), "z180studio-tests", "tc-" + Guid.NewGuid().ToString("N")[..8], name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"Q:\missing\Z180-Toolchain")]   // the preset of 1.2.4 on a PC without that drive
    public void The_toolchain_of_the_repository_is_found(string? configured) =>
        Assert.Equal(Path.Combine(StudioDir(), "toolchain"), ToolchainSettings.FindRoot(configured), ignoreCase: true);

    [Fact]
    public void A_configured_toolchain_is_used_and_the_installed_one_is_the_last_resort()
    {
        string own = TempDir();
        Directory.CreateDirectory(Path.Combine(own, "zmac"));
        File.WriteAllText(Path.Combine(own, "zmac", "zmac.exe"), "");
        Assert.Equal(own, ToolchainSettings.FindRoot(own));
        Assert.Equal(Path.Combine(own, "zmac", "zmac.exe"), new ToolchainSettings(own).ZmacExe);
        Assert.Equal(ToolchainSettings.InstalledRoot, ToolchainSettings.FindRoot(null, Path.GetTempPath()));
        Assert.DoesNotContain(" ", Path.GetFileName(ToolchainSettings.InstalledRoot));
    }

    [Fact]
    public async Task A_missing_toolchain_is_explained()
    {
        string file = Path.Combine(TempDir(), "x.z");
        File.WriteAllText(file, " .org 8000h\n ret\n");
        var none = new ToolchainSettings { ZmacExe = @"Q:\none\zmac.exe", Z88dkRoot = @"Q:\none" };
        var r = await new Builder(none).BuildAsync(new BuildProject(file));
        Assert.False(r.Success);
        Assert.Contains("ToolchainRoot", r.Messages[0].Text);
    }

    /// <summary>A clone or user folder with spaces: z88dk cannot handle them, the 8.3 names help.</summary>
    [Fact]
    public async Task C_builds_with_the_toolchain_in_a_folder_with_spaces()
    {
        string root = TempDir("my tool chain");
        foreach (string f in Directory.GetFiles(Path.Combine(StudioDir(), "toolchain"), "*", SearchOption.AllDirectories))
        {
            string to = Path.Combine(root, Path.GetRelativePath(Path.Combine(StudioDir(), "toolchain"), f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
        string file = Path.Combine(TempDir(), "hello.c");
        File.Copy(Path.Combine(StudioDir(), "examples", "c", "hello", "hello.c"), file);
        var r = await new Builder(new ToolchainSettings(root)).BuildAsync(new BuildProject(file) { System = SystemKind.Sc126 });
        output.WriteLine(r.Log);
        Assert.True(r.Success, string.Join("\n", r.Messages));
        Assert.Equal(2173, r.Size);
        Directory.Delete(Path.GetDirectoryName(root)!, true);
    }
}
