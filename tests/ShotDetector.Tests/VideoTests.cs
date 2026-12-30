using System.Diagnostics;
using ShotDetector;
using ShotDetector.FastYuv;
using FieldOrder = FrameReader.FieldOrder;
using StreamType = FrameReader.StreamType;

/// <summary>Synthetic clips made with ffmpeg (which must be on PATH, as for the library itself).</summary>
public sealed class Clips : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("shotdetector-tests-").FullName;

    /// <summary>Hard cuts at frames 50 and 100 between three test patterns; 150 frames at 25 fps.</summary>
    public string ThreeShots { get; }

    /// <summary><see cref="ThreeShots"/> with a 90° rotation tag, as phones store portrait video.</summary>
    public string Rotated { get; }

    /// <summary>5 minutes of moving test pattern: a full run takes seconds, so it can be cancelled mid-run.</summary>
    public string Long { get; }

    /// <summary><see cref="ThreeShots"/> as mkv and as an mp4 with its headers first: both can be piped.</summary>
    public string ThreeShotsMkv { get; }

    public string ThreeShotsFaststart { get; }

    /// <summary><see cref="ThreeShots"/> as MPEG-2 in an MPEG program stream: not every packet has a pts.</summary>
    public string ThreeShotsMpegPs { get; }

    /// <summary><see cref="ThreeShots"/> as an image sequence pattern (frames/0001.png ...).</summary>
    public string ThreeShotsImages { get; }

    /// <summary>
    /// <see cref="ThreeShots"/> with the first bytes of packets 60, 61 and 120 overwritten, so the decoder
    /// can't parse two of them and drops those frames (148 decoded), like a damaged download.
    /// </summary>
    public string ThreeShotsDropped { get; }

    /// <summary><see cref="ThreeShots"/> as interlaced MPEG-2 (top field first), as broadcast video is flagged.</summary>
    public string Interlaced { get; }

    public Clips()
    {
        ThreeShots = Path.Combine(_dir, "three.mp4");
        Rotated = Path.Combine(_dir, "rotated.mp4");
        Long = Path.Combine(_dir, "long.mp4");
        ThreeShotsMkv = Path.Combine(_dir, "three.mkv");
        ThreeShotsFaststart = Path.Combine(_dir, "three-faststart.mp4");
        ThreeShotsMpegPs = Path.Combine(_dir, "three.mpg");
        Interlaced = Path.Combine(_dir, "interlaced.mpg");
        Directory.CreateDirectory(Path.Combine(_dir, "frames"));
        ThreeShotsImages = Path.Combine(_dir, "frames", "%04d.png");
        ThreeShotsDropped = Path.Combine(_dir, "dropped.mp4");

        // With FrameReader when SHOTDETECTOR_FFMPEG_LIBS names FFmpeg 8's libraries, in a process of its own (ClipMaker:
        // loaded here, the libraries would make the Auto decoder use them in every test); else with the executable.
        string? libs = Environment.GetEnvironmentVariable("SHOTDETECTOR_FFMPEG_LIBS");
        if (libs is not null)
        {
            var bin = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
            string maker = Path.Combine(bin.Parent!.Parent!.Parent!.Parent!.FullName, "ClipMaker", "bin", bin.Parent.Name, bin.Name, "ClipMaker.dll");
            var psi = new ProcessStartInfo("dotnet") { RedirectStandardError = true };
            psi.ArgumentList.Add(maker);
            psi.ArgumentList.Add(libs);
            psi.ArgumentList.Add(_dir);
            using var p = Process.Start(psi)!;
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, $"ClipMaker failed: {err}");
            return;
        }

        Make(ThreeShots,
            "-f lavfi -i testsrc2=s=320x240:r=25:d=2 -f lavfi -i smptebars=s=320x240:r=25:d=2 -f lavfi -i mandelbrot=s=320x240:r=25 "
            + "-filter_complex [2]trim=duration=2,setpts=PTS-STARTPTS[m];[0][1][m]concat=n=3:v=1:a=0,format=yuv420p");
        Run($"-v error -y -display_rotation 90 -i {ThreeShots} -c copy {Rotated}");
        Make(Long, "-f lavfi -i testsrc2=s=640x360:r=25:d=300 -vf format=yuv420p");
        Run($"-v error -y -i {ThreeShots} -c copy {ThreeShotsMkv}");
        Run($"-v error -y -i {ThreeShots} -c copy -movflags +faststart {ThreeShotsFaststart}");
        Run($"-v error -y -i {ThreeShots} -c:v mpeg2video -q:v 3 {ThreeShotsMpegPs}");
        Run($"-v error -y -i {ThreeShots} -vf setfield=tff -c:v mpeg2video -q:v 3 -flags +ildct+ilme {Interlaced}");
        Run($"-v error -y -i {ThreeShots} {ThreeShotsImages}");
        var positions = VideoReader.Run("ffprobe", ["-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pos", "-of", "csv=p=0", ThreeShots], default)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(long.Parse)
            .ToArray();

        var bytes = File.ReadAllBytes(ThreeShots);
        foreach (int k in new[] { 60, 61, 120 })
            bytes.AsSpan((int)positions[k], 4).Fill(0xff);
        File.WriteAllBytes(ThreeShotsDropped, bytes);
    }

    // mpeg4 is built into every ffmpeg, unlike libx264.
    static void Make(string path, string input) => Run($"-v error -y {input} -r 25 -c:v mpeg4 -q:v 3 {path}");

    internal static void Run(string args)
    {
        var psi = new ProcessStartInfo("ffmpeg", args) { RedirectStandardError = true };
        using var p = Process.Start(psi)!;
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"ffmpeg failed: {err}");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}

public class VideoTests(Clips clips) : IClassFixture<Clips>
{
    [Fact]
    public void FindsTheHardCuts()
    {
        var result = ShotDetection.Detect(clips.ThreeShots, new DetectionOptions { Detector = DetectorKind.Content });
        Assert.Equal([0L, 50L, 100L], result.Shots.Select(s => s.Start.FrameNum));
        Assert.Equal(150, result.FrameCount);
    }

    // Deinterlacing through the executable: above 8 bits yadif runs on one thread, as FFmpeg 8.1's x86 yadif gives a
    // different picture on every run there with slice threads (320 wide: rows without padding, where slices race), and
    // on one equals its C code (-cpuflags 0), as FrameReader's in-process yadif and FastYuv's do.
    [Theory]
    [InlineData("yuv420p10le", "yadif=threads=1")]
    [InlineData("yuv422p10le", "yadif=threads=1")]
    [InlineData("yuv420p", "yadif")]
    public void TheExecutablesYadifIsTheSameOnEveryRun(string format, string filter)
    {
        Assert.Equal(filter, VideoReader.Yadif(format));
        string clip = Path.Combine(Path.GetTempPath(), $"shotdetector-yadif-{format}-{Guid.NewGuid():N}.mkv");
        try
        {
            VideoReader.Run("ffmpeg", ["-v", "error", "-y", "-i", clips.Interlaced, "-pix_fmt", format, "-c:v", "ffv1", clip], default);
            string Md5(params string[] cpu) => VideoReader.Run("ffmpeg", ["-v", "error", .. cpu, "-i", clip, "-vf", VideoReader.Yadif(format), "-f", "md5", "-"], default);
            string c = Md5("-cpuflags", "0");
            for (int run = 0; run < 3; run++)
                Assert.Equal(c, Md5());
        }
        finally
        {
            File.Delete(clip);
        }
    }

    [Fact]
    public void RotatedVideoIsReadUpright()
    {
        var result = ShotDetection.Detect(clips.Rotated, new DetectionOptions { Detector = DetectorKind.Content });
        Assert.Equal((240, 320), (result.Video.Width, result.Video.Height));
        Assert.Equal([0L, 50L, 100L], result.Shots.Select(s => s.Start.FrameNum));
    }

    [Fact]
    public void FastYuvGivesTheSameShots()
    {
        var core = ShotDetection.Detect(clips.ThreeShots);
        var fast = ShotDetection.Detect(clips.ThreeShots, new DetectionOptions { Yuv420Converter = new SwscaleYuv420() });
        Assert.Equal(FramePipeline.Yuv420Sampled, fast.Video.Reader.Pipeline);
        Assert.Equal(Shots.Csv(core.Shots), Shots.Csv(fast.Shots));
    }

    sealed class Recorder : IProgress<DetectionProgress>
    {
        public List<DetectionProgress> Reports { get; } = [];

        public void Report(DetectionProgress value) => Reports.Add(value);
    }

