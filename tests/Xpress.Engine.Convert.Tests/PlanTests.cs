using Xpress.Engine.Convert.Planning;

namespace Xpress.Engine.Convert.Tests;

/// <summary>Lo que se decide antes de empezar: tamaño, tasa, pistas y cuánto ocupará.</summary>
public sealed class PlanTests
{
    private static readonly VideoTrack _fullHd = new(0, "h264", 1920, 1080, 1920, 25, 5000, IsHdr: false);

    private static AudioTrack Sound(string id, string? language, bool isDefault = false) => new(id, int.Parse(id), "aac", language, null, 2, 48000, 128, isDefault);

    private static SubtitleTrack Text(string id, string? language, bool isForced = false, bool isImage = false) =>
        new(id, int.Parse(id), null, isImage ? "hdmv_pgs_subtitle" : "subrip", language, null, false, isForced, isImage);

    private static MediaFile Media(IReadOnlyList<AudioTrack> audio, params SubtitleTrack[] subtitles) => new("/x/peli.mkv", 1000, 100, _fullHd, audio, subtitles);

    private static ConvertRequest Wanting(SubtitleMode mode, OutputFormat format = OutputFormat.Mp4, string[]? audio = null, string[]? subtitles = null) => new(
        "/x/peli.mkv", "/y/peli.mp4", new ConvertProfile(format, Audio: new AudioProfile(Languages: ["es"]), Subtitles: new SubtitleProfile(mode, ["es"])), audio, subtitles);

    [Theory]
    [InlineData(1280, 720, FrameFitName.Inside, 1280, 720, 1280, 720)]
    [InlineData(720, 576, FrameFitName.Inside, 720, 404, 720, 404)]     // sin deformar, y par
    [InlineData(720, 576, FrameFitName.Bars, 720, 404, 720, 576)]
    [InlineData(720, 576, FrameFitName.Stretch, 720, 576, 720, 576)]
    [InlineData(3840, 2160, FrameFitName.Inside, 1920, 1080, 1920, 1080)]   // no agranda
    public void The_picture_fits_without_being_deformed(int width, int height, FrameFitName fit, int w, int h, int fullW, int fullH) =>
        Assert.Equal(new FrameSize(w, h, fullW, fullH), FrameSize.Of(_fullHd, new VideoProfile(Width: width, Height: height, Fit: (FrameFit)fit)));

    [Fact]
    public void A_dvd_comes_out_with_the_shape_it_is_seen_with() =>
        Assert.Equal((1024, 576), FrameSize.Of(_fullHd with { Width = 720, Height = 576, DisplayWidth = 1024 }, new VideoProfile()) is var size ? (size.Width, size.Height) : default);

    [Fact]
    public void Nobody_asks_for_more_than_what_there_is()
    {
        Assert.Equal(5000, Rates.Kbps(_fullHd, new VideoProfile(Kbps: 9000), VideoCodec.H264));
        Assert.Equal(9000, Rates.Kbps(_fullHd, new VideoProfile(Kbps: 9000, NeverRaise: false), VideoCodec.H264));
        Assert.Equal(8000, Rates.Kbps(_fullHd, new VideoProfile(Kbps: 9000), VideoCodec.Mpeg4));   // para verse igual necesita más
        Assert.Null(Rates.Frames(_fullHd, new VideoProfile(FrameRate: 60), VideoCodec.H264));
        Assert.Equal(24, Rates.Frames(_fullHd, new VideoProfile(FrameRate: 24), VideoCodec.H264));
        Assert.Equal(24000 / 1001.0, Rates.Frames(_fullHd with { FrameRate = 15 }, new VideoProfile(), VideoCodec.Mpeg2));   // el menor que existe en un DVD
    }

    [Fact]
    public void The_sound_goes_in_the_wanted_language()
    {
        var media = Media([Sound("1", "eng", isDefault: true), Sound("2", "lat")]);
        Assert.Equal("2", TrackPicker.Pick(media, Wanting(SubtitleMode.None))!.Audio.Single().Id);
        Assert.Equal("1", TrackPicker.Pick(media, Wanting(SubtitleMode.None, audio: ["1"]))!.Audio.Single().Id);
        Assert.Null(TrackPicker.Pick(media, Wanting(SubtitleMode.None, audio: ["9"])));
    }

