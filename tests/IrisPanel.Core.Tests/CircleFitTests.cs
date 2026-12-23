using IrisPanel.Core.Media;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>M5: чистая геометрия круга (подгонка, безопасная зона, ffmpeg-маска) и calibration.json.</summary>
public class CircleFitTests
{
    private static (double X, double Y)[] Ring(double cx, double cy, double r, int n = 720, double noise = 0, int seed = 7)
    {
        var rnd = new Random(seed);
        var pts = new (double, double)[n];
        for (int i = 0; i < n; i++)
        {
            double a = 2 * Math.PI * i / n;
            double rr = r + (noise == 0 ? 0 : (rnd.NextDouble() * 2 - 1) * noise);
            pts[i] = (cx + rr * Math.Cos(a), cy + rr * Math.Sin(a));
        }
        return pts;
    }

    [Fact]
    public void точноекольцодаётточныйкруг()
    {
        var f = CircleFit.FromPoints(Ring(239.51, 239.49, 233.99));
        Assert.Equal(239.51, f.CenterX, 3);
        Assert.Equal(239.49, f.CenterY, 3);
        Assert.Equal(233.99, f.Radius, 3);
        Assert.True(f.RmsPx < 1e-6);
        Assert.Equal(720, f.Points);
    }

    [Fact]
    public void шумныйзамервосстанавливаетгеометрию()
    {
        var f = CircleFit.FromPoints(Ring(240, 240, 240, n: 720, noise: 0.05));
        Assert.Equal(240, f.CenterX, 1);
        Assert.Equal(240, f.CenterY, 1);
        Assert.Equal(240, f.Radius, 1);
        Assert.True(f.RmsPx < 0.1, $"RMS {f.RmsPx}");
    }

    [Fact]
    public void малоиточекивырожденныйслучай()
    {
        Assert.Throws<ArgumentException>(() => CircleFit.FromPoints(new[] { (1.0, 1.0), (2.0, 2.0) }));
        var line = new[] { (0.0, 0.0), (1.0, 0.0), (2.0, 0.0), (3.0, 0.0) };
        Assert.Throws<InvalidOperationException>(() => CircleFit.FromPoints(line));
    }

    [Fact]
    public void безопаснаязонaсчитаетсяправильно()
    {
        var g = new CircleGeometry(240, 240, 240, SafeMargin: 12);
        Assert.Equal(228, g.SafeRadius);
        Assert.True(g.IsInsideSafe(240, 240));
        Assert.False(g.IsInsideSafe(240, 479));           // середина грани — за safe-радиусом
        Assert.True(g.IsInsideSafe(400, 240));            // 160 px вбок — внутри
        var box = g.SafeBox();
        Assert.Equal(322, box.W);                         // 228*sqrt(2) ≈ 322
        Assert.Equal(79, box.X);
        Assert.True(g.IsSane);
        Assert.False(new CircleGeometry(240, 240, 470).IsSane);
        Assert.False(new CircleGeometry(-5, 240, 200).IsSane);
    }

    [Fact]
    public void ffpegmaskfiltersэкранируетзапятыеипорядокфильтров()
    {
        var g = new CircleGeometry(240, 240, 240);
        var f = CircleFit.MaskFilters(g);
        Assert.Equal("format=rgb24", f[0]);
        Assert.Contains(@"hypot(X-240\,Y-240)\,240", f[1]);
        Assert.Contains("geq=r='if(", f[1]);
        Assert.Contains(":g='if(", f[1]);
        Assert.Contains(":b='if(", f[1]);
        Assert.Equal("format=yuv420p", f[2]);

        var safe = CircleFit.SafeMaskFilters(g);
        Assert.Contains(@"\,228", safe[1]);               // безопасный радиус, не 240
    }

    [Fact]
    public void фильтрмаскиприменяетсявсоставеаргументовffmpeg()
    {
        var g = new CircleGeometry(240, 240, 240);
        var req = new EncodeRequest("in.png", "out.mp4", FitMode.Cover, DurationSeconds: 5, LoopInput: true,
            ExtraFilters: CircleFit.MaskFilters(g));
        var args = FfmpegArgs.Build(req);
        var list = args.ToList();
        var vf = list[list.IndexOf("-vf") + 1];
        Assert.Contains("geq=r='if(", vf);
        Assert.Contains("format=yuv420p,setsar=1:1", vf);
    }
}

