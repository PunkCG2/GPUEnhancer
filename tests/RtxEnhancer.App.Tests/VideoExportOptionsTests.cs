using RtxEnhancer.App.Logic;
using RtxEnhancer.App.Services;
using RtxEnhancer.App.ViewModels;
using Xunit;

namespace RtxEnhancer.App.Tests;

// The video export choices shared by the queue rows and the Edit tab: codec, quality and audio.
public sealed class VideoExportOptionsTests
{
    private static VideoExportOptions Create(Localizer? localizer = null, bool editable = true,
        List<VideoExportChange>? changes = null)
    {
        var export = new VideoExportOptions(localizer ?? new Localizer(AppLanguage.Es), null, new object(), () => editable);
        if (changes is not null)
        {
            export.Changed += changes.Add;
        }
        return export;
    }

    // A video of this size: H.264 is off above 4096 pixels on a side, and HDR turns it off whatever the size.
    private static void SourceVideo(VideoExportOptions export, int width = 1920, int height = 1080, bool hdr = false) =>
        export.SetSource(isVideo: true, hasAudio: true, width, height, hdr);

    [Fact]
    public void A_disabled_codec_is_refused()
    {
        var export = Create();
        SourceVideo(export, width: 5000, height: 2000);
        var h264 = export.CodecOptions.Single(o => o.Value == CodecChoice.H264);
        Assert.False(h264.IsEnabled);

        export.SelectedCodec = h264;

        Assert.Equal(CodecChoice.Hevc, export.SelectedCodec.Value);
    }

    [Fact]
    public void Hdr_turns_h264_off_with_its_reason_and_restores_it()
    {
        var export = Create();
        SourceVideo(export, hdr: true);
        var h264 = export.CodecOptions.Single(o => o.Value == CodecChoice.H264);
        Assert.False(h264.IsEnabled);
        Assert.NotNull(h264.DisabledReason);

        SourceVideo(export, hdr: false);
        Assert.True(h264.IsEnabled);
        Assert.Null(h264.DisabledReason);
    }

    [Fact]
    public void Choosing_h264_then_a_size_that_blocks_it_falls_back_to_hevc()
    {
        var export = Create();
        SourceVideo(export);
        export.SelectedCodec = export.CodecOptions.Single(o => o.Value == CodecChoice.H264);
        Assert.Equal(CodecChoice.H264, export.SelectedCodec.Value);

        SourceVideo(export, width: 4097, height: 1000);

        Assert.Equal(CodecChoice.Hevc, export.SelectedCodec.Value);
    }

    [Fact]
    public void The_limit_of_h264_is_4096_pixels_on_a_side()
    {
        var export = Create();

        SourceVideo(export, width: 4096, height: 4096);
        Assert.True(export.CodecOptions.Single(o => o.Value == CodecChoice.H264).IsEnabled);

        SourceVideo(export, width: 4096, height: 4097);
        Assert.False(export.CodecOptions.Single(o => o.Value == CodecChoice.H264).IsEnabled);
    }

    [Fact]
    public void Av1_is_listed_only_while_it_is_offered_and_a_selected_av1_returns_to_hevc()
    {
        var export = Create();
        SourceVideo(export);
        Assert.DoesNotContain(export.CodecOptions, o => o.Value == CodecChoice.Av1);

        export.SetAv1Offered(true);
        Assert.Contains(export.CodecOptions, o => o.Value == CodecChoice.Av1);

        export.SelectedCodec = export.CodecOptions.Single(o => o.Value == CodecChoice.Av1);
        Assert.Equal(CodecChoice.Av1, export.SelectedCodec.Value);

        export.SetAv1Offered(false);

        Assert.DoesNotContain(export.CodecOptions, o => o.Value == CodecChoice.Av1);
        Assert.Equal(CodecChoice.Hevc, export.SelectedCodec.Value);
    }

    [Theory]
    [InlineData(84, 80)]
    [InlineData(85, 90)]
    [InlineData(3, 10)]
    [InlineData(140, 100)]
    public void Quality_snaps_to_steps_of_ten_within_10_and_100(int given, int expected)
    {
        var export = Create();

        export.EncodeQuality = given;

        Assert.Equal(expected, export.EncodeQuality);
    }