    [Fact]
    public void Who_hears_it_in_their_language_only_gets_the_forced_subtitles()
    {
        SubtitleTrack[] subtitles = [Text("3", "eng"), Text("4", "spa"), Text("5", "spa", isForced: true)];
        Assert.Equal("5", TrackPicker.Pick(Media([Sound("1", "spa")], subtitles), Wanting(SubtitleMode.Burn))!.Burned!.Id);
        Assert.Equal("4", TrackPicker.Pick(Media([Sound("1", "eng")], subtitles), Wanting(SubtitleMode.Burn))!.Burned!.Id);
        Assert.Null(TrackPicker.Pick(Media([Sound("1", "spa")], subtitles[..2]), Wanting(SubtitleMode.Burn))!.Burned);
        Assert.Equal("3", TrackPicker.Pick(Media([Sound("1", "spa")], subtitles), Wanting(SubtitleMode.Burn, subtitles: ["3"]))!.Burned!.Id);
        Assert.Null(TrackPicker.Pick(Media([Sound("1", "eng")], subtitles), Wanting(SubtitleMode.Burn, subtitles: []))!.Burned);
    }

    [Fact]
    public void An_mp4_only_keeps_text_subtitles()
    {
        var media = Media([Sound("1", "eng")], Text("3", "eng", isImage: true), Text("4", "spa"));
        Assert.Equal(["4"], TrackPicker.Pick(media, Wanting(SubtitleMode.Keep))!.Kept.Select(one => one.Id));
        Assert.Equal(["4", "3"], TrackPicker.Pick(media, Wanting(SubtitleMode.Keep, OutputFormat.Mkv))!.Kept.Select(one => one.Id));
        Assert.Empty(TrackPicker.Pick(media, Wanting(SubtitleMode.Keep, OutputFormat.Avi))!.Kept);
    }

    [Fact]
    public void Several_tracks_go_in_the_order_they_were_picked()
    {
        var media = Media([Sound("1", "eng", isDefault: true), Sound("2", "spa"), Sound("3", "fra")], Text("4", "eng"), Text("5", "spa"), Text("6", "fra"));
        var kept = TrackPicker.Pick(media, Wanting(SubtitleMode.None, OutputFormat.Mkv, ["3", "1"], ["6", "4"]))!;
        Assert.Equal(["3", "1"], kept.Audio.Select(one => one.Id));
        Assert.Equal(["6", "4"], kept.Kept.Select(one => one.Id));   // elegidos a mano van, aunque el perfil no lleve
        Assert.True(kept.Kept[0].IsDefault);

        var burned = TrackPicker.Pick(media, Wanting(SubtitleMode.Burn, OutputFormat.Mkv, subtitles: ["5", "6"]))!;
        Assert.Equal(("5", "6"), (burned.Burned!.Id, burned.Kept.Single().Id));

        Assert.Empty(TrackPicker.Pick(media, Wanting(SubtitleMode.Keep, OutputFormat.Mkv, [], []))!.Audio);
        Assert.Equal(["3"], TrackPicker.Pick(media, Wanting(SubtitleMode.None, OutputFormat.Mp3, ["3", "1"]))!.Audio.Select(one => one.Id));
    }

    [Fact]
    public void Subtitles_that_do_not_fit_in_the_format_are_said_and_not_dropped()
    {
        var media = Media([Sound("1", "eng")], Text("3", "eng", isImage: true), Text("4", "spa"));
        Assert.Equal(ConvertProblem.SubtitleNotInFormat, Problem(OutputFormat.Mp4, "3"));
        Assert.Equal(ConvertProblem.SubtitleNotInFormat, Problem(OutputFormat.Avi, "4"));
        Assert.Equal(ConvertProblem.SubtitleNotInFormat, Problem(OutputFormat.Srt, "3"));
        Assert.Null(Problem(OutputFormat.Mkv, "3"));
        Assert.Null(Problem(OutputFormat.Mp4, "4"));

        ConvertProblem? Problem(OutputFormat format, string subtitle) => Feasible.FindProblem(media, Wanting(SubtitleMode.None, format, subtitles: [subtitle]), out _);
    }

    [Fact]
    public void With_a_fixed_rate_the_size_is_known()
    {
        var media = Media([Sound("1", "spa")]);
        var request = Wanting(SubtitleMode.None) with { Profile = new ConvertProfile(Video: new VideoProfile(Kbps: 1840), Audio: new AudioProfile(Kbps: 160)) };
        var estimate = SizeGuess.Of(media, request.Profile, TrackPicker.Pick(media, request)!)!;
        Assert.True(estimate.IsExact);
        Assert.InRange(estimate.Bytes, 25_000_000, 25_500_000);   // 2.000 kbps durante 100 s
        Assert.False(SizeGuess.Of(media, new ConvertProfile(), TrackPicker.Pick(media, request)!)!.IsExact);
    }

