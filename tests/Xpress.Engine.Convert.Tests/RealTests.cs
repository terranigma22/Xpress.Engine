using Xpress.Engine.Convert.Tools;
using Xpress.Engine.Copy.Tests;

namespace Xpress.Engine.Convert.Tests;

/// <summary>Con FFmpeg de verdad: lo que sale se abre y se mira.</summary>
public sealed class RealTests : IClassFixture<Samples>, IAsyncDisposable
{
    private readonly Samples _samples;
    private readonly TempDir _dir = new("convert-real");
    private readonly ConvertEngine _engine;

    public RealTests(Samples samples)
    {
        Assert.SkipUnless(Samples.Tools.AreThere, "FFmpeg is not here: set XPRESS_FFMPEG to its folder.");
        _samples = samples;
        _engine = Open(Samples.ToolsFolder);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private ConvertEngine Open(string? tools, TimeSpan? stall = null) =>
        new(new ConvertOptions { Folder = Path.Combine(_dir.Path, Guid.NewGuid().ToString("N")), ToolsFolder = tools, StallTimeout = stall ?? TimeSpan.FromMinutes(2) });

    private string Output(string name) => Path.Combine(_dir.Path, "out", name);

    private static async Task<ConvertJob> EndAsync(ConvertEngine engine, ConvertRequest request)
    {
        var id = Assert.Single(engine.Queue.Add([request])).Id;
        while (true)
        {
            var job = engine.Queue.Jobs.Single(one => one.Id == id);
            if (job.State is JobState.Done or JobState.Failed)
            {
                return job;
            }

            await Task.Delay(20, Cancel);
        }
    }

    private async Task<MediaFile> ConvertAsync(string source, string name, ConvertProfile profile, string[]? audio = null, string[]? subtitles = null)
    {
        var job = await EndAsync(_engine, new ConvertRequest(source, Output(name), profile, audio, subtitles));
        Assert.True(job.State == JobState.Done, $"{job.Problem}: {job.Detail}");
        Assert.Equal([Output(name)], Directory.GetFiles(Path.Combine(_dir.Path, "out")));
        return (await _engine.AnalyzeAsync(new ConvertRequest(Output(name), "", new ConvertProfile()), Cancel)).Media!;
    }

    [Theory]
    [InlineData("mp4", "h264", "aac")]
    [InlineData("mkv", "h264", "aac")]
    [InlineData("avi", "mpeg4", "mp3")]
    [InlineData("mpg", "mpeg2video", "mp2")]
    [InlineData("ts", "h264", "aac")]
    [InlineData("mp3", null, "mp3")]
    public async Task Every_format_comes_out_whole_and_with_its_own(string format, string? video, string sound)
    {
        var wanted = new ConvertProfile(Enum.Parse<OutputFormat>(format, ignoreCase: true), Audio: new AudioProfile(Languages: ["es"]));
        var made = await ConvertAsync(_samples.Rich, "a." + format, wanted);
        Assert.Equal((video, sound), (made.Video?.Codec, Assert.Single(made.Audio).Codec));
        Assert.InRange(made.Seconds!.Value, Samples.Seconds - 0.3, Samples.Seconds + 0.6);
        if (video is not null)
        {
            Assert.Equal((640, 360), (made.Video!.DisplayWidth, made.Video.Height));
        }
    }

    [Theory]
    [InlineData("hevc", "mp4", "hevc")]
    [InlineData("mpeg4", "mp4", "mpeg4")]
    [InlineData("mpeg1", "mpg", "mpeg1video")]
    [InlineData("copy", "mkv", "h264")]
    public async Task The_codec_asked_for_is_the_one_that_comes_out(string codec, string format, string expected)
    {
        var video = new VideoProfile(Enum.Parse<VideoCodec>(codec, ignoreCase: true), Width: 320, Height: 240, Effort: Effort.Fast, Acceleration: Acceleration.Off);
        var made = await ConvertAsync(_samples.Rich, "a." + format, new ConvertProfile(Enum.Parse<OutputFormat>(format, ignoreCase: true), video));
        Assert.Equal((expected, codec == "copy" ? 640 : 320), (made.Video!.Codec, made.Video.Width));
    }

    [Fact]
    public async Task A_vcd_comes_out_as_a_vcd()
    {
        var video = new VideoProfile(VideoCodec.Mpeg1, 352, 240, FrameFit.Bars, Kbps: 1150, FrameRate: 29.97, NeverRaise: false);
        var made = await ConvertAsync(_samples.Rich, "a.mpg", new ConvertProfile(OutputFormat.Mpg, video, new AudioProfile(Kbps: 224, SampleRate: 44100)));
        Assert.Equal(("mpeg1video", 352, 240), (made.Video!.Codec, made.Video.Width, made.Video.Height));
        Assert.Equal(29.97, made.Video.FrameRate, 2);
        Assert.Equal(("mp2", 44100, 2), (Assert.Single(made.Audio).Codec, made.Audio[0].SampleRate, made.Audio[0].Channels));
    }

    [Fact]
    public async Task Fixed_rate_lands_where_it_was_said()
    {
        var profile = new ConvertProfile(Video: new VideoProfile(Kbps: 600, NeverRaise: false, Acceleration: Acceleration.Off), Audio: new AudioProfile(Kbps: 128, Normalize: true, VolumeDb: 2));
        var said = (await _engine.AnalyzeAsync(new ConvertRequest(_samples.Rich, "", profile), Cancel)).Estimate!;
        var made = await ConvertAsync(_samples.Rich, "a.mp4", profile);
        Assert.True(said.IsExact);
        Assert.InRange(made.Length, said.Bytes * 0.7, said.Bytes * 1.3);
    }

    [Fact]
    public async Task Kept_subtitles_go_with_their_language_and_the_advertising_goes_away()
    {
        var made = await ConvertAsync(_samples.Rich, "a.mp4", new ConvertProfile(Audio: new AudioProfile(KeepAll: true), Subtitles: new SubtitleProfile(SubtitleMode.Keep, ["es"])));
        Assert.Equal(["eng", "spa"], made.Audio.Select(one => one.Language!).Order());
        Assert.Equal(["spa", "spa"], made.Subtitles.Select(one => one.Language));
        var tags = await Samples.Tools.RunAsync(new ToolCommand(Tool.Ffprobe, ["-v", "error", "-show_entries", "format_tags=title", Output("a.mp4")]), Cancel);
        Assert.DoesNotContain("publicidad", System.Text.Encoding.UTF8.GetString(tags.Output));
    }

    [Theory]
    [InlineData("mp4")]
    [InlineData("mkv")]
    public async Task The_first_picked_tracks_are_the_main_ones(string format)
    {
        var media = (await _engine.AnalyzeAsync(new ConvertRequest(_samples.Rich, "", new ConvertProfile()), Cancel)).Media!;
        var (sounds, texts) = (media.Audio.Reverse().ToList(), media.Subtitles.Where(one => !one.IsImage).Reverse().ToList());
        Assert.True(sounds.Count > 1 && texts.Count > 1);

        var made = await ConvertAsync(_samples.Rich, "a." + format, new ConvertProfile(Enum.Parse<OutputFormat>(format, ignoreCase: true)), [.. sounds.Select(one => one.Id)], [.. texts.Select(one => one.Id)]);
        Assert.Equal(sounds.Select(one => one.Language), made.Audio.Select(one => one.Language));
        Assert.Equal(texts.Select(one => one.Language), made.Subtitles.Select(one => one.Language));
        Assert.Equal([true, .. sounds.Skip(1).Select(_ => false)], made.Audio.Select(one => one.IsDefault));
    }

    [Fact]
    public async Task Subtitles_beside_the_video_are_burned_and_can_be_taken_out()
    {
        var burn = new ConvertProfile(Subtitles: new SubtitleProfile(SubtitleMode.Burn, ["es"], new SubtitleStyle(Size: 30, Color: "#FFFF00")));
        await ConvertAsync(_samples.Dark, "a.mp4", burn);
        var light = await Samples.LightAsync(Output("a.mp4"), 1);
        Assert.True(light[..(light.Length / 2)].Max() < 40);
        Assert.True(light[(light.Length / 2)..].Max() > 180);

        File.Delete(Output("a.mp4"));
        await ConvertAsync(_samples.Dark, "a.mp4", burn, subtitles: []);
        Assert.True((await Samples.LightAsync(Output("a.mp4"), 1)).Max() < 40);
    }

    [Fact]
    public async Task Burned_subtitles_can_have_a_box_or_a_shadow()
    {
        // Letra negra sobre un vídeo oscuro: lo único claro que puede verse es la caja, y a medias si deja ver.
        var black = new SubtitleStyle(Size: 30, Color: "#000000");
        Assert.True(await BrightestAsync(black) < 40);
        Assert.True(await BrightestAsync(black with { Background = "#FFFFFF" }) > 180);
        var half = await LightAsync(black with { Background = "#FFFFFF", BackgroundOpacity = 50 });
        // Se mira la caja entera, no su punto más claro: en Windows unos pocos sueltos salen más.
        var (medium, bright) = (half.Count(light => light is > 90 and < 170), half.Count(light => light >= 170));
        Assert.True(medium > 1_000 && bright < medium / 10, $"La caja a medias no está a medias: {medium} puntos sí y {bright} de más");

        // La sombra es negra: quita luz alrededor de la letra, y aquí solo se comprueba que FFmpeg la admite.
        Assert.True(await BrightestAsync(new SubtitleStyle(Size: 30, Shadow: 4)) > 180);

        async Task<int> BrightestAsync(SubtitleStyle style) => (await LightAsync(style)).Max();

        async Task<byte[]> LightAsync(SubtitleStyle style)
        {
            await ConvertAsync(_samples.Dark, "a.mp4", new ConvertProfile(Subtitles: new SubtitleProfile(SubtitleMode.Burn, ["es"], style)));
            var light = await Samples.LightAsync(Output("a.mp4"), 1);
            File.Delete(Output("a.mp4"));
            return light;
        }
    }

    [Fact]
    public async Task Subtitles_inside_with_an_odd_name_are_burned_too()
    {
        var made = await ConvertAsync(_samples.Rich, "a, b'; [c].mp4", new ConvertProfile(Subtitles: new SubtitleProfile(SubtitleMode.Burn, ["es"])));
        Assert.Empty(made.Subtitles);
    }

    [Fact]
    public async Task Only_the_subtitles_come_out_in_utf8()
    {
        var job = await EndAsync(_engine, new ConvertRequest(_samples.Dark, Output("a.srt"), new ConvertProfile(OutputFormat.Srt)));
        Assert.True(job.State == JobState.Done, $"{job.Problem}: {job.Detail}");
        Assert.Contains("MAÑANA", await File.ReadAllTextAsync(Output("a.srt"), Cancel));
    }

    [Theory]
    [InlineData("None")]
    [InlineData("Fade")]
    [InlineData("FromLeft")]
    [InlineData("Bounce")]
    public async Task The_watermark_is_where_it_should_and_leaves_on_time(string effect)
    {
        var mark = new Watermark(_samples.Logo, WatermarkPlace.TopLeft, Margin: 0, WidthPercent: 20, Seconds: 2, Effect: Enum.Parse<WatermarkEffect>(effect), EffectSeconds: 0.5);
        await ConvertAsync(_samples.Dark, "a.mp4", new ConvertProfile(Watermark: mark), subtitles: []);
        var (during, after) = (await Samples.LightAsync(Output("a.mp4"), 1), await Samples.LightAsync(Output("a.mp4"), 3));
        Assert.True(during[60 * 640 + 60] > 200);      // dentro del cuadrado de 128
        Assert.True(during[60 * 640 + 300] < 40);      // al lado
        Assert.True(after.Max() < 40);
    }

    [Fact]
    public async Task The_preview_is_a_picture_with_the_mark_and_the_letters()
    {
        var mark = new Watermark(_samples.Logo, Effect: WatermarkEffect.Fade, Seconds: 1);
        var preview = await _engine.PreviewAsync(_samples.Dark, new ConvertProfile(Watermark: mark), null, "Así se ve", Cancel);
        Assert.Equal([0xFF, 0xD8], preview.Image![..2]);
        var file = Path.Combine(_dir.Path, "p.jpg");
        await File.WriteAllBytesAsync(file, preview.Image!, Cancel);
        Assert.True((await Samples.LightAsync(file, null)).Count(point => point > 200) > 5000);
        Assert.Equal(ConvertProblem.NotMedia, (await _engine.PreviewAsync(_dir.File("x.mkv", 2000), new ConvertProfile(), null, null, Cancel)).Problem);
    }

    [Fact]
    public async Task A_cut_original_is_never_given_as_good()
    {
        var job = await EndAsync(_engine, new ConvertRequest(_samples.Broken, Output("a.mp4"), new ConvertProfile()));
        Assert.Equal((JobState.Failed, ConvertProblem.Incomplete), (job.State, job.Problem));
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir.Path, "out")));
    }

    [Fact]
    public async Task A_paused_one_stands_still_and_then_ends_well()
    {
        // Tan lento que da tiempo: cuatro veces más grande, al máximo esfuerzo.
        var slow = new VideoProfile(VideoCodec.Hevc, 2560, 1440, FrameFit.Stretch, Effort: Effort.Best, Acceleration: Acceleration.Off);
        var id = _engine.Queue.Add([new ConvertRequest(_samples.Rich, Output("a.mp4"), new ConvertProfile(Video: slow))])[0].Id!.Value;
        while (_engine.Queue.Jobs[0].Progress == 0)
        {
            await Task.Delay(20, Cancel);
        }

        _engine.Queue.Pause(new HashSet<Guid> { id });
        await Task.Delay(700, Cancel);
        var stopped = _engine.Queue.Jobs[0].Progress;
        await Task.Delay(1500, Cancel);
        Assert.Equal((stopped, JobState.Paused), (_engine.Queue.Jobs[0].Progress, _engine.Queue.Jobs[0].State));
        await _engine.Queue.CancelAsync(new HashSet<Guid> { id });   // también estando parado
        Assert.Equal(JobState.Cancelled, _engine.Queue.Jobs[0].State);
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir.Path, "out")));
    }

    [Fact]
    public async Task One_that_hangs_is_closed_and_said()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses a shell script as FFmpeg.");
        var folder = Directory.CreateDirectory(Path.Combine(_dir.Path, "tools")).FullName;
        var probe = Path.Combine(folder, "ffprobe");
        await File.WriteAllTextAsync(probe, "#!/bin/sh\nexec sleep 600\n", Cancel);
        File.Copy(probe, Path.Combine(folder, "ffmpeg"));
        foreach (var file in Directory.GetFiles(folder))
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        await using var engine = Open(folder, TimeSpan.FromSeconds(2));
        Assert.Equal(ConvertProblem.Stalled, (await EndAsync(engine, new ConvertRequest(_samples.Dark, Output("a.mp4"), new ConvertProfile()))).Problem);
    }

    [Fact]
    public async Task It_says_what_this_computer_has()
    {
        var info = await _engine.LookAtToolsAsync(Cancel);
        Assert.True(info.IsReady);
        Assert.NotNull(info.Version);
        TestContext.Current.SendDiagnosticMessage($"{info.Version}: {string.Join(", ", info.Accelerations)}");
    }

    public async ValueTask DisposeAsync()
    {
        await _engine.DisposeAsync();
        _dir.Dispose();
    }
}
