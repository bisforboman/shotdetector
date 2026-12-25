using ShotDetector.FastYuv;

namespace ShotDetector.Tests;

/// <summary>
/// An mp4 with its headers last from a Stream: read in place when the stream can seek and FFmpeg's libraries decode it,
/// else through a temporary file, with its path's results either way. The in-process cases need SHOTDETECTOR_FFMPEG_LIBS
/// (FFmpeg 8.1's shared libraries); without them they do nothing.
/// </summary>
public class SeekableStreamTests(Clips clips) : IClassFixture<Clips>
{
    static readonly string? Libs = Environment.GetEnvironmentVariable("SHOTDETECTOR_FFMPEG_LIBS");

    static DetectionOptions Options(VideoDecoder decoder = VideoDecoder.InProcess) =>
        new() { Detector = DetectorKind.Content, CollectStats = true, FfmpegDirectory = Libs, Decoder = decoder };

    static void Same(DetectionResult expected, DetectionResult actual)
    {
        Assert.Equal(expected.FrameCount, actual.FrameCount);
        Assert.Equal(expected.Stats!.Csv(expected.Video.Position), actual.Stats!.Csv(actual.Video.Position));
        Assert.Equal(Shots.Csv(expected.Shots), Shots.Csv(actual.Shots));
    }

    // The probe and the decoder both start where the caller's stream was, not at its first byte or where the first read
    // ended; a small probe finds the headers as a large one does.
    [Theory]
    [InlineData(0, 16 << 20)]
    [InlineData(0, 4096)]
    [InlineData(1000, 4096)]
    public void ReadInPlaceFromWhereItIs(int before, int probeBytes)
    {
        if (Libs is null)
            return;
        using var stream = new MemoryStream([.. new byte[before], .. File.ReadAllBytes(clips.ThreeShots)]);
        stream.Position = before;
        var actual = ShotDetection.Detect(stream, Options() with { ProbeBytes = probeBytes });
        Assert.NotNull(actual.Video.Reader.InPlace);
        Assert.True(actual.Video.DecodedInProcess);
        Assert.False(actual.Video.Streamed);
        Assert.Null(actual.VideoPath);
        Assert.Null(actual.Video.Reader.Streams); // the caller's stream may be gone by now
        Assert.True(stream.CanRead);              // not disposed
        Same(ShotDetection.Detect(clips.ThreeShots, Options()), actual);
    }

    // As the path in what only a file can do: a start time (a seek), and FastYuv (which reads the first frame's tags).
    [Fact]
    public void AStartTimeAndFastYuvAsThePath()
    {
        if (Libs is null)
            return;
        foreach (var options in new[] { Options() with { StartTime = "1.5s" }, Options() with { Yuv420Converter = new SwscaleYuv420() } })
        {
            using var stream = File.OpenRead(clips.ThreeShots);
            var actual = ShotDetection.Detect(stream, options);
            Assert.NotNull(actual.Video.Reader.InPlace);
            Same(ShotDetection.Detect(clips.ThreeShots, options), actual);
        }
    }

    [Fact]
    public async Task DetectStreamAsyncReadsInPlace()
    {
        if (Libs is null)
            return;
        using var stream = File.OpenRead(clips.ThreeShots);
        var shots = new List<Shot>();
        await foreach (var shot in ShotDetection.DetectStreamAsync(stream, Options() with { CollectStats = false }))
            shots.Add(shot);
        Assert.Equal(Shots.Csv(ShotDetection.Detect(clips.ThreeShots, Options()).Shots), Shots.Csv(shots));
    }

    // A stream that can't seek, and the executable (which reads a pipe), take the temporary file.
    [Fact]
    public void OtherwiseThroughATemporaryFile()
    {
        using var file = File.OpenRead(clips.ThreeShots);
        var executable = ShotDetection.Detect(file, Options(VideoDecoder.FfmpegProcess));
        Assert.Null(executable.Video.Reader.InPlace);
        Same(ShotDetection.Detect(clips.ThreeShots, Options(VideoDecoder.FfmpegProcess)), executable);
        if (Libs is null)
            return;
        using var once = new PrefixedStream([], File.OpenRead(clips.ThreeShots));
        var spilled = ShotDetection.Detect(once, Options());
        Assert.Null(spilled.Video.Reader.InPlace);
        Same(ShotDetection.Detect(clips.ThreeShots, Options()), spilled);
    }

    // Read in place, then decoded by the executable after all (here a rotation the libraries' path doesn't take): it gets
    // a temporary copy, gone once the source is disposed.
    [Fact]
    public void TheExecutableTakingOverGetsACopy()
    {
        if (Libs is null)
            return;
        string rotated = Path.Combine(Path.GetTempPath(), $"shotdetector-rotated-{Guid.NewGuid():N}.mp4");
        try
        {
            VideoReader.Run("ffmpeg", ["-v", "error", "-display_rotation", "30", "-i", clips.ThreeShots, "-c", "copy", rotated], default);
            var options = Options(VideoDecoder.Auto);
            List<string> Hashes(VideoReader reader) =>
                [.. reader.Frames(0, 20, default).Select(f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f)))];
            using var stream = File.OpenRead(rotated);
            string copy;
            using (var source = new SeekableSource(stream, 0))
            {
                var reader = new VideoReader(source, options, default);
                Assert.False(reader.DecodesInProcess);
                Assert.NotNull(reader.InPlace);
                Assert.Equal(Hashes(new VideoReader(rotated, options)), Hashes(reader));
                Assert.Null(reader.InPlace);
                copy = source.Spill(default);
                Assert.True(File.Exists(copy));
            }

            Assert.False(File.Exists(copy));
        }
        finally
        {
            File.Delete(rotated);
        }
    }

    // A read that fails is the run's error wherever it comes (the probe listing the packets, the decoder), never an end
    // of the video.
    [Fact]
    public void AFailedReadIsAnError()
    {
        if (Libs is null)
            return;
        byte[] bytes = File.ReadAllBytes(clips.ThreeShots);
        int reads = 0;
        using (var counted = new FailingStream(bytes, int.MaxValue))
        {
            ShotDetection.Detect(counted, Options() with { ProbeBytes = 4096 });
            reads = counted.Reads;
        }

        Assert.True(reads > 3);
        for (int at = 2; at <= reads; at += Math.Max(1, reads / 12))
        {
            using var failing = new FailingStream(bytes, at);
            var e = Assert.Throws<ShotDetectionException>(() => ShotDetection.Detect(failing, Options() with { ProbeBytes = 4096 }));
            Assert.Equal(ShotDetectionError.DecodeFailed, e.Reason);
            Assert.Contains("the blob went away", e.Message);
        }
    }

    /// <summary>Fails its <paramref name="failAt"/>th read, and only that one (a transient error).</summary>
    sealed class FailingStream(byte[] bytes, int failAt) : MemoryStream(bytes)
    {
        public int Reads { get; private set; }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (++Reads == failAt)
                throw new IOException("the blob went away");
            var part = new byte[buffer.Length];
            int n = base.Read(part, 0, part.Length);
            part.AsSpan(0, n).CopyTo(buffer);
            return n;
        }
    }
}