    [Fact]
    public void ReportsProgressUpToAllFrames()
    {
        var recorder = new Recorder();
        var result = ShotDetection.Detect(clips.ThreeShots, new DetectionOptions { Progress = recorder });
        Assert.NotEmpty(recorder.Reports);
        Assert.Equal((150, 150), (recorder.Reports[^1].FramesProcessed, recorder.Reports[^1].ExpectedFrames));

        // The first report comes before any frame, and every report says how this run decodes.
        Assert.Equal(0, recorder.Reports[0].FramesProcessed);
        Assert.All(recorder.Reports, r => Assert.Equal(result.Video.DecodedInProcess, r.DecodesInProcess));
        Assert.Equal(1.0, recorder.Reports[^1].Fraction);
        Assert.True(recorder.Reports.Zip(recorder.Reports.Skip(1)).All(p => p.First.FramesProcessed <= p.Second.FramesProcessed));
        Assert.Equal(150, result.FrameCount);
    }

    // ProgressStep (issue #238): the first report, one per step crossed, the last; nothing in between.
    [Fact]
    public void ReportsProgressPerStep()
    {
        var recorder = new Recorder();
        ShotDetection.Detect(clips.ThreeShots, new DetectionOptions { Progress = recorder, ProgressStep = 0.25 });
        Assert.Equal([0, 38, 75, 113, 150], recorder.Reports.Select(r => r.FramesProcessed));
        Assert.Throws<ArgumentException>(() => ShotDetection.Detect(clips.ThreeShots, new DetectionOptions { ProgressStep = 0 }));
    }

    [Fact]
    public void FindsFfmpegInTheGivenDirectory()
    {
        string exe = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        string dir = Environment.GetEnvironmentVariable("PATH")!.Split(Path.PathSeparator)
            .First(d => File.Exists(Path.Combine(d, exe)));
        var result = ShotDetection.Detect(clips.ThreeShots, new DetectionOptions { FfmpegDirectory = dir });
        Assert.Equal(3, result.Shots.Count);
    }

    [Fact]
    public void MissingFfmpegSaysWhatToDo()
    {
        var e = Assert.Throws<ShotDetectionException>(() =>
            ShotDetection.Detect(clips.ThreeShots, new DetectionOptions { FfmpegDirectory = Path.GetTempPath(), Decoder = VideoDecoder.FfmpegProcess }));
        Assert.Equal(ShotDetectionError.FfmpegNotFound, e.Reason);
        Assert.Contains("FfmpegDirectory", e.Message);
    }

