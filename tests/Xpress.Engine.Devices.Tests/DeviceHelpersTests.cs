using Xpress.Engine.Copy;

namespace Xpress.Engine.Devices.Tests;

public sealed class DeviceHelpersTests
{
    [Fact]
    public void Watcher_reports_connections_and_disconnections()
    {
        var provider = new FakeProvider();
        using var watcher = new DeviceWatcher(provider);
        var connected = new List<string>();
        var disconnected = new List<string>();
        watcher.Connected += d => connected.Add(d.Root);
        watcher.Disconnected += d => disconnected.Add(d.Root);

        provider.Devices.Add(FakeProvider.Device("/Volumes/A", DeviceKind.External));
        watcher.Check();
        watcher.Check();
        provider.Devices.Clear();
        watcher.Check();

        Assert.Equal(["/Volumes/A"], connected);
        Assert.Equal(["/Volumes/A"], disconnected);
        Assert.Empty(watcher.Present);
    }

    [Fact]
    public void IsUnder_accepts_the_root_and_what_is_inside_only()
    {
        var root = Path.Combine(Path.GetTempPath(), "vol");
        Assert.True(DevicePaths.IsUnder(root, root));
        Assert.True(DevicePaths.IsUnder(Path.Combine(root, "a", "b"), root));
        Assert.False(DevicePaths.IsUnder(root + "2", root));
        Assert.False(DevicePaths.IsUnder(Path.GetTempPath(), root));
    }

    [Fact]
    public async Task TargetsIn_finds_targets_inside_a_device()
    {
        using var dir = new TempDir();
        var inner = Directory.CreateDirectory(Path.Combine(dir.Path, "dentro")).FullName;
        var sibling = Directory.CreateDirectory(dir.Path + "-otro").FullName;
        try
        {
            await using var engine = CopyEngine.Create();
            var a = engine.AddTarget(inner);
            engine.AddTarget(sibling);

            Assert.Equal([a], DevicePaths.TargetsIn(engine.Targets, dir.Path));
        }
        finally
        {
            Directory.Delete(sibling, recursive: true);
        }
    }

    [Theory]
    [InlineData("msdos", "FAT32")]
    [InlineData("vfat", "FAT32")]
    [InlineData("exfat", "exFAT")]
    [InlineData("ntfs3", "NTFS")]
    [InlineData("apfs", "APFS")]
    [InlineData("smbfs", "SMB")]
    [InlineData("zfs", "zfs")]
    public void FileSystemName_is_the_same_on_every_system(string raw, string expected) =>
        Assert.Equal(expected, DeviceProvider.FileSystemName(raw));
}
