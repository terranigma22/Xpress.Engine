using Xpress.Engine.Copy;

namespace Xpress.Engine.Devices.Tests;

/// <summary>Auto-enganche con un proveedor falso y carpetas temporales: nunca toca discos reales.</summary>
public sealed class DeviceAttacherTests
{
    [Fact]
    public async Task Attaches_a_device_when_it_appears_and_only_once()
    {
        using var dir = new TempDir();
        var provider = new FakeProvider();
        await using var engine = CopyEngine.Create();
        var attacher = new DeviceAttacher<DeviceInfo>(engine, new DefaultAttachPolicy(engine, provider));
        var attached = new List<string>();
        attacher.Attached += (d, _) => attached.Add(d.Root);

        attacher.Scan();
        Assert.Empty(engine.Targets);

        provider.Devices.Add(FakeProvider.Device(dir.Path, DeviceKind.External, label: "DATOS"));
        attacher.Scan();
        attacher.Scan();

        var target = Assert.Single(engine.Targets);
        Assert.Equal([dir.Path], attached);
        Assert.Equal("DATOS", target.Labels["name"]);
        Assert.IsType<SharedRead>(target.Config.Read);
    }

    [Fact]
    public async Task Default_policy_skips_the_system_disk_and_isolates_memories()
    {
        using var system = new TempDir();
        using var memory = new TempDir();
        var provider = new FakeProvider();
        provider.Devices.Add(FakeProvider.Device(system.Path, DeviceKind.Boot, isSystem: true));
        provider.Devices.Add(FakeProvider.Device(memory.Path, DeviceKind.Memory));
        await using var engine = CopyEngine.Create();
        var attacher = new DeviceAttacher<DeviceInfo>(engine, new DefaultAttachPolicy(engine, provider));

        attacher.Scan();

        var target = Assert.Single(engine.Targets);
        Assert.Equal(memory.Path, target.Root);
        Assert.IsType<IsolatedRead>(target.Config.Read);
    }

    [Fact]
    public async Task A_failed_attach_is_retried_only_after_unplugging()
    {
        using var dir = new TempDir();
        await using var engine = CopyEngine.Create();
        var policy = new ScriptedPolicy(engine) { Fail = true };
        policy.Devices.Add(dir.Path);
        var attacher = new DeviceAttacher<string>(engine, policy);
        var failures = 0;
        attacher.AttachFailed += (_, e) => { failures++; Assert.IsType<IOException>(e); };

        attacher.Scan();
        attacher.Scan();
        Assert.Equal(1, failures);
        Assert.Equal(1, policy.Attempts);

        policy.Fail = false;
        attacher.Scan();
        Assert.Empty(engine.Targets); // sigue enchufado: no se reintenta

        policy.Devices.Clear();
        attacher.Scan();
        policy.Devices.Add(dir.Path);
        attacher.Scan();
        Assert.Single(engine.Targets);
    }

    [Fact]
    public async Task Recreates_a_deleted_work_folder_while_the_device_stays_mounted()
    {
        using var dir = new TempDir();
        await using var engine = CopyEngine.Create();
        var policy = new ScriptedPolicy(engine) { Folder = "trabajo" };
        policy.Devices.Add(dir.Path);
        var attacher = new DeviceAttacher<string>(engine, policy);
        var restored = 0;
        attacher.FolderRestored += _ => restored++;

        attacher.Scan();
        var work = Path.Combine(dir.Path, "trabajo");
        Assert.True(Directory.Exists(work));

        Directory.Delete(work);
        attacher.Scan();

        Assert.True(Directory.Exists(work));
        Assert.Equal(1, restored);
        Assert.Single(engine.Targets);
    }

    [Fact]
    public async Task Does_not_recreate_the_folder_of_an_unplugged_device()
    {
        using var dir = new TempDir();
        await using var engine = CopyEngine.Create();
        var policy = new ScriptedPolicy(engine);
        var device = Path.Combine(dir.Path, "volumen");
        Directory.CreateDirectory(device);
        policy.Devices.Add(device);
        var attacher = new DeviceAttacher<string>(engine, policy);
        attacher.Scan();

        // Sigue en la lista (la revisión del sistema aún no se enteró), pero ya no está montado.
        Directory.Delete(device);
        attacher.Scan();

        Assert.False(Directory.Exists(device));
    }

    [Fact]
    public async Task Scanned_reports_every_device_of_the_scan()
    {
        using var a = new TempDir();
        using var b = new TempDir();
        await using var engine = CopyEngine.Create();
        var policy = new ScriptedPolicy(engine) { Attach = false };
        policy.Devices.AddRange([a.Path, b.Path]);
        var attacher = new DeviceAttacher<string>(engine, policy);
        IReadOnlyList<string>? seen = null;
        attacher.Scanned += devices => seen = devices;

        attacher.Scan();

        Assert.Equal([a.Path, b.Path], seen);
        Assert.Empty(engine.Targets);
    }

    [Fact]
    public async Task Start_scans_until_stopped_and_reports_failures()
    {
        await using var engine = CopyEngine.Create();
        var policy = new ScriptedPolicy(engine) { Throw = true };
        var attacher = new DeviceAttacher<string>(engine, policy);
        var failed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        attacher.ScanFailed += e => failed.TrySetResult(e);
        using var stop = new CancellationTokenSource();

        var loop = attacher.Start(stop.Token, TimeSpan.FromMilliseconds(20));
        var error = await failed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await stop.CancelAsync();
        await loop.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.IsType<InvalidOperationException>(error);
    }

    /// <summary>Dispositivos como rutas; engancha (o falla) según se le pida.</summary>
    private sealed class ScriptedPolicy(ICopyEngine engine) : IAttachPolicy<string>
    {
        public List<string> Devices { get; } = [];
        public bool Fail { get; set; }
        public bool Throw { get; set; }
        public bool Attach { get; set; } = true;
        public string? Folder { get; set; }
        public int Attempts { get; private set; }

        public IReadOnlyList<string> List() => Throw ? throw new InvalidOperationException("revisión rota") : [.. Devices];

        public string RootOf(string device) => device;

        public bool ShouldAttach(string device) => Attach;

        Target IAttachPolicy<string>.Attach(string device)
        {
            Attempts++;
            if (Fail) throw new IOException("no se puede escribir");
            var root = Folder is null ? device : Directory.CreateDirectory(Path.Combine(device, Folder)).FullName;
            return engine.AddTarget(root);
        }
    }
}