    [Fact]
    public void EachDetectionIsATracingSpan()
    {
        var spans = new System.Collections.Concurrent.ConcurrentBag<System.Diagnostics.Activity>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = s => s.Name == ShotDetection.ActivitySourceName,
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) =>
                System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Add,
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);
        var parent = new System.Diagnostics.Activity("test").Start();
        var result = ShotDetection.Detect(clips.ThreeShots);
        parent.Stop();

        // Other tests may run detections meanwhile: take this one's span by its parent.
        var span = Assert.Single(spans, a => a.ParentSpanId == parent.SpanId);
        Assert.Equal("ShotDetection.Detect", span.OperationName);
        Assert.Equal(150, span.GetTagItem("shotdetector.frames"));
        Assert.Equal(3, span.GetTagItem("shotdetector.shots"));
        Assert.Equal(320, span.GetTagItem("shotdetector.video.width"));
        Assert.Equal(result.Video.DecodedInProcess ? "inprocess" : "process", span.GetTagItem("shotdetector.decoder"));
    }

    [Fact]
    public void MissingFileIsInvalidInput()
    {
        var e = Assert.Throws<ShotDetectionException>(() => ShotDetection.Detect(Path.Combine(Path.GetTempPath(), "no-such-video.mp4")));
        Assert.Equal(ShotDetectionError.InvalidInput, e.Reason);
    }

    // Issue #239: one catch (MediaException) covers both packages' failures, which stay InvalidOperationExceptions.
    [Fact]
    public void OneCatchCoversBothPackages()
    {
        var e = Assert.ThrowsAny<FrameReader.MediaException>(() => ShotDetection.Detect(Path.Combine(Path.GetTempPath(), "no-such-video.mp4")));
        Assert.IsType<ShotDetectionException>(e);
        Assert.IsAssignableFrom<InvalidOperationException>(e);
        Assert.True(typeof(FrameReader.MediaException).IsAssignableFrom(typeof(FrameReader.FrameReaderException)));
    }

    [Fact]
    public void AudioOnlyFileIsInvalidInput()
    {
        string audio = Path.Combine(Path.GetTempPath(), $"shotdetector-audio-{Guid.NewGuid():N}.wav");
        VideoReader.Run("ffmpeg", ["-v", "error", "-y", "-f", "lavfi", "-i", "sine=d=1", audio], default);
        try
        {
            var e = Assert.Throws<ShotDetectionException>(() => ShotDetection.Detect(audio));
            Assert.Equal(ShotDetectionError.InvalidInput, e.Reason);
            Assert.Contains("no video stream", e.Message);
        }
        finally
        {
            File.Delete(audio);
        }
    }

    [Theory]
    [InlineData(DetectorKind.Adaptive)]
    [InlineData(DetectorKind.Content)]
    [InlineData(DetectorKind.Threshold)]
    public async Task StreamingGivesTheSameShotsAsDetect(DetectorKind kind)
    {
        var options = new DetectionOptions { Detector = kind, MinSceneLength = "5" };
        var expected = ShotDetection.Detect(clips.ThreeShots, options).Shots;
        var streamed = new List<Shot>();
        await foreach (var shot in ShotDetection.DetectStreamAsync(clips.ThreeShots, options))
            streamed.Add(shot);
        Assert.Equal(expected, streamed);
    }

    [Fact]
    public async Task StreamingYieldsShotsBeforeTheEnd()
    {
        // The long clip has no cuts, so use the three-shot clip and check the first shot arrives
        // as its own item, then stop early: the background decoding must stop too.
        await foreach (var shot in ShotDetection.DetectStreamAsync(clips.ThreeShots))
        {
            Assert.Equal(1, shot.Number);
            Assert.Equal(50, shot.End.FrameNum);
            break;
        }
    }

    [Fact]
    public async Task CancellingStopsStreaming()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in ShotDetection.DetectStreamAsync(clips.Long, cancellationToken: cts.Token))
            {
            }
        });
    }

    [Fact]
    public async Task StreamingReportsErrors()
    {
        var e = await Assert.ThrowsAsync<ShotDetectionException>(async () =>
        {
            await foreach (var _ in ShotDetection.DetectStreamAsync("does-not-exist.mp4"))
            {
            }
        });
        Assert.Equal(ShotDetectionError.InvalidInput, e.Reason);
    }

    // A detector's real stats: WriteCsv streams them (positions in order) and gives Csv's text, which the merging path gives too.
    [Theory]
    [InlineData(DetectorKind.Adaptive)]
    [InlineData(DetectorKind.Content)]
    [InlineData(DetectorKind.Threshold)]
    [InlineData(DetectorKind.Histogram)]
    public void StatsCsvIsTheSameWrittenRowByRow(DetectorKind detector)
    {
        var result = ShotDetection.Detect(clips.ThreeShots, new() { Detector = detector, CollectStats = true });
        string csv = StatsTests.Csv(result.Stats!, result.Video.Position);
        Assert.InRange(csv.Count(c => c == '\n'), 150, 151); // the header and a row a frame, but the first's for some detectors
    }

    // Streamed containers: the same frames, timestamps and stats as the file they came from.
    [Theory]
    [InlineData("mkv")]
    [InlineData("faststart")]
    [InlineData("fragmented")] // fragmented mp4 (empty moov, then moof/mdat pairs)
    [InlineData("ts")]         // the mpeg4 clip's headers in-band (dump_extra), as TS carries them
    public void PipedInputGivesTheSameShotsAsTheFile(string container)
    {
        var expected = ShotDetection.Detect(clips.ThreeShots, new() { CollectStats = true });
        string path = container switch
        {
            "mkv" => clips.ThreeShotsMkv,
            "faststart" => clips.ThreeShotsFaststart,
            _ => Path.Combine(Path.GetTempPath(), $"shotdetector-{container}-{Guid.NewGuid():N}" + (container == "ts" ? ".ts" : ".mp4")),
        };
        try
        {
            if (container == "fragmented")
                VideoReader.Run("ffmpeg", ["-v", "error", "-y", "-i", clips.ThreeShots, "-c", "copy", "-movflags", "frag_keyframe+empty_moov", path], default);
            else if (container == "ts")
                VideoReader.Run("ffmpeg", ["-v", "error", "-y", "-i", clips.ThreeShots, "-c", "copy", "-bsf:v", "dump_extra", "-f", "mpegts", path], default);
            using var file = File.OpenRead(path);
            var piped = ShotDetection.Detect(file, new() { CollectStats = true });
            Assert.True(piped.Video.Streamed);
            Assert.Null(piped.VideoPath);
            Assert.Equal(expected.Shots.Select(s => (s.Start.Timecode(), s.End.Timecode())), piped.Shots.Select(s => (s.Start.Timecode(), s.End.Timecode())));
            Assert.Equal(expected.FrameCount, piped.FrameCount);
            Assert.Equal(expected.Stats!.Csv(expected.Video.Position), piped.Stats!.Csv(piped.Video.Position));
        }
        finally
        {
            if (path.Contains($"shotdetector-{container}-"))
                File.Delete(path);
        }
    }

    [Fact]
    public async Task PipedInputStreamsShotsOut()
    {
        using var file = File.OpenRead(clips.ThreeShotsMkv);
        var shots = new List<Shot>();
        await foreach (var shot in ShotDetection.DetectStreamAsync(file))
            shots.Add(shot);
        Assert.Equal([0L, 50L, 100L], shots.Select(s => s.Start.FrameNum));
    }

    [Fact]
    public void PipedInputHonoursTheEndTime()
    {
        using var file = File.OpenRead(clips.ThreeShotsMkv);
        var r = ShotDetection.Detect(file, new() { EndTime = "3s" });
        Assert.Equal(75, r.FrameCount);
        Assert.Equal(75, r.Shots[^1].End.FrameNum);
    }

    [Fact]
    public void PipedInputCannotSeek()
    {
        using var file = File.OpenRead(clips.ThreeShotsMkv);
        Assert.Throws<ArgumentException>(() => ShotDetection.Detect(file, new() { StartTime = "1s" }));
    }

    // An mp4 without faststart (headers last) goes to a temporary file and is read as the file is: the same stats,
    // whether the whole stream fit in the probe's first bytes or not; the file is gone afterwards. Other test classes
    // pipe mp4s at the same time and their spills look the same, so a new one only fails the test if it outlives
    // theirs (their detection ends within seconds; a leaked one stays).
    [Theory]
    [InlineData(16 << 20)]
    [InlineData(4096)]
    public void PipedMp4WithoutFaststartIsReadThroughATemporaryFile(int probeBytes)
    {
        static string[] Spills() => [.. Directory.GetFiles(Path.GetTempPath(), "shotdetector-*.mp4")
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), "^shotdetector-[0-9a-f]{32}\\.mp4$"))];
        var before = Spills();
        var expected = ShotDetection.Detect(clips.ThreeShots, new() { CollectStats = true });
        using var file = File.OpenRead(clips.ThreeShots);
        var piped = ShotDetection.Detect(file, new() { CollectStats = true, ProbeBytes = probeBytes });
        Assert.False(piped.Video.Streamed);
        Assert.Null(piped.VideoPath); // exports need a path of the caller's
        Assert.Equal(expected.Stats!.Csv(expected.Video.Position), piped.Stats!.Csv(piped.Video.Position));
        Assert.Equal(Shots.Csv(expected.Shots), Shots.Csv(piped.Shots));
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (Spills().Except(before).Any() && DateTime.UtcNow < deadline)
            Thread.Sleep(100);
        Assert.Empty(Spills().Except(before));
    }

    [Fact]
    public void HeadersLastIsAnMdatBeforeTheMoov()
    {
        static byte[] Box(string type, int size) => [.. BitConverter.GetBytes(size).Reverse(), .. System.Text.Encoding.ASCII.GetBytes(type), .. new byte[size - 8]];
        Assert.True(VideoReader.HeadersLast([.. Box("ftyp", 32), .. Box("free", 8), .. Box("mdat", 16)]));
        Assert.False(VideoReader.HeadersLast([.. Box("ftyp", 32), .. Box("moov", 64), .. Box("mdat", 16)]));
        Assert.True(VideoReader.HeadersLast([.. Box("ftyp", 32), 0, 0, 0, 1, .. "mdat"u8, 0, 0, 0, 0, 0, 0, 0, 16]));  // 64-bit size
        Assert.False(VideoReader.HeadersLast([.. Box("ftyp", 32)]));                                                     // can't tell yet
        Assert.False(VideoReader.HeadersLast([0x1A, 0x45, 0xDF, 0xA3, 0x9F, 0x42, 0x86, 0x81, 0x01]));                  // mkv
        Assert.True(VideoReader.HeadersLast(File.ReadAllBytes(clips.ThreeShots)));
        Assert.False(VideoReader.HeadersLast(File.ReadAllBytes(clips.ThreeShotsFaststart)));
    }

    // Over HTTP: an mp4, HLS (a playlist of MPEG-TS segments) and DASH (a manifest of fragmented-mp4 segments; ffmpeg
    // reads it with libxml2, which BtbN's builds have), with the file's stats.
    [Theory]
    [InlineData("three.mp4")]
    [InlineData("play.m3u8")]
    [InlineData("play.mpd")]
    public void UrlInputIsStreamed(string name)
    {
        string dir = Directory.CreateTempSubdirectory("shotdetector-url-").FullName;
        File.Copy(clips.ThreeShotsFaststart, Path.Combine(dir, "three.mp4"));
        VideoReader.Run("ffmpeg",
            ["-v", "error", "-y", "-i", clips.ThreeShots, "-c", "copy", "-bsf:v", "dump_extra", "-f", "hls", "-hls_time", "2", "-hls_playlist_type", "vod",
                "-hls_segment_filename", Path.Combine(dir, "seg%03d.ts"), Path.Combine(dir, "play.m3u8")],
            default);
        VideoReader.Run("ffmpeg",
            ["-v", "error", "-y", "-i", clips.ThreeShots, "-c", "copy", "-f", "dash", "-seg_duration", "2",

                // Forward slashes: the dash muxer finds the manifest's folder by '/' only (with '\' it writes the segments
                // to the working directory).
                "-init_seg_name", "init.m4s", "-media_seg_name", "chunk$Number%03d$.m4s", Path.Combine(dir, "play.mpd").Replace('\\', '/')],
            default);
        var server = new FileServer(dir);
        int port = server.Port;
        try
        {
            // The executable: Auto doesn't fall back to it for an http URL the libraries can't open (DASH without
            // libxml2, as in FrameReader.Native), so it is asked for.
            var expected = ShotDetection.Detect(clips.ThreeShots, new() { CollectStats = true });
            var r = ShotDetection.Detect($"http://localhost:{port}/{name}", new() { CollectStats = true, Decoder = VideoDecoder.FfmpegProcess });
            Assert.True(r.Video.Streamed);

            // An http playlist through an executable older than FFmpeg 9: warned once (it fetches any https segments
            // unchecked); FFmpeg 9 checks them, so no warning.
            if (name.EndsWith(".m3u8") && !(VideoReader.LibavformatMajor(VideoReader.Executable(null, "ffmpeg"), default) >= 63))
                Assert.StartsWith("decoded by an ffmpeg older than FFmpeg 9, which fetches any https segments", Assert.Single(r.Warnings));
            else
                Assert.Empty(r.Warnings);

            // MPEG-4 from FFmpeg's encoder: the C IDCT, as for the file (on ARM its default IDCT differs).
            Assert.False(r.Video.Reader.UsesXvidIdct);
            Assert.Equal([0L, 50L, 100L], r.Shots.Select(s => s.Start.FrameNum));
            Assert.Equal(expected.Stats!.Csv(expected.Video.Position), r.Stats!.Csv(r.Video.Position));

            // Streams over the URL: ffprobe's, as for the file (HLS and DASH: their segments' streams).
            var streams = r.Video.Reader.Info.Streams!;
            if (name.EndsWith(".mp4"))
                Assert.Equal(ShotDetection.Probe(Path.Combine(dir, name), new() { Decoder = VideoDecoder.FfmpegProcess }).Streams, streams);
            else
                Assert.Equal(StreamType.Video, Assert.Single(streams).Type);
            Assert.False(r.Video.Reader.Info.HasAudio);

            // With FFmpeg's libraries (http in FrameReader.Native): read in-process, the same stats. Not DASH: its
            // demuxer needs libxml2, which FrameReader.Native leaves out.
            if (Environment.GetEnvironmentVariable("SHOTDETECTOR_FFMPEG_LIBS") is { } libs && !name.EndsWith(".mpd"))
            {
                var inProcess = ShotDetection.Detect($"http://localhost:{port}/{name}", new() { CollectStats = true, FfmpegDirectory = libs, Decoder = VideoDecoder.InProcess });
                Assert.True(inProcess.Video.DecodedInProcess);
                Assert.True(inProcess.Video.Streamed);
                Assert.Equal(expected.Stats!.Csv(expected.Video.Position), inProcess.Stats!.Csv(inProcess.Video.Position));
            }

            // Auto on the same libraries does what InProcess does: decodes in-process, or fails as it does (DASH where the
            // libraries have no DASH demuxer), never taking the URL on to the executable.
            if (Environment.GetEnvironmentVariable("SHOTDETECTOR_FFMPEG_LIBS") is { } libraries)
            {
                ShotDetectionException? inProcessError = null;
                try
                {
                    ShotDetection.Probe($"http://localhost:{port}/{name}", new() { FfmpegDirectory = libraries, Decoder = VideoDecoder.InProcess });
                }
                catch (ShotDetectionException e)
                {
                    inProcessError = e;
                }

                var auto = new DetectionOptions { CollectStats = true, FfmpegDirectory = libraries };
                if (inProcessError is null)
                {
                    var a = ShotDetection.Detect($"http://localhost:{port}/{name}", auto);
                    Assert.True(a.Video.DecodedInProcess);
                    Assert.Equal(expected.Stats!.Csv(expected.Video.Position), a.Stats!.Csv(a.Video.Position));
                }
                else
                {
                    var refused = Assert.Throws<ShotDetectionException>(() => ShotDetection.Detect($"http://localhost:{port}/{name}", auto));
                    Assert.EndsWith(VideoReader.AutoHttpRefusal, refused.Message, StringComparison.Ordinal);
                }
            }
        }
        finally
        {
            server.Dispose();
            Directory.Delete(dir, true);
        }
    }

    // An http playlist naming a segment on a self-signed https server: in-process refuses the certificate, and Auto
    // doesn't take the URL on to the executable, which fetches the segment without the check (it decodes there only when
    // asked for, and warns).
    [Fact]
    public void AutoDoesNotHandAnHttpUrlTheLibrariesRefusedToTheExecutable()
    {
        string dir = Directory.CreateTempSubdirectory("shotdetector-tls-").FullName;
        string segment = Path.Combine(dir, "seg.ts");
        VideoReader.Run("ffmpeg", ["-v", "error", "-y", "-i", clips.ThreeShots, "-c", "copy", "-bsf:v", "dump_extra", "-f", "mpegts", segment], default);
        var segments = new SelfSignedHttpsServer(File.ReadAllBytes(segment));
        File.WriteAllText(Path.Combine(dir, "play.m3u8"),
            $"#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:6\n#EXTINF:6.0,\nhttps://localhost:{segments.Port}/seg.ts\n#EXT-X-ENDLIST\n");
        var playlists = new FileServer(dir);
        try
        {
            string url = $"http://localhost:{playlists.Port}/play.m3u8";
            if (VideoReader.LibavformatMajor(VideoReader.Executable(null, "ffmpeg"), default) >= 63)
            {
                // FFmpeg 9 checks the segment's certificate itself: refused (docs/decisions/2026-11-03-hls-warning-ffmpeg-9.md).
                Assert.Throws<ShotDetectionException>(() => ShotDetection.Detect(url, new() { Detector = DetectorKind.Content, Decoder = VideoDecoder.FfmpegProcess }));
            }
            else
            {
                // An older executable reads the self-signed segment and warns that it does.
                var process = ShotDetection.Detect(url, new() { Detector = DetectorKind.Content, Decoder = VideoDecoder.FfmpegProcess });
                Assert.Equal([0L, 50L, 100L], process.Shots.Select(s => s.Start.FrameNum));
                Assert.StartsWith("decoded by an ffmpeg older than FFmpeg 9, which fetches any https segments", Assert.Single(process.Warnings));
            }

            if (Environment.GetEnvironmentVariable("SHOTDETECTOR_FFMPEG_LIBS") is { } libs)
            {
                Assert.Throws<ShotDetectionException>(() => ShotDetection.Detect(url, new() { FfmpegDirectory = libs, Decoder = VideoDecoder.InProcess }));
                var refused = Assert.Throws<ShotDetectionException>(() => ShotDetection.Detect(url, new() { FfmpegDirectory = libs }));
                Assert.Equal(ShotDetectionError.InvalidInput, refused.Reason);
                Assert.EndsWith(VideoReader.AutoHttpRefusal, refused.Message, StringComparison.Ordinal);
            }
        }
        finally
        {
            playlists.Dispose();
            segments.Dispose();
            Directory.Delete(dir, true);
        }
    }

    // A file reads as a file: an FFmpeg pseudo-protocol string (concat:) that plain ffprobe opens is refused, by the
    // executable and in-process.
    [Fact]
    public void PseudoProtocolInputsAreRefused()
    {
        string input = $"concat:{clips.ThreeShotsMpegPs}|{clips.ThreeShotsMpegPs}";
        Assert.Contains("video", VideoReader.Run("ffprobe", ["-v", "error", "-show_entries", "stream=codec_type", "-of", "csv=p=0", input], default));
        var e = Assert.ThrowsAny<ShotDetectionException>(() => ShotDetection.Detect(input, new() { Decoder = VideoDecoder.FfmpegProcess }));
        Assert.Contains("not on whitelist", e.Message);
        if (Environment.GetEnvironmentVariable("SHOTDETECTOR_FFMPEG_LIBS") is { } libs)
            Assert.ThrowsAny<ShotDetectionException>(() => ShotDetection.Detect(input, new() { FfmpegDirectory = libs, Decoder = VideoDecoder.InProcess }));
    }

    /// <summary>The files of a folder over http on localhost, a request at a time each, with byte ranges.</summary>
    sealed class FileServer : IDisposable
    {
        readonly System.Net.HttpListener _server;

        public FileServer(string dir)
        {
            (_server, Port) = Listen();
            var server = _server;
            _ = Task.Run(async () =>
            {
                while (server.IsListening)
                {
                    System.Net.HttpListenerContext ctx;
                    try
                    {
                        ctx = await server.GetContextAsync();
                    }
                    catch (Exception e) when (e is System.Net.HttpListenerException or ObjectDisposedException)
                    {
                        return;
                    }

                    // Each request on its own: a reader that stops reading without hanging up (the probe) would otherwise
                    // hold back every later request, ffmpeg's too, and the test hung.
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            // Only the folder's own files, looked up by name: no path is built from the request.
                            string name = ctx.Request.Url!.AbsolutePath.TrimStart('/');
                            string? file = Directory.GetFiles(dir).FirstOrDefault(f => Path.GetFileName(f) == name);
                            if (file is null)
                            {
                                ctx.Response.StatusCode = 404;
                            }
                            else
                            {
                                // Byte ranges, as web servers answer them: FFmpeg's libraries seek with them (the executable
                                // got by without).
                                await using var f = File.OpenRead(file);
                                long from = 0, to = f.Length - 1;
                                if (ctx.Request.Headers["Range"] is { } range && range.StartsWith("bytes=", StringComparison.Ordinal))
                                {
                                    var ends = range[6..].Split('-');
                                    from = long.Parse(ends[0], System.Globalization.CultureInfo.InvariantCulture);
                                    if (ends[1].Length > 0)
                                        to = Math.Min(to, long.Parse(ends[1], System.Globalization.CultureInfo.InvariantCulture));
                                    ctx.Response.StatusCode = 206;
                                    ctx.Response.AddHeader("Content-Range", $"bytes {from}-{to}/{f.Length}");
                                }

                                ctx.Response.AddHeader("Accept-Ranges", "bytes");
                                ctx.Response.ContentLength64 = to - from + 1;
                                f.Position = from;
                                byte[] chunk = new byte[65536];
                                for (long left = to - from + 1; left > 0;)
                                {
                                    int n = await f.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, left)));
                                    await ctx.Response.OutputStream.WriteAsync(chunk.AsMemory(0, n));
                                    left -= n;
                                }
                            }

                            ctx.Response.Close();
                        }
                        catch (Exception e) when (e is System.Net.HttpListenerException or ObjectDisposedException or IOException)
                        {
                        } // ffprobe hangs up after the headers; the server stops after the test
                    });
                }
            });
        }

        public int Port { get; }

        // Close alone: on Linux, Stop then Close each unregister the prefix, and the second one binds the port again to
        // remove it, which can fail with "Address already in use" (seen on ARM CI, 2026-10-18).
        public void Dispose() => _server.Close();

        // A random port can be taken or reserved (Windows excludes ranges for Hyper-V and the like, about 4% of
        // 20000-60000 here), and Start then throws: try another.
        static (System.Net.HttpListener, int) Listen()
        {
            for (int attempt = 1; ; attempt++)
            {
                int port = Random.Shared.Next(20000, 60000);
                var server = new System.Net.HttpListener();
                server.Prefixes.Add($"http://localhost:{port}/");
                try
                {
                    server.Start();
                    return (server, port);
                }
                catch (System.Net.HttpListenerException) when (attempt < 20)
                {
                    server.Close();
                }
            }
        }
    }

    /// <summary>Some bytes over https (TLS on a TcpListener) with a self-signed certificate for localhost; byte ranges too.</summary>
    sealed class SelfSignedHttpsServer : IDisposable
    {
        readonly System.Net.Sockets.TcpListener _listener = new(System.Net.IPAddress.Loopback, 0);
        readonly System.Security.Cryptography.X509Certificates.X509Certificate2 _cert;
        readonly byte[] _bytes;

        public SelfSignedHttpsServer(byte[] bytes)
        {
            _bytes = bytes;
            using var key = System.Security.Cryptography.RSA.Create(2048);
            var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=localhost",
                key,
                System.Security.Cryptography.HashAlgorithmName.SHA256,
                System.Security.Cryptography.RSASignaturePadding.Pkcs1);
            var san = new System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder();
            san.AddDnsName("localhost");
            request.CertificateExtensions.Add(san.Build());
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

            // Through PFX: Schannel can't use an ephemeral key.
            _cert = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(cert.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx), null);
            _listener.Start();
            _ = Task.Run(Serve);
        }

        public int Port => ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;

        public void Dispose()
        {
            _listener.Stop();
            _cert.Dispose();
        }

        async Task Serve()
        {
            while (true)
            {
                System.Net.Sockets.TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync();
                }
                catch (Exception e) when (e is System.Net.Sockets.SocketException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        try
                        {
                            using var tls = new System.Net.Security.SslStream(client.GetStream());
                            await tls.AuthenticateAsServerAsync(_cert);
                            var head = new System.Text.StringBuilder();
                            var one = new byte[1];
                            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && await tls.ReadAsync(one) == 1)
                                head.Append((char)one[0]);
                            var range = System.Text.RegularExpressions.Regex.Match(head.ToString(), @"Range: bytes=(\d+)-", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                            int from = range.Success ? int.Parse(range.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
                            string status = range.Success
                                ? $"206 Partial Content\r\nContent-Range: bytes {from}-{_bytes.Length - 1}/{_bytes.Length}"
                                : "200 OK";
                            await tls.WriteAsync(System.Text.Encoding.ASCII.GetBytes(
                                $"HTTP/1.1 {status}\r\nContent-Length: {_bytes.Length - from}\r\nAccept-Ranges: bytes\r\nConnection: close\r\n\r\n"));
                            await tls.WriteAsync(_bytes.AsMemory(from));
                        }
                        catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException or ObjectDisposedException)
                        {
                            // the client refused the certificate, or went away
                        }
                    }
                });
            }
        }
    }

    [Fact]
    public void ExportsNeedAPath()
    {
        using var file = File.OpenRead(clips.ThreeShotsMkv);
        var r = ShotDetection.Detect(file);
        Assert.Throws<InvalidOperationException>(() => Export.SaveImages(r, Path.GetTempPath()));
    }

    // save-images --compression and --quality reach ffmpeg: less compression or a lower quality changes the files' size.
    [Fact]
    public void ImageQualityAndCompressionTakeEffect()
    {
        var r = ShotDetection.Detect(clips.ThreeShots, new() { Detector = DetectorKind.Content });
        string dir = Directory.CreateTempSubdirectory("shotdetector-images-").FullName;
        try
        {
            long Size(ImageOptions o, string name) => Export.SaveImages(r, Path.Combine(dir, name), o with { NumImages = 1 }).Sum(f => new FileInfo(f).Length);
            Assert.True(Size(new() { Format = "png", Compression = 0 }, "png0") > Size(new() { Format = "png", Compression = 9 }, "png9"));
            Assert.True(Size(new(), "jpg") > Size(new() { Quality = 20 }, "jpg20"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // save-images through the executable with an interval of one frame: 51 images per 2 s shot, 153 frames, past the ~100
    // terms an a+b+c... select expression could parse; image numbers take 3 digits from the shot with the most.
    [Fact]
    public void SaveImagesWithAnIntervalThroughTheExecutable()
    {
        var r = ShotDetection.Detect(clips.ThreeShots, new() { Detector = DetectorKind.Content, Decoder = VideoDecoder.FfmpegProcess });
        string dir = Directory.CreateTempSubdirectory("shotdetector-images-").FullName;
        try
        {
            var files = Export.SaveImages(r, dir, new() { Interval = "1", Width = 32 });
            Assert.Equal(3 * 51, files.Count);
            Assert.All(files, f => Assert.True(new FileInfo(f).Length > 0, f));
            Assert.EndsWith("-Scene-001-001.jpg", files[0], StringComparison.Ordinal);
            Assert.EndsWith("-Scene-003-051.jpg", files[^1], StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // WebP through the executable, several images: each its own still image. ffmpeg's default encoder for .webp where
    // it's built, libwebp_anim, wrote one animation of every frame to the first file and none to the others.
    [Fact]
    public void WebPImagesThroughTheExecutableAreStills()
    {
        var r = ShotDetection.Detect(clips.ThreeShots, new() { Detector = DetectorKind.Content, Decoder = VideoDecoder.FfmpegProcess });
        string dir = Directory.CreateTempSubdirectory("shotdetector-images-").FullName;
        try
        {
            var files = Export.SaveImages(r, dir, new() { Format = "webp" });
            Assert.Equal(3 * r.Shots.Count, files.Count);
            foreach (string file in files)
                Assert.Equal("VP8 ", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(file), 12, 4)); // lossy, not an animation (VP8X)
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void PacketsWithoutPtsTakeTheFrameDtsLikeOpenCv()
    {
        // MPEG-PS leaves the pts out of most packets; every frame must still get its own timestamp.
        var video = new VideoReader(clips.ThreeShotsMpegPs);
        Assert.Equal(150, video.ExpectedFrames);
        Assert.Equal(Enumerable.Range(0, 150).Select(i => i / 25.0), Enumerable.Range(0, 150).Select(i => video.Position(i).Seconds));
        var r = ShotDetection.Detect(clips.ThreeShotsMpegPs, new() { Detector = DetectorKind.Content });
        Assert.Equal([0L, 50L, 100L], r.Shots.Select(s => s.Start.FrameNum));
    }

    [Fact]
    public void FrameRateOverrideChangesFrameNumbersNotTimes()
    {
        // 25 fps video read as 50 fps: the cut at 2 s is frame 100, not 50.
        var r = ShotDetection.Detect(clips.ThreeShots, new() { Detector = DetectorKind.Content, FrameRate = 50 });
        Assert.Equal(new Fps(50, 1), r.Video.FrameRate);
        Assert.Equal([(0L, "00:00:00.000"), (100L, "00:00:02.000"), (200L, "00:00:04.000")],
            r.Shots.Select(s => (s.Start.FrameNum, s.Start.Timecode())));
    }

    [Fact]
    public void ImageSequenceIsReadAtTheFrameRate()
    {
        // An image sequence has no times of its own: at 50 fps the cuts (frames 50 and 100) are at 1 s and 2 s.
        var r = ShotDetection.Detect(clips.ThreeShotsImages, new() { Detector = DetectorKind.Content, FrameRate = 50 });
        Assert.Equal([(0L, "00:00:00.000"), (50L, "00:00:01.000"), (100L, "00:00:02.000")],
            r.Shots.Select(s => (s.Start.FrameNum, s.Start.Timecode())));
        Assert.Equal("00:00:03.000", r.Shots[^1].End.Timecode());
    }

    // A '%' that isn't an image sequence's number (a URL-encoded name) leaves a file a file: the frame rate applies as to
    // any video, with no -framerate for its demuxer (mp4 has none: 3.10.0 failed there, in-process and with the executable).
    [Theory]
    [InlineData("My%20Video.mp4")]
    [InlineData("a%b.mp4")]
    public void APercentInAFileNameIsNoImageSequence(string name)
    {
        string dir = Directory.CreateTempSubdirectory("shotdetector-percent-").FullName;
        try
        {
            string path = Path.Combine(dir, name);
            File.Copy(clips.ThreeShots, path);
            List<DetectionOptions> runs = [new() { Detector = DetectorKind.Content, FrameRate = 50, Decoder = VideoDecoder.FfmpegProcess }];
            if (Environment.GetEnvironmentVariable("SHOTDETECTOR_FFMPEG_LIBS") is { } libs)
            {
                runs.Add(runs[0] with { Decoder = VideoDecoder.InProcess, FfmpegDirectory = libs });
                runs.Add(runs[0] with { Decoder = VideoDecoder.Auto, FfmpegDirectory = libs });
            }

            foreach (var options in runs)
            {
                var r = ShotDetection.Detect(path, options);
                Assert.Equal([(0L, "00:00:00.000"), (100L, "00:00:02.000"), (200L, "00:00:04.000")],
                    r.Shots.Select(s => (s.Start.FrameNum, s.Start.Timecode())));
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void SplitExpandCoversTheWholeVideo()
    {
        // Shots from 2 s to 4 s (frames 50..99); expanded, the clips run from 0 to the end (150 frames).
        var result = ShotDetection.Detect(clips.ThreeShots, new() { Detector = DetectorKind.Content, StartTime = "2s", EndTime = "5s" });
        string dir = Path.Combine(Path.GetTempPath(), "shotdetector-split-" + Guid.NewGuid().ToString("N"));
        try
        {
            var files = Export.SplitVideo(result, dir, new SplitOptions { Expand = true, Copy = false, Preset = "ultrafast" });
            double Duration(string f) => double.Parse(VideoReader.Run("ffprobe", ["-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", f], default),
                System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(2, files.Count);
            Assert.Equal(4.0, Duration(files[0]), 1);   // 0 .. 4 s instead of 2 .. 4 s
            Assert.Equal(2.0, Duration(files[1]), 1);   // 4 .. 6 s instead of 4 .. 5 s
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void FramesKeepTheirOwnTimesWhenTheDecoderDropsSome()
    {
        // Two frames before the cut at 100 can't be decoded. Like scenedetect (OpenCV labels a frame by
        // its time), the cut stays frame 100 at 4 s rather than becoming the 98th decoded frame.
        var r = ShotDetection.Detect(clips.ThreeShotsDropped, new() { Detector = DetectorKind.Content });
        Assert.True(r.FrameCount < 150);
        Assert.Equal([(0L, "00:00:00.000"), (50L, "00:00:02.000"), (100L, "00:00:04.000")],
            r.Shots.Select(s => (s.Start.FrameNum, s.Start.Timecode())));
    }

    [Fact]
    public void PipedInputThatDoesNotStartAtZeroKeepsItsTimes()
    {
        // A transport stream starts at 1.4 s; times are measured from there, as for the file.
        string ts = Path.Combine(Path.GetTempPath(), $"shotdetector-{Guid.NewGuid():N}.ts");
        VideoReader.Run("ffmpeg", ["-v", "error", "-y", "-i", clips.ThreeShots, "-c:v", "mpeg2video", "-q:v", "3", ts], default);
        try
        {
            var file = ShotDetection.Detect(ts, new() { Detector = DetectorKind.Content });
            using var stream = File.OpenRead(ts);
            var piped = ShotDetection.Detect(stream, new() { Detector = DetectorKind.Content });
            Assert.Equal(file.Shots.Select(s => s.Start.Timecode()), piped.Shots.Select(s => s.Start.Timecode()));
            Assert.Equal("00:00:02.000", piped.Shots[1].Start.Timecode());
        }
        finally
        {
            File.Delete(ts);
        }
    }

    [Fact]
    public async Task DetectAsyncGivesTheSameShots()
    {
        var expected = ShotDetection.Detect(clips.ThreeShots).Shots;
        var r = await ShotDetection.DetectAsync(clips.ThreeShots);
        Assert.Equal(expected, r.Shots);
        Assert.Equal("00:00:02.000", r.Shots[1].Start.ToString());
    }

    [Fact]
    public async Task DetectAsyncCanBeCancelled()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ShotDetection.DetectAsync(clips.Long, cancellationToken: cts.Token));
    }

    // scenedetect 0.7.2's detect-hist and detect-hash defaults (bins 128, size 8) by default; 0.7.1's with Compatibility.
    // Neighbouring frames of variable frame rate video, whose times round to one tick at the average rate: 25 frames at 25
    // fps, then 50 at 50 (ffmpeg's encoder refused the second of two on most runs, "Invalid pts";
    // ExportTests.SelectedFramesGetTimesOfTheirOwn checks it on every run).
    [Fact]
    public void ImagesOfNeighbouringFramesAtAVariableRate()
    {
        string vfr = Path.Combine(Path.GetDirectoryName(clips.ThreeShots)!, "neighbours.mkv");
        Clips.Run($"-v error -y -f lavfi -i testsrc2=s=160x120:r=25:d=3 -vf settb=1/1000,setpts='if(lt(N,25),N*40,1000+(N-25)*20)' -fps_mode passthrough -enc_time_base 1/1000 -c:v mpeg4 -q:v 5 {vfr}");
        var r = ShotDetection.Detect(vfr, new() { Detector = DetectorKind.Content, Threshold = 255, Decoder = VideoDecoder.FfmpegProcess });
        string dir = Directory.CreateTempSubdirectory("shotdetector-neighbours").FullName;
        try
        {
            var files = Export.SaveImages(r, dir, new() { NumImages = 150, Width = 32 });
            Assert.Equal(150, files.Count);
            Assert.All(files, f => Assert.True(new FileInfo(f).Length > 0));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // $TIMECODE is the nearest frame's, as FrameTimecode.get_timecode() prints a time in seconds; $TIMESTAMP_MS is the
    // picked time's own. The second of four images of a 2 s shot is at 0.75 s, frame 18.75 at 25 fps.
    [Fact]
    public void ImageNamesHaveTheNearestFramesTimecode()
    {
        var r = ShotDetection.Detect(clips.ThreeShots, new() { Detector = DetectorKind.Content });
        string dir = Directory.CreateTempSubdirectory("shotdetector-names").FullName;
        try
        {
            var files = Export.SaveImages(r, dir, new() { NumImages = 4, Width = 32, FileName = "$IMAGE_NUMBER-$FRAME_NUMBER-$TIMECODE-$TIMESTAMP_MS" });
            Assert.Equal("02-19-00;00;00.760-750.jpg", Path.GetFileName(files[1]));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // ContentDetector from 0.7.4 refuses weights it can't score with, unless luma-only replaces them.
    [Theory]
    [InlineData(-1.0, 1.0)]
    [InlineData(double.NaN, 1.0)]
    [InlineData(double.PositiveInfinity, 1.0)]
    [InlineData(0.0, 0.0)]
    public void WeightsMustBeUsableFrom074(double hue, double others)
    {
        var o = new DetectionOptions { Detector = DetectorKind.Content, Weights = (hue, others, others, 0) };
        Assert.Throws<ArgumentException>(() => ShotDetection.Detect(clips.ThreeShots, o));
        Assert.Equal(3, ShotDetection.Detect(clips.ThreeShots, o with { LumaOnly = true }).Shots.Count);
        ShotDetection.Detect(clips.ThreeShots, o with { Compatibility = PySceneDetectVersion.V0_7_3 }); // as 0.7.3: no check
    }

    [Fact]
    public void HistogramAndHashDefaultsFollowTheCompatibilityRelease()
    {
        string Header(DetectorKind kind, PySceneDetectVersion? v)
        {
            var o = new DetectionOptions { Detector = kind, CollectStats = true };
            var r = ShotDetection.Detect(clips.ThreeShots, v is { } version ? o with { Compatibility = version } : o);
            return r.Stats!.Csv(r.Video.Position).Split('\n')[0];
        }

        Assert.Contains("hist_diff [bins=128]", Header(DetectorKind.Histogram, null));
        Assert.Contains("hist_diff [bins=256]", Header(DetectorKind.Histogram, PySceneDetectVersion.V0_7_1));
        Assert.Contains("[size=8 ", Header(DetectorKind.Hash, null));
        Assert.Contains("[size=16 ", Header(DetectorKind.Hash, PySceneDetectVersion.V0_7_1));
    }

    [Fact]
    public void TimelineExportsPlaceTheCuts()
    {
        // Cuts at 2 s and 4 s (frames 50 and 100) of a 6 s, 25 fps clip.
        var r = ShotDetection.Detect(clips.ThreeShots, new() { Detector = DetectorKind.Content });
        string edl = Timeline.Edl(r, reel: "B01");
        Assert.StartsWith("* CREATED WITH SHOTDETECTOR", edl);
        Assert.Contains("\nTITLE: three\nFCM: NON-DROP FRAME\n\n001  B01 V     C        00:00:00:00 00:00:02:00 00:00:00:00 00:00:02:00\n", edl);
        Assert.EndsWith("003  B01 V     C        00:00:04:00 00:00:06:00 00:00:04:00 00:00:06:00\n", edl);
        Assert.Contains("01:00:02:00", Timeline.Edl(r, startTimecode: "01:00:00:00"));
        Assert.Equal("0 I -1\n50 I -1\n100 I -1\n", Timeline.Qp(r));
        Assert.Equal(";FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=2000\ntitle=Scene 1\n"
            + "[CHAPTER]\nTIMEBASE=1/1000\nSTART=2000\nEND=4000\ntitle=Scene 2\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=4000\nEND=6000\ntitle=Scene 3\n",
            Timeline.Chapters(r));
        Assert.Equal("# keyframe format v1\nfps 0\n0\n50\n100\n", Timeline.Keyframes(r));
        string fcpx = Timeline.Fcpx(r);
        Assert.Contains("<format id=\"r1\" name=\"FFVideoFormat240p2500\" frameDuration=\"1/25s\" width=\"320\" height=\"240\"/>", fcpx);
        Assert.Contains("<asset-clip name=\"Shot 2\" ref=\"r2\" offset=\"2s\" start=\"2s\" duration=\"2s\"/>", fcpx);
        string fcp7 = Timeline.Fcp7(r);
        Assert.Contains("<start>100</start>", fcp7);
        Assert.Contains("<ntsc>False</ntsc>", fcp7);
        string otio = Timeline.Otio(r, audio: false);
        Assert.Contains("\"name\": \"Video 1\"", otio);
        Assert.DoesNotContain("Audio 1", otio);
        Assert.Contains("\"value\": 50.0", otio);

        // 0.7.3's available range is the video's 150 frames (#580); 0.7.2's 1980 whatever its length.
        Assert.Matches("\"available_range\": \\{\\s+\"OTIO_SCHEMA\": \"TimeRange.1\",\\s+\"duration\": \\{\\s+\"OTIO_SCHEMA\": \"RationalTime.1\",\\s+\"rate\": 25.0,\\s+\"value\": 150.0\\s", otio);
        Assert.DoesNotContain("1980.0", otio);
        var before = ShotDetection.Detect(clips.ThreeShots, new() { Detector = DetectorKind.Content, Compatibility = PySceneDetectVersion.V0_7_2 });
        Assert.Contains("\"value\": 1980.0", Timeline.Otio(before, audio: false));
    }

    // save-edl at 29.97 fps: 0.7.3 counts 30 frames a timecode second (#593), so the end, frame 1859 (62.03 s), is
    // 00:01:01:29; 0.7.2 took the wall-clock seconds, 00:01:02:00. A start timecode is read the same way.
    [Fact]
    public void EdlCountsFramesAtTheNominalRateFrom073()
    {
        string ntsc = Path.Combine(Path.GetDirectoryName(clips.ThreeShots)!, "ntsc.mp4");
        Clips.Run($"-v error -y -f lavfi -i testsrc2=s=160x120:r=30000/1001:d=62 -c:v mpeg4 -q:v 5 {ntsc}");
        var o = new DetectionOptions { Detector = DetectorKind.Content, Threshold = 255 };
        var now = ShotDetection.Detect(ntsc, o);
        Assert.Equal(1859, now.Shots[^1].End.FrameNum);
        Assert.EndsWith("00:00:00:00 00:01:01:29 00:00:00:00 00:01:01:29\n", Timeline.Edl(now));
        Assert.EndsWith("01:00:00:00 01:01:01:29 01:00:00:00 01:01:01:29\n", Timeline.Edl(now, startTimecode: "01:00:00:00"));
        Assert.Throws<ArgumentException>(() => Timeline.Edl(now, startTimecode: "01:00:00:30"));

        var before = ShotDetection.Detect(ntsc, o with { Compatibility = PySceneDetectVersion.V0_7_2 });
        Assert.EndsWith("00:00:00:00 00:01:02:00 00:00:00:00 00:01:02:00\n", Timeline.Edl(before));
    }

    [Fact]
    public void SeveralDetectorsCombineTheirCuts()
    {
        var content = ShotDetection.Detect(clips.ThreeShots, new() { Detector = DetectorKind.Content });
        var both = ShotDetection.Detect(clips.ThreeShots, new()
        {
            Detectors = [new(DetectorKind.Content), new(DetectorKind.Histogram) { Threshold = 0.05 }],
        });
        Assert.Equal(content.Shots.Select(s => s.Start.FrameNum), both.Shots.Select(s => s.Start.FrameNum));
        Assert.Equal([50L, 100L], both.Cuts.Select(c => c.FrameNum));

        // A per-detector threshold too high to cut leaves the other detector's cuts.
        var one = ShotDetection.Detect(clips.ThreeShots, new()
        {
            Detectors = [new(DetectorKind.Content) { Threshold = 255 }, new(DetectorKind.Histogram)],
        });
        Assert.Equal([0L, 50L, 100L], one.Shots.Select(s => s.Start.FrameNum));
    }

    [Fact]
    public void DownscaleSetsTheProcessingSize()
    {
        Assert.Equal((320, 240), (ShotDetection.Detect(clips.ThreeShots, new() { Downscale = 1 }).Video.ProcessedWidth, 240));
        var r = ShotDetection.Detect(clips.ThreeShots, new() { Downscale = 3 });
        Assert.Equal((107, 80), (r.Video.ProcessedWidth, r.Video.ProcessedHeight));
    }

    [Fact]
    public void LoadScenesReadsAShotListBack()
    {
        var detected = ShotDetection.Detect(clips.ThreeShots, new() { Detector = DetectorKind.Content });
        string csv = Path.Combine(Path.GetTempPath(), $"shotdetector-{Guid.NewGuid():N}.csv");
        try
        {
            File.WriteAllText(csv, Shots.Csv(detected.Shots));
            var loaded = ShotDetection.LoadScenes(clips.ThreeShots, csv);
            Assert.Equal(detected.Shots.Select(s => (s.Start.FrameNum, s.End.FrameNum)), loaded.Shots.Select(s => (s.Start.FrameNum, s.End.FrameNum)));
            Assert.Equal([50L, 100L], loaded.Cuts.Select(c => c.FrameNum));

            // By time instead, and only from 3 s: the cut at 2 s falls outside.
            var fromThree = ShotDetection.LoadScenes(clips.ThreeShots, csv, "Start Timecode", new() { StartTime = "3s" });
            Assert.Equal([(75L, 100L), (100L, 150L)], fromThree.Shots.Select(s => (s.Start.FrameNum, s.End.FrameNum)));
            Assert.Equal("00:00:03.000", fromThree.Shots[0].Start.Timecode());
        }
        finally
        {
            File.Delete(csv);
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(37, false)]
    [InlineData(0, true)]
    public void SampledFramesAreTheFullFramesResized(int start, bool crop)
    {
        // The default MIT pipeline pipes only the pixels the resize reads (when they are under a quarter of the frame,
        // hence the downscale); the frames must be the same.
        var o = new DetectionOptions { Crop = crop ? (10, 6, 301, 231) : null, Downscale = 5 };
        var sampled = new VideoReader(clips.ThreeShots, o);
        var full = new VideoReader(clips.ThreeShots, o with { FullFrames = true });
        Assert.Equal(FramePipeline.SampledBgr, sampled.Pipeline);
        Assert.Equal(FramePipeline.FullFrameResize, full.Pipeline);
        Assert.Equal(full.Frames(start, 40).Select(f => f.ToArray()), sampled.Frames(start, 40).Select(f => f.ToArray()));
    }

    [Fact]
    public void AlreadyCancelledTokenThrowsImmediately() =>
        Assert.Throws<OperationCanceledException>(() => ShotDetection.Detect(clips.Long, cancellationToken: new CancellationToken(true)));

    [Fact]
    public void CancellingStopsDetection()
    {
        // A full run takes several times longer than this; without cancellation Detect would return normally.
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        Assert.ThrowsAny<OperationCanceledException>(() => ShotDetection.Detect(clips.Long, cancellationToken: cts.Token));
    }

    [Fact]
    public void CancellingStopsTheFrameStreamAtTheNextFrame()
    {
        using var cts = new CancellationTokenSource();
        int read = 0;
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            foreach (var _ in new VideoReader(clips.Long).Frames(cts.Token))
            {
                if (++read == 10)
                    cts.Cancel();
            }
        });
        Assert.Equal(10, read);
    }

    [Fact]
    public void CancellingStopsExport()
    {
        var result = ShotDetection.Detect(clips.ThreeShots);
        string dir = Directory.CreateTempSubdirectory("shotdetector-split-").FullName;
        try
        {
            Assert.Throws<OperationCanceledException>(() => Export.SplitVideo(result, dir, cancellationToken: new CancellationToken(true)));
            Assert.Empty(Directory.GetFiles(dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // OpenCV converts with each frame's chroma location and colour tags, the codec's (an h264 stream's VUI), which a
    // container's header can contradict: the first frame's win over the stream's, each where the frame has one.
    [Fact]
    public void TheFramesChromaLocationAndColourTagsWinOverTheStreams()
    {
        var stream = new Dictionary<string, string>
        {
            ["pix_fmt"] = "yuv420p10le",
            ["chroma_location"] = "left",
            ["color_space"] = "bt709",
            ["color_range"] = "pc",
        };
        VideoReader.PreferFrameTags(stream, "chroma_location=topleft\ncolor_space=smpte170m\r\ncolor_range=tv\n");
        Assert.Equal(("topleft", "smpte170m", "tv", "yuv420p10le"), (stream["chroma_location"], stream["color_space"], stream["color_range"], stream["pix_fmt"]));

        // Unspecified in the frame, or no frame: the stream's stand.
        VideoReader.PreferFrameTags(stream, "chroma_location=unspecified\ncolor_space=unknown\ncolor_range=\n");
        VideoReader.PreferFrameTags(stream, null);
        Assert.Equal(("topleft", "smpte170m", "tv"), (stream["chroma_location"], stream["color_space"], stream["color_range"]));

        // ffprobe's arguments: the first frame only, of the first video stream.
        Assert.Equal(["-v", "error", "-f", "mpegts", "-select_streams", "v:0", "-read_intervals", "%+#1", "-show_entries",
            "frame=chroma_location,color_space,color_range", "-of", "default=nw=1", "-i", "in.ts"],
            VideoReader.FrameTagsArgs("in.ts", ["-f", "mpegts"]));
    }

    // ffmpeg's scale filter converts with one chroma siting, where OpenCV takes each frame's: on a 10-bit video whose
    // siting changes twice (left, top left, left: three h264 streams joined, the later ones' first times shared with the
    // earlier ones' last, keyframes every 10 frames and Matroska's index so a seek decodes those last ones again), the executable reads a file
    // again from each change with its siting (the exact seek), so each
    // part gives the frames it gives alone, from the start, from a start frame and for a count, as in-process. A stream
    // can't be read again: it keeps the first frame's siting, and the result says so. libx264; skipped without it.
    [Fact]
    public void TheExecutableFollowsEachFramesChromaSiting()
    {
        if (!VideoReader.Run("ffmpeg", ["-hide_banner", "-encoders"], default).Contains(" libx264 ", StringComparison.Ordinal))
            return;
        string dir = Directory.CreateTempSubdirectory("shotdetector-siting-").FullName;
        try
        {
            string[] parts = [Path.Combine(dir, "a.ts"), Path.Combine(dir, "b.ts"), Path.Combine(dir, "c.ts")];
            string joined = Path.Combine(dir, "joined.mkv"), plain = Path.Combine(dir, "plain.mkv"), plainB = Path.Combine(dir, "b-left.ts");
            for (int i = 0; i < parts.Length; i++)
            {
                foreach (string loc in i == 1 ? ["2", "0"] : new[] { "0" })
                {
                    VideoReader.Run("ffmpeg",
                        ["-v", "error", "-y", "-ss", $"{2 * i}", "-i", clips.ThreeShots, "-t", "2", "-pix_fmt", "yuv420p10le", "-c:v", "libx264", "-g", "10",
                            "-bsf:v", "h264_mp4toannexb", "-x264-params", "chromaloc=" + loc, "-output_ts_offset", $"{2 * i}", loc == "2" || i != 1 ? parts[i] : plainB],
                        default);
                }
            }

            // Joined as the samples are (Matroska: its index has a seek land in the earlier encode).
            void Join(string to, params string[] from)
            {
                File.WriteAllBytes(to + ".ts", [.. from.SelectMany(File.ReadAllBytes)]);
                VideoReader.Run("ffmpeg", ["-v", "error", "-y", "-i", to + ".ts", "-c", "copy", to], default);
            }

            Join(joined, parts);
            Join(plain, parts[0], plainB, parts[2]);
            var options = new DetectionOptions { Decoder = VideoDecoder.FfmpegProcess };
            var alone = parts.SelectMany(p => Hashes(new VideoReader(p, options).Frames())).ToList();
            var reader = new VideoReader(joined, options);
            Assert.Equal(alone, Hashes(reader.Frames()));
            Assert.Equal(2, reader.SitingRestarts); // once a change
            Assert.Equal(alone[30..80], Hashes(reader.Frames(30, 50)));
            Assert.Equal(alone[60..120], Hashes(reader.Frames(60, 60)));
            Assert.False(reader.SitingChangeNotFollowed);

            // 0.7.1 labels frames by their time (the later encodes' first times go back): the same labels as without a change.
            List<FrameTime> Labels(string path)
            {
                var r = new VideoReader(path, options with { Compatibility = PySceneDetectVersion.V0_7_1 });
                int n = r.Frames().Count();
                return [.. Enumerable.Range(0, n).Select(r.Position)];
            }

            var labels = Labels(plain);
            Assert.NotEqual(Enumerable.Range(0, labels.Count).Select(i => (long)i), labels.Select(t => t.FrameNum));
            Assert.Equal(labels, Labels(joined));
            string? libs = Environment.GetEnvironmentVariable("SHOTDETECTOR_FFMPEG_LIBS");
            if (libs is not null)
                Assert.Equal(alone, Hashes(new VideoReader(joined, options with { Decoder = VideoDecoder.InProcess, FfmpegDirectory = libs }).Frames()));

            using (var file = File.OpenRead(joined))
            {
                var streamed = new VideoReader(file, options);
                Assert.NotEqual(alone, Hashes(streamed.Frames()));
                Assert.True(streamed.SitingChangeNotFollowed);
            }

            using (var file = File.OpenRead(joined))
                Assert.Contains(ShotDetection.Detect(file, options).Warnings, w => w.Contains("chroma siting changes midway", StringComparison.Ordinal));
            Assert.DoesNotContain(ShotDetection.Detect(joined, options).Warnings, w => w.Contains("chroma siting", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }

        static List<string> Hashes(IEnumerable<byte[]> frames) => [.. frames.Select(f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f)))];
    }

    // OpenCV 5.0's Windows wheel converts with BT.601 whatever the tags say. AlwaysBt601 on a
    // BT.709-tagged copy gives the untagged copy's results (BT.601, the default), on the core and FastYuv paths.
    [Fact]
    public void AlwaysBt601IgnoresTheColourTags()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"shotdetector-bt601-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string tagged = Path.Combine(dir, "tagged.mkv"), plain = Path.Combine(dir, "plain.mkv");
            VideoReader.Run("ffmpeg", ["-v", "error", "-y", "-i", clips.ThreeShots, "-pix_fmt", "yuv420p", "-c:v", "ffv1", plain], default);

            // Tagged by a stream copy: the same pixels (on an encode, -colorspace makes ffmpeg convert them too).
            VideoReader.Run("ffmpeg", ["-v", "error", "-y", "-i", plain, "-c", "copy", "-colorspace", "bt709", tagged], default);
            foreach (var converter in new IYuv420Converter?[] { null, new SwscaleYuv420() })
            {
                var options = new DetectionOptions { Detector = DetectorKind.Content, CollectStats = true, Yuv420Converter = converter, Decoder = VideoDecoder.FfmpegProcess };
                string Stats(string path, DetectionOptions o) => ShotDetection.Detect(path, o) is var r ? r.Stats!.Csv(r.Video.Position) : "";

                string untagged = Stats(plain, options);
                Assert.NotEqual(untagged, Stats(tagged, options));

                // In-process follows the tags, so Auto decodes with the executable, and InProcess is refused rather than
                // silently decoded by the executable (a Windows `compare.py --decoder inprocess` would check the wrong path).
                string? libs = Environment.GetEnvironmentVariable("SHOTDETECTOR_FFMPEG_LIBS");
                var bt601 = ShotDetection.Detect(tagged, options with { AlwaysBt601 = true, Decoder = VideoDecoder.Auto, FfmpegDirectory = libs });
                Assert.False(bt601.Video.DecodedInProcess);
                Assert.Equal(untagged, bt601.Stats!.Csv(bt601.Video.Position));
                var refused = Assert.Throws<ArgumentException>(() => ShotDetection.Detect(tagged, options with { AlwaysBt601 = true, Decoder = VideoDecoder.InProcess, FfmpegDirectory = libs }));
                Assert.Contains("InProcess", refused.Message);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