/// <summary>
/// M5: маска круга в аргументах ffmpeg. Играется декодером панели именно эта форма
/// (alphamerge+overlay), а не `geq` в `-vf` — см. docs/MEDIA_PIPELINE.md §4, HARDWARE_NOTES 10.6.
/// </summary>
public class CircleMaskArgsTests
{
    private static List<string> MaskedArgs(CircleGeometry g, bool safe = false, FitMode fit = FitMode.Cover)
    {
        var req = new EncodeRequest("in.png", "out.mp4", fit, DurationSeconds: 12, LoopInput: true,
            MaskCircle: g, MaskSafeRadius: safe);
        return FfmpegArgs.Build(req).ToList();
    }

    [Fact]
    public void маскаДобавляетВторойВходИFilterComplexБезVf()
    {
        var args = MaskedArgs(new CircleGeometry(240, 240, 240));
        Assert.DoesNotContain("-vf", args);
        Assert.Contains("-filter_complex", args);
        Assert.Equal("[out]", args[args.IndexOf("-map") + 1]);

        var graph = args[args.IndexOf("-filter_complex") + 1];
        Assert.Contains("alphamerge", graph);
        Assert.Contains("overlay=format=auto:shortest=1", graph);
        Assert.Contains("format=rgba", graph);
        Assert.Contains("color=c=black:s=480x480", graph);

        var lavfi = args.First(a => a.StartsWith("nullsrc=", StringComparison.Ordinal));
        Assert.Contains("nullsrc=s=480x480", lavfi);
        Assert.Contains(@"hypot(X-240\,Y-240)\,240", lavfi);
    }

    [Fact]
    public void safeРадиусИДробнаяГеометрияЭкранируютсяКорректно()
    {
        var args = MaskedArgs(new CircleGeometry(239.5, 240.25, 236), safe: true);
        var lavfi = args.First(a => a.StartsWith("nullsrc=", StringComparison.Ordinal));
        Assert.Contains(@"hypot(X-239.5\,Y-240.25)\,224", lavfi);   // safe = 236-12
        Assert.Contains("d=12", lavfi);
    }

    [Fact]
    public void криваяГеометрияМаскиОтказывается()
    {
        Assert.Throws<ArgumentException>(() => FfmpegArgs.Build(
            new EncodeRequest("in.png", "out.mp4", FitMode.Cover, MaskCircle: new CircleGeometry(240, 240, 900))));
        Assert.Throws<ArgumentException>(() => FfmpegArgs.Build(
            new EncodeRequest("in.png", "out.mp4", FitMode.Cover, MaskCircle: new CircleGeometry(0, 240, 240))));
    }

    [Fact]
    public void безМаскиVfОстаётсяКакБыло()
    {
        var args = FfmpegArgs.Build(new EncodeRequest("in.png", "out.mp4", FitMode.Cover,
            DurationSeconds: 8, LoopInput: true)).ToList();
        Assert.Contains("-vf", args);
        Assert.DoesNotContain("-filter_complex", args);
        var vf = args[args.IndexOf("-vf") + 1];
        Assert.Contains("force_original_aspect_ratio=increase", vf);
        Assert.Contains("format=yuv420p,setsar=1:1", vf);
    }
}

public class CalibrationTests
{
    [Fact]
    public void калибровкасохраняетсяичитается()
    {
        var path = Path.Combine(Path.GetTempPath(), "iris_cal_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var g = new CircleGeometry(240, 240, 240, SafeMargin: 14, RotationOffsetDeg: 0,
                Source: "тест", Note: "проверка");
            var cal = new Calibration(g, new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.FromHours(3)), "evidence/x");
            cal.Save(path);

            var back = Calibration.Load(path);
            Assert.Equal(240, back.Geometry.CenterX);
            Assert.Equal(240, back.Geometry.CenterY);
            Assert.Equal(240, back.Geometry.Radius);
            Assert.Equal(14, back.Geometry.SafeMargin);
            Assert.Equal("тест", back.Geometry.Source);
            Assert.Equal("evidence/x", back.Evidence);
            Assert.Equal(226, back.Geometry.SafeRadius);
            Assert.Equal(cal.TakenAt.ToOffset(TimeSpan.FromHours(3)), back.TakenAt.ToOffset(TimeSpan.FromHours(3)));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void предварительнаякалибровкасовпадаетсдоказанной()
    {
        var g = CircleGeometry.Provisional;
        Assert.Equal(240, g.CenterX);
        Assert.Equal(240, g.CenterY);
        Assert.Equal(240, g.Radius);          // вписанная окружность кадра (EYE, 2026-12-13)
        Assert.True(g.IsSane);
    }
}