    [Theory]
    [InlineData("h264", "Auto", "Nvidia", true)]
    [InlineData("h264", "Auto", "Apple", false)]   // ahí el procesador lo lee antes
    [InlineData("h264", "Auto", "Off", false)]
    [InlineData("hevc", "Auto", "Apple", true)]
    [InlineData("hevc", "Auto", "Off", true)]      // un AVI lo comprime el procesador, pero leer 4K le cuesta
    [InlineData("hevc", "Off", "Off", false)]
    public void The_card_reads_what_costs_the_processor(string codec, string wanted, string encoder, bool isExpected)
    {
        var means = Means.Of(_fullHd with { Codec = codec }, Enum.Parse<Acceleration>(wanted), Enum.Parse<Acceleration>(encoder));
        Assert.Equal(isExpected, means.ReadsWithCard);
        var command = CommandBuilder.Convert(Media([]), new ConvertProfile(), new PickedTracks([], null, []), PreparedFiles.None, means, "/y/peli.mp4").ToList();
        var at = command.IndexOf("-hwaccel");
        Assert.Equal(isExpected, at >= 0 && at < command.IndexOf("-i"));
    }

    [Theory]
    [InlineData("H264", "Off", "veryfast")]
    [InlineData("Hevc", "Off", "superfast")]
    [InlineData("H264", "Nvidia", "p3")]
    [InlineData("H264", "Intel", "veryfast")]
    [InlineData("H264", "Amd", "speed")]
    public void Without_saying_anything_it_goes_fast(string codec, string encoder, string expected) =>
        Assert.Contains(expected, VideoArguments.Of(_fullHd, new ConvertProfile(Video: new VideoProfile(Enum.Parse<VideoCodec>(codec))), Enum.Parse<Acceleration>(encoder)));

    [Theory]
    [InlineData("Mpeg1", 1150, "2300k")]
    [InlineData("Mpeg2", 2500, "1835k")]   // más no cabe en un reproductor de DVD
    public void A_disc_is_read_without_stumbling(string codec, int kbps, string buffer)
    {
        var video = new VideoProfile(Enum.Parse<VideoCodec>(codec), Kbps: kbps);
        var arguments = string.Join(' ', VideoArguments.Of(_fullHd, new ConvertProfile(OutputFormat.Mpg, video), Acceleration.Off));
        Assert.Contains($"-minrate {kbps}k -maxrate {kbps}k -bufsize {buffer} -g 15", arguments, StringComparison.Ordinal);
        Assert.Contains("-trellis 2", arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void Colours_are_fixed_with_the_picture_already_small()
    {
        var filter = VideoFilters.Build(_fullHd with { IsHdr = true }, new ConvertProfile(Video: new VideoProfile(Width: 1280)), null, null, null);
        Assert.InRange(filter.IndexOf("scale=1280:720", StringComparison.Ordinal), 0, filter.IndexOf("tonemap", StringComparison.Ordinal));
    }

    [Fact]
    public void Each_format_takes_its_own()
    {
        Assert.True(FormatRules.Admits(new ConvertProfile(OutputFormat.Mpg)));
        Assert.False(FormatRules.Admits(new ConvertProfile(OutputFormat.Mpg, new VideoProfile(VideoCodec.H264))));
        Assert.False(FormatRules.Admits(new ConvertProfile(OutputFormat.Avi, Audio: new AudioProfile(AudioCodec.Aac))));
        Assert.All(Enum.GetValues<OutputFormat>(), format => Assert.True(FormatRules.Admits(new ConvertProfile(format))));
        Assert.Null(ProfileCheck.BadField(new ConvertProfile(Watermark: new Watermark("/a.png"), Subtitles: new SubtitleProfile(SubtitleMode.Burn, Style: new SubtitleStyle()))));
        Assert.Equal("subtitles.style.color", ProfileCheck.BadField(new ConvertProfile(Subtitles: new SubtitleProfile(Style: new SubtitleStyle(Color: "red':x")))));
        Assert.Equal("subtitles.style.background", ProfileCheck.BadField(new ConvertProfile(Subtitles: new SubtitleProfile(Style: new SubtitleStyle(Background: "black")))));
    }

    [Theory]
    [InlineData("Fast", false)]
    [InlineData("Balanced", true)]
    [InlineData("Best", true)]
    public void An_avi_spends_its_bits_on_the_picture(string effort, bool isRefined)
    {
        var profile = new ConvertProfile(OutputFormat.Avi, new VideoProfile(Kbps: 1200, Effort: Enum.Parse<Effort>(effort)));
        var arguments = string.Join(' ', VideoArguments.Of(_fullHd, profile, Acceleration.Off));
        Assert.Contains("-g 250", arguments, StringComparison.Ordinal);
        Assert.Equal(isRefined, arguments.Contains("-trellis 2", StringComparison.Ordinal));
    }
}

/// <summary>Los de <see cref="FrameFit"/>, para poder ponerlos en una prueba pública.</summary>
public enum FrameFitName { Inside, Bars, Stretch }