    [Fact]
    public void Nothing_changes_while_the_owner_does_not_allow_editing()
    {
        var changes = new List<VideoExportChange>();
        var export = Create(editable: false, changes: changes);
        SourceVideo(export);
        var audio = export.AudioOptions.Single(o => o.Value == AudioChoice.None);

        export.EncodeQuality = 50;
        export.SelectedAudio = audio;

        Assert.Equal(80, export.EncodeQuality);
        Assert.Equal(AudioChoice.Original, export.SelectedAudio.Value);
        Assert.Empty(changes);
    }

    [Fact]
    public void Each_change_tells_its_kind_once()
    {
        var changes = new List<VideoExportChange>();
        var export = Create(changes: changes);
        SourceVideo(export);

        export.EncodeQuality = 50;
        export.EncodeQuality = 50;
        export.SelectedAudio = export.AudioOptions.Single(o => o.Value == AudioChoice.Aac);
        export.SelectedAudioBitrate = export.AudioBitrateOptions.Single(o => o.Value == 128);
        export.SelectedCodec = export.CodecOptions.Single(o => o.Value == CodecChoice.H264);

        Assert.Equal(
            new[] { VideoExportChange.Quality, VideoExportChange.Audio, VideoExportChange.AudioBitrate, VideoExportChange.Codec },
            changes);
    }

    [Fact]
    public void Audio_bitrate_is_shown_only_for_aac_on_a_video_with_audio()
    {
        var export = Create();
        SourceVideo(export);
        Assert.True(export.IsAudioVisible);
        Assert.False(export.IsAudioBitrateVisible);

        export.SelectedAudio = export.AudioOptions.Single(o => o.Value == AudioChoice.Aac);
        Assert.True(export.IsAudioBitrateVisible);

        export.SetSource(isVideo: true, hasAudio: false, 1920, 1080, hdr: false);
        Assert.False(export.IsAudioVisible);
        Assert.False(export.IsAudioBitrateVisible);
    }

    [Fact]
    public void Reset_restores_the_defaults()
    {
        var export = Create();
        SourceVideo(export);
        export.SelectedCodec = export.CodecOptions.Single(o => o.Value == CodecChoice.H264);
        export.EncodeQuality = 30;
        export.SelectedAudio = export.AudioOptions.Single(o => o.Value == AudioChoice.None);
        export.SelectedAudioBitrate = export.AudioBitrateOptions.Single(o => o.Value == 320);

        export.Reset();

        Assert.Equal(CodecChoice.Hevc, export.SelectedCodec.Value);
        Assert.Equal(VideoExportOptions.DefaultEncodeQuality, export.EncodeQuality);
        Assert.Equal(AudioChoice.Original, export.SelectedAudio.Value);
        Assert.Equal(VideoExportOptions.DefaultAudioBitrateKbps, export.SelectedAudioBitrate.Value);
    }

    [Fact]
    public void Relabel_tells_every_choice_that_its_label_changed()
    {
        var localizer = new Localizer(AppLanguage.Es);
        var export = Create(localizer);
        var en = new Localizer(AppLanguage.En);
        var notified = new List<string>();
        export.CodecOptions[0].PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);
        export.AudioOptions[2].PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);
        export.AudioBitrateOptions[0].PropertyChanged += (_, e) => notified.Add(e.PropertyName ?? string.Empty);

        localizer.Language = AppLanguage.En;
        export.Relabel();

        Assert.Equal(3, notified.Count);
        Assert.Equal(en["Option_AudioNone"], export.AudioOptions[2].Label);
        Assert.Equal(en["Option_Hevc"], export.CodecOptions[0].Label);
    }

    [Fact]
    public void Codec_tip_joins_the_tips_of_the_visible_choices()
    {
        var export = Create();
        SourceVideo(export);
        export.SetAv1Offered(true);

        string tip = export.CodecTip;

        Assert.Contains(export.CodecOptions[0].Tip!, tip);
        Assert.Contains(export.CodecOptions[1].Tip!, tip);
        Assert.Contains(export.CodecOptions[2].Tip!, tip);
        Assert.Contains(VideoExportOptions.TipSeparator, tip);
    }
}
