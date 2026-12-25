using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ShotDetector.FastYuv;

namespace ShotDetector.Tests;

/// <summary>
/// Frames flagged interlaced, not deinterlaced: scenedetect 0.7.4's mode converts them field by field, as opencv-python
/// 5.1 (FFmpeg 9) does and ffmpeg's scale=interl=-1; the older modes as progressive frames. On every path: the ffmpeg
/// executable, in-process (with SHOTDETECTOR_FFMPEG_LIBS), FastYuv on both, and frames from the caller. CI compares whole
/// runs with scenedetect (ci.yml, tools/make-samples.ps1).
/// </summary>
public class InterlacedTests
{
    static readonly string? Libs = Environment.GetEnvironmentVariable("SHOTDETECTOR_FFMPEG_LIBS");

    static bool X64 => RuntimeInformation.ProcessArchitecture == Architecture.X64;

    const int Width = 320, Count = 12;

    // differs: whether field by field gives other pixels than as progressive. Not 4:2:2 with fields of an even height (a
    // chroma row for every row, nothing interpolated), nor 4:2:0 at 4n + 2 rows, where the bottom field has too few chroma
    // rows: FFmpeg 8.1.4 refuses to convert that field by field, so it stays as progressive. An odd frame height gives
    // one field of an odd height, which swscale scales, and one of an even height, which it doesn't. 10-bit 4:2:2 differs
    // by its scaler's last rows only (x86's rounds them in C), which are then each field's.
    [Theory]
    [InlineData("yuv420p", 240, "", true)]
    [InlineData("yuv420p", 241, "left", true)]
    [InlineData("yuvj420p", 243, "topleft", true)]
    [InlineData("yuv420p", 242, "", false)]
    [InlineData("yuv420p10le", 240, "left", true)]
    [InlineData("yuv420p10le", 240, "topleft", true)]
    [InlineData("yuv420p10le", 239, "", true)]
    [InlineData("yuv420p10le", 242, "left", false)]
    [InlineData("yuv422p", 240, "left", false)]
    [InlineData("yuv422p", 242, "left", true)]
    [InlineData("yuv422p", 241, "left", true)]
    [InlineData("yuv422p10le", 240, "left", true)]
    public void ConvertedFieldByFieldFrom074(string format, int height, string siting, bool differs)
    {
        string dir = Directory.CreateTempSubdirectory("shotdetector-interlaced-").FullName;
        try
        {
            string interlaced = Path.Combine(dir, "interlaced.mkv"), progressive = Path.Combine(dir, "progressive.mkv");
            Clip(interlaced, format, height, "setfield=tff", siting);
            Clip(progressive, format, height, "setfield=prog", siting);

            // What ffmpeg gives field by field, resized as detection resizes.
            bool fit = VideoReader.FieldsFit(format, height);
            var fields = fit ? Reference(interlaced, height, "interl=-1", siting) : Reference(progressive, height, "interl=0", siting);
            var whole = Reference(progressive, height, "interl=0", siting);
            if (X64)
                Assert.Equal(differs, !fields.SequenceEqual(whole));

            foreach (var (name, options) in Paths(format))
            {
                var newest = new VideoReader(interlaced, options);
                Assert.True(fields.SequenceEqual(Hashes(newest)), $"{name}: 0.7.4");
                Assert.Equal(0, newest.BgrFallbackFrames);
                if (options.Yuv420Converter is not null)
                    Assert.True(VideoReader.IsYuv(newest.Pipeline)); // through the executable: not read again on a BGR pipeline
                Assert.True(whole.SequenceEqual(Hashes(new VideoReader(interlaced, options with { Compatibility = PySceneDetectVersion.V0_7_3 }))), $"{name}: 0.7.3");
                Assert.True(whole.SequenceEqual(Hashes(new VideoReader(progressive, options))), $"{name}: progressive");
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // Each frame's own flag, as OpenCV goes by, not the stream's field order: interlaced frames, then progressive ones.
    [Theory]
    [InlineData("yuv420p")]
    [InlineData("yuv420p10le")]
    public void EachFrameByItsOwnFlag(string format)
    {
        const int Height = 240;
        string dir = Directory.CreateTempSubdirectory("shotdetector-interlaced-mixed-").FullName;
        try
        {
            string interlaced = Path.Combine(dir, "interlaced.mkv"), progressive = Path.Combine(dir, "progressive.mkv"), mixed = Path.Combine(dir, "mixed.mkv");
            Clip(interlaced, format, Height, "setfield=bff", "left");
            Clip(progressive, format, Height, "setfield=prog", "left");
            Clip(mixed, format, Height, "split[a][b];[a]trim=end_frame=5,setfield=bff[c];[b]trim=start_frame=5,setpts=PTS-STARTPTS,setfield=prog[d];[c][d]concat", "left");
            List<string> expected = [.. Reference(interlaced, Height, "interl=-1", "left").Take(5), .. Reference(progressive, Height, "interl=0", "left").Skip(5)];
            foreach (var (name, options) in Paths(format))
                Assert.True(expected.SequenceEqual(Hashes(new VideoReader(mixed, options))), name);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // Turned (converted where it was decoded, then turned) and cropped: the fields are the decoded frame's rows.
    [Fact]
    public void TurnedAndCropped()
    {
        string dir = Directory.CreateTempSubdirectory("shotdetector-interlaced-turned-").FullName;
        try
        {
            string plain = Path.Combine(dir, "plain.mkv"), turned = Path.Combine(dir, "turned.mov");
            Clip(plain, "yuv420p", 240, "setfield=tff", "");
            VideoReader.Run("ffmpeg", ["-v", "error", "-y", "-display_rotation", "90", "-i", plain, "-c", "copy", turned], default);
            var (_, first) = Paths("yuv420p").First();
            var crop = new DetectionOptions { Crop = (10, 21, 220, 290), FfmpegDirectory = first.FfmpegDirectory, Decoder = first.Decoder };
            var expected = Hashes(new VideoReader(turned, crop));
            Assert.NotEqual(Hashes(new VideoReader(turned, crop with { Compatibility = PySceneDetectVersion.V0_7_3 })), expected);
            foreach (var (name, options) in Paths("yuv420p"))
                Assert.True(expected.SequenceEqual(Hashes(new VideoReader(turned, options with { Crop = crop.Crop }))), name);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // Deinterlaced frames are progressive, whatever the mode.
    [Fact]
    public void DeinterlacedFramesAreProgressive()
    {
        string dir = Directory.CreateTempSubdirectory("shotdetector-interlaced-yadif-").FullName;
        try
        {
            string clip = Path.Combine(dir, "clip.mkv");
            Clip(clip, "yuv420p", 240, "setfield=tff", "");
            foreach (var (name, paths) in Paths("yuv420p"))
            {
                var options = paths with { Deinterlace = DeinterlaceMode.On, Yadif = paths.Yuv420Converter is null ? null : new Yadif() };
                Assert.True(Hashes(new VideoReader(clip, options)).SequenceEqual(Hashes(new VideoReader(clip, options with { Compatibility = PySceneDetectVersion.V0_7_3 }))), name);
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // Frames from the caller, by YuvFrame.Interlaced: the file's frames; a converter that can't do fields is refused.
    [Theory]
    [InlineData("yuv420p", 240)]
    [InlineData("yuv420p10le", 240)]
    [InlineData("yuv422p", 242)]
    public void FramesFromTheCaller(string format, int height)
    {
        string dir = Directory.CreateTempSubdirectory("shotdetector-interlaced-caller-").FullName;
        try
        {
            string clip = Path.Combine(dir, "clip.mkv");
            Clip(clip, format, height, "setfield=tff", "left");
            byte[] raw = Raw(clip, "null", format);
            var video = new YuvVideo { Width = Width, Height = height, FrameRate = new(25, 1), PixelFormat = format, ChromaLocation = "left" };
            List<YuvFrame> Frames(bool interlaced)
            {
                int b = format.EndsWith("10le", StringComparison.Ordinal) ? 2 : 1, ch = format == "yuv422p" ? height : height / 2;
                int luma = Width * height * b, chroma = Width / 2 * ch * b, size = luma + (2 * chroma);
                return [.. Enumerable.Range(0, raw.Length / size).Select(i => new YuvFrame
                {
                    Y = raw.AsMemory(i * size, luma),
                    YStride = Width * b,
                    U = raw.AsMemory((i * size) + luma, chroma),
                    UStride = Width / 2 * b,
                    V = raw.AsMemory((i * size) + luma + chroma, chroma),
                    VStride = Width / 2 * b,
                    Interlaced = interlaced,
                    TopFieldFirst = interlaced,
                })];
            }

            var options = new DetectionOptions { Yuv420Converter = new SwscaleYuv420(), Detector = DetectorKind.Content, CollectStats = true };
            string Stats(bool interlaced, DetectionOptions o)
            {
                var result = ShotDetection.Detect(video, Frames(interlaced), o);
                return result.Stats!.Csv(result.Video.Position);
            }

            var file = ShotDetection.Detect(clip, options with { FfmpegDirectory = Libs });
            Assert.Equal(file.Stats!.Csv(file.Video.Position), Stats(true, options));
            Assert.NotEqual(Stats(false, options), Stats(true, options));
            var older = options with { Compatibility = PySceneDetectVersion.V0_7_3 };
            Assert.Equal(Stats(false, older), Stats(true, older));

            // Deinterlaced, the frames keep their flag and are converted whole all the same.
            var yadif = options with { Deinterlace = DeinterlaceMode.On, Yadif = new Yadif() };
            Assert.Equal(Stats(true, yadif with { Compatibility = PySceneDetectVersion.V0_7_3 }), Stats(true, yadif));

            if (format == "yuv420p")
            {
                var progressiveOnly = options with { Yuv420Converter = new ProgressiveOnly() };
                Assert.Equal(Stats(false, options), Stats(false, progressiveOnly));
                var e = Assert.Throws<ShotDetectionException>(() => Stats(true, progressiveOnly));
                Assert.Contains("interlaced", e.Message, StringComparison.Ordinal);

                // A file's take FFmpeg's conversion instead.
                file = ShotDetection.Detect(clip, progressiveOnly with { FfmpegDirectory = Libs });
                if (X64)
                    Assert.Equal(Stats(true, options), file.Stats!.Csv(file.Video.Position));
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("yuv420p", 1080, true)]
    [InlineData("yuv420p", 486, false)]
    [InlineData("yuv420p10le", 1082, false)]
    [InlineData("nv12", 486, false)]
    [InlineData("p010le", 486, false)]
    [InlineData("yuv440p", 486, false)]
    [InlineData("yuv410p", 484, false)]
    [InlineData("yuv410p", 480, true)]
    [InlineData("yuv420p", 485, true)]
    [InlineData("yuv420p", 487, true)]
    [InlineData("yuv422p", 486, true)]
    [InlineData("p410le", 486, true)]
    [InlineData("bgr24", 486, true)]
    [InlineData("yuv444p", 1, false)]
    public void WhetherTheFieldsHaveTheirChromaRows(string format, int height, bool fit) => Assert.Equal(fit, VideoReader.FieldsFit(format, height));

    [Fact]
    public void ShowinfoSaysWhetherAFrameIsInterlaced()
    {
        const string line = "[Parsed_showinfo_0 @ 0x7f2e74001ac0] n:   1 pts:     42 fmt:yuv420p cl:left sar:0/1 s:854x480 i:";
        Assert.False(VideoReader.InterlacedField(line + "P iskey:0 type:B "));
        Assert.True(VideoReader.InterlacedField(line + "T iskey:0 type:B "));
        Assert.True(VideoReader.InterlacedField(line + "B iskey:0 type:B "));
        Assert.Null(VideoReader.InterlacedField(line)); // cut short: the previous frame's
    }

    /// <summary>The paths files take: FastYuv's only on x64 beside FFmpeg's own conversion (which rounds differently elsewhere).</summary>
    static IEnumerable<(string Name, DetectionOptions Options)> Paths(string format)
    {
        foreach (var decoder in Libs is null ? [VideoDecoder.FfmpegProcess] : new[] { VideoDecoder.FfmpegProcess, VideoDecoder.InProcess })
        {
            var options = new DetectionOptions { FfmpegDirectory = Libs, Decoder = decoder };
            yield return ($"{decoder}", options);
            if (X64 && format != "yuv422p10le")
                yield return ($"{decoder}, FastYuv", options with { Yuv420Converter = new SwscaleYuv420() });
        }
    }

    static void Clip(string path, string format, int height, string filter, string siting)
    {
        string[] tag = siting.Length > 0 ? ["-chroma_sample_location", siting] : [];
        VideoReader.Run("ffmpeg",
            ["-v", "error", "-y", "-f", "lavfi", "-i", $"testsrc2=s={Width}x240:r=25", "-frames:v", $"{Count}", "-filter_complex",
                $"[0:v]scale={Width}:{height},format=yuv444p,format={format},{filter}", "-pix_fmt", format, .. tag, "-c:v", "ffv1", path],
            default);
    }

    /// <summary>The clip's frames as ffmpeg's scale filter converts them (<paramref name="interlaced"/>: its interl option), resized as detection resizes.</summary>
    static List<string> Reference(string path, int height, string interlaced, string siting)
    {
        byte[] bgr = Raw(path, $"scale={interlaced}:flags=bicubic{(siting.Length > 0 ? ":in_chroma_loc=" + siting : "")},format=bgr24", "bgr24");
        var (w, h) = VideoReader.DownscaledSize(Width, height);
        var resize = new CvResize(Width, height, w, h);
        byte[] small = new byte[w * h * 3];
        int size = Width * height * 3;
        Assert.Equal(Count * size, bgr.Length);
        return [.. Enumerable.Range(0, Count).Select(i =>
        {
            resize.Resize(bgr[(i * size)..((i + 1) * size)], small);
            return Convert.ToHexString(SHA256.HashData(small));
        })];
    }

    static byte[] Raw(string path, string filter, string format)
    {
        var start = new ProcessStartInfo("ffmpeg", ["-v", "error", "-i", path, "-vf", filter, "-f", "rawvideo", "-pix_fmt", format, "-"]) { RedirectStandardOutput = true };
        using var p = Process.Start(start)!;
        using var bytes = new MemoryStream();
        p.StandardOutput.BaseStream.CopyTo(bytes);
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return bytes.ToArray();
    }

    static List<string> Hashes(VideoReader reader) => [.. reader.Frames().Select(f => Convert.ToHexString(SHA256.HashData(f)))];

    /// <summary>FastYuv's 4:2:0 converter without its interlaced one.</summary>
    sealed class ProgressiveOnly : IYuv420Converter
    {
        readonly SwscaleYuv420 _fast = new();

        public IYuv420Converter? ForColor(string colorSpace, bool fullRange) => _fast.ForColor(colorSpace, fullRange);

        public void RowToBgr(ReadOnlySpan<byte> yuv, int width, int height, int y, ReadOnlySpan<int> cols, Span<byte> bgrRow) =>
            _fast.RowToBgr(yuv, width, height, y, cols, bgrRow);
    }
}
