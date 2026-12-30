using System.Security.Cryptography;

namespace ShotDetector.Tests;

/// <summary>
/// <see cref="DetectionOptions.CodecOptions"/>: FFmpeg's decoder options, the same on the ffmpeg executable and in-process
/// (with SHOTDETECTOR_FFMPEG_LIBS).
/// </summary>
public class CodecOptionsTests(Clips clips, CodecOptionsTests.DeblockedClip deblocked) : IClassFixture<Clips>, IClassFixture<CodecOptionsTests.DeblockedClip>
{
    /// <summary>The three shots coarsely encoded, so h264's loop filter has edges to smooth (<see cref="Clips.ThreeShots"/> has it off).</summary>
    public sealed class DeblockedClip : IDisposable
    {
        readonly string _dir = Directory.CreateTempSubdirectory("shotdetector-codec-options-").FullName;

        string? _path;

        public string Of(Clips clips)
        {
            if (_path is null)
            {
                string path = Path.Combine(_dir, "deblocked.mp4");
                VideoReader.Run("ffmpeg", ["-v", "error", "-y", "-i", clips.ThreeShots, "-c:v", "libx264", "-preset", "veryfast", "-crf", "38", path], default);
                _path = path;
            }

            return _path;
        }

        public void Dispose() => Directory.Delete(_dir, true);
    }

    static readonly string? Libs = Environment.GetEnvironmentVariable("SHOTDETECTOR_FFMPEG_LIBS");

    static IEnumerable<DetectionOptions> Paths()
    {
        yield return new() { Decoder = VideoDecoder.FfmpegProcess, Detector = DetectorKind.Content };
        if (Libs is not null)
            yield return new() { Decoder = VideoDecoder.InProcess, FfmpegDirectory = Libs, Detector = DetectorKind.Content };
    }

    static DetectionOptions With(DetectionOptions options, string name, string value) =>
        options with { CodecOptions = new Dictionary<string, string> { [name] = value } };

    static List<string> Hashes(string path, DetectionOptions options) =>
        [.. new VideoReader(path, options).Frames().Select(f => Convert.ToHexString(SHA256.HashData(f)))];

    [Fact]
    public void WithoutTheLoopFilterTheFramesDifferAlikeOnBothPaths()
    {
        List<string>? first = null;
        foreach (var plain in Paths())
        {
            var options = With(plain, "skip_loop_filter", "all");
            var frames = Hashes(deblocked.Of(clips), options);
            Assert.Equal(150, frames.Count);
            Assert.NotEqual(Hashes(deblocked.Of(clips), plain), frames);
            Assert.Equal(first ??= frames, frames);
        }
    }

    [Fact]
    public void ARunWithThemSaysSo()
    {
        foreach (var plain in Paths())
        {
            Assert.DoesNotContain(ShotDetection.Detect(deblocked.Of(clips), plain).Warnings, w => w.Contains("CodecOptions"));
            var result = ShotDetection.Detect(deblocked.Of(clips), With(plain, "skip_loop_filter", "all"));
            Assert.Contains("decoded with CodecOptions (skip_loop_filter=all): the results can differ from PySceneDetect's", result.Warnings);
            Assert.Equal([50L, 100L], result.Cuts.Select(c => c.FrameNum));
        }
    }

    // Each chunk's decoder gets them: the scores are the sequential run's.
    [Fact]
    public void ChunksDecodeWithThemToo()
    {
        foreach (var plain in Paths())
        {
            var options = With(plain, "skip_loop_filter", "all") with { CollectStats = true, Mode = DetectionMode.Sequential };
            var sequential = ShotDetection.Detect(deblocked.Of(clips), options);
            var chunked = ShotDetection.Detect(deblocked.Of(clips), options with { Mode = DetectionMode.Parallel, Chunks = 2 });
            Assert.Equal(2, chunked.Video.Chunks);
            Assert.Equal(Csv(sequential), Csv(chunked));
            Assert.NotEqual(Csv(ShotDetection.Detect(deblocked.Of(clips), options with { CodecOptions = null })), Csv(sequential));
        }

        static string? Csv(DetectionResult result) => result.Stats?.Csv(result.Video.Position);
    }

    // Frames the decoder drops: the others keep their own frame numbers, with MPEG-PS's timestamps too.
    [Fact]
    public void FramesLeftOutKeepTheOthersNumbers()
    {
        foreach (string clip in new[] { clips.ThreeShots, clips.ThreeShotsMpegPs })
        {
            List<long>? first = null;
            foreach (var plain in Paths())
            {
                var reader = new VideoReader(clip, With(plain, "skip_frame", "nokey"));
                int count = reader.Frames().Count();
                Assert.InRange(count, 1, 100);
                var numbers = Enumerable.Range(0, count).Select(i => reader.Position(i).FrameNum).ToList();
                Assert.Equal(0, numbers[0]);
                Assert.True(numbers[^1] >= 100, $"{clip}: the last is {numbers[^1]}");
                Assert.Equal(first ??= numbers, numbers);
            }
        }
    }

    // MPEG-2 decodes with idct=simple unless the caller names another.
    [Fact]
    public void TheCallersIdctReplacesOurs()
    {
        foreach (var plain in Paths())
        {
            var frames = Hashes(clips.ThreeShotsMpegPs, plain);
            Assert.Equal(frames, Hashes(clips.ThreeShotsMpegPs, With(plain, "idct", "simple")));
            Assert.NotEqual(frames, Hashes(clips.ThreeShotsMpegPs, With(plain, "idct", "int")));
        }
    }

    // ss, an option of ffmpeg's command line, would seek there; is_avc is only the h264 decoder's.
    [Theory]
    [InlineData("nosuch")]
    [InlineData("ss")]
    [InlineData("skip_loop_filter:v")]
    [InlineData("is_avc")]
    public void ANameTheDecoderDoesntHaveIsRefused(string name)
    {
        foreach (var plain in Paths())
        {
            var e = Assert.Throws<ArgumentException>(() => ShotDetection.Detect(clips.ThreeShotsMpegPs, With(plain, name, "1")));
            Assert.Contains(name, e.Message);
        }
    }

    [Theory]
    [InlineData("threads", "DecodeThreads")]
    [InlineData("max_pixels", "max_pixels")]
    public void OursAreRefused(string name, string said)
    {
        foreach (var plain in Paths())
            Assert.Contains(said, Assert.Throws<ArgumentException>(() => ShotDetection.Detect(clips.ThreeShots, With(plain, name, "1"))).Message);
    }

    [Fact]
    public void OnlyLibavcodecsVideoDecodingOptionsCount()
    {
        const string help = """
              -ss                 start time
            AVCodecContext AVOptions:
              -b                 <int64>      E..VA...... set bitrate (in bits/s)
              -skip_frame        <int>        .D.V....... skip decoding for the selected frames
                 nokey           32           .D.V....... discard all frames except keyframes
              -ac                <int>        ED..A...... set number of audio channels
            H264 Decoder AVOptions:
              -is_avc            <boolean>    .D.V..X.... is avc (default false)
            AVFormatContext AVOptions:
              -probesize         <int64>      .D......... set probing size
            mov,mp4,m4a,3gp,3g2,mj2 AVOptions:
              -ignore_editlist   <boolean>    .D.V....... Ignore the edit list atom.
            """;
        Assert.Equal(["is_avc", "skip_frame"], VideoReader.ParseDecoderOptions(help.ReplaceLineEndings("\n")).Order());
    }
}
