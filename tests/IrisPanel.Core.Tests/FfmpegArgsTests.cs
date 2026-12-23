using IrisPanel.Core.Media;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>Аргументы ffmpeg (docs/MEDIA_PIPELINE.md §2). Целевой формат панели проверяется жёстко.</summary>
public class FfmpegArgsTests
{
    private static string Join(EncodeRequest r) => string.Join(' ', FfmpegArgs.Build(r));

    [Fact]
    public void TselevojFormatPrisutstvuetVsegda()
    {
        var s = Join(new EncodeRequest("in.png", "out.mp4"));
        Assert.Contains("-c:v libx264", s);
        Assert.Contains("-profile:v main", s);          // родной профиль прошивки (RESEARCH §9)
        Assert.Contains("-level 3.0", s);
        Assert.Contains("-pix_fmt yuv420p", s);
        Assert.Contains("-r 24", s);                    // 24 fps, как в start.mp4
        Assert.Contains(" -an ", s);
        Assert.Contains("format=yuv420p", s);
        Assert.Contains("setsar=1:1", s);
        Assert.Contains("-bf 0", s);
    }

    [Fact]
    public void DonorBaselineProfilDlyaSravneniya()
    {
        var s = Join(new EncodeRequest("in.png", "out.mp4", Profile: EncodeProfile.DonorBaseline));
        Assert.Contains("-profile:v baseline", s);
        Assert.Contains("-r 25", s);
        Assert.DoesNotContain("-maxrate", s);
    }

    [Fact]
    public void RodnoyProfilOgranichenBitreytom()
    {
        var s = Join(new EncodeRequest("in.png", "out.mp4"));
        Assert.Contains("-maxrate 700k", s);
        Assert.Contains("-bufsize 1400k", s);
        // явный битрейт отменяет и crf, и потолок
        var s2 = Join(new EncodeRequest("in.png", "out.mp4", BitrateKbps: 400));
        Assert.Contains("-b:v 400k", s2);
        Assert.DoesNotContain("-maxrate 700k", s2);
    }

    [Fact]
    public void CoverCropBezPolos()
    {
        var s = Join(EncodeRequest.ForVideo("in.jpg", "out.mp4", FitMode.Cover));
        Assert.Contains("scale=480:480:force_original_aspect_ratio=increase,crop=480:480", s);
        Assert.DoesNotContain("pad=", s);
    }

    [Fact]
    public void ContainDobavlyaetPadSCvetomPodlozhki()
    {
        var s = Join(new EncodeRequest("in.jpg", "out.mp4", FitMode.Contain, BackgroundColor: "0x102030"));
        Assert.Contains("force_original_aspect_ratio=decrease", s);
        Assert.Contains("pad=480:480:(ow-iw)/2:(oh-ih)/2:color=0x102030", s);
    }

    [Fact]
    public void StatikaZaciklivetsyaIDlitelnostOgranichena()
    {
        var s = Join(EncodeRequest.ForStaticImage("in.png", "out.mp4", seconds: 30));
        Assert.Contains("-loop 1 -i in.png", s);
        Assert.Contains("-t 30", s);
    }

    [Fact]
    public void ManualCropIdetPeredFinalnymCropom()
    {
        var s = Join(new EncodeRequest("in.jpg", "out.mp4", FitMode.Manual,
            ManualCrop: new CropRect(40, 20, 500, 500)));
        Assert.Contains("crop=500:500:40:20", s);
        Assert.Contains("crop=480:480", s);
    }

    [Fact]
    public void ExtraFiltersIdutPeredFps()
    {
        var s = Join(new EncodeRequest("in.png", "out.mp4", FitMode.PreRendered,
            ExtraFilters: new[] { "drawbox=x=0:y=0:w=10:h=10:color=red:t=fill" }));
        var toks = FfmpegArgs.Build(new EncodeRequest("in.png", "out.mp4", FitMode.PreRendered,
            ExtraFilters: new[] { "drawbox=x=0:y=0:w=10:h=10:color=red:t=fill" }));
        int i = 0;
        while (i < toks.Count && toks[i] != "-vf") i++;
        Assert.True(i + 1 < toks.Count, "нет фильтра -vf в аргументах");
        var chain = toks[i + 1];
        Assert.Equal("drawbox=x=0:y=0:w=10:h=10:color=red:t=fill,fps=24,format=yuv420p,setsar=1:1", chain);
    }

    [Fact]
    public void BitrateRezhimDobavlyaetMaxrateIBufsize()
    {
        var s = Join(new EncodeRequest("in.mp4", "out.mp4", BitrateKbps: 1500));
        Assert.Contains("-b:v 1500k -maxrate 1500k -bufsize 3000k", s);
        Assert.DoesNotContain("-crf", s);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(512)]
    public void RazmerVneSpecifikaciiPaneliZapreshyon(int size)
    {
        // Официальный FAQ CM: 480×480 или меньше (DOC).
        Assert.Throws<ArgumentException>(() => FfmpegArgs.Build(new EncodeRequest("in.jpg", "out.mp4", Size: size)));
    }

    [Fact]
    public void DlitelnostZashishchenaOtBeskonechnosti()
    {
        Assert.Throws<ArgumentException>(() => FfmpegArgs.Build(new EncodeRequest("in.gif", "out.mp4", DurationSeconds: 3600)));
    }
}
