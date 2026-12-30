using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Numerics;
using FieldOrder = FrameReader.FieldOrder;
using StreamInfo = FrameReader.StreamInfo;
using StreamType = FrameReader.StreamType;

namespace ShotDetector;

/// <summary>How <see cref="VideoReader"/> gets downscaled BGR frames out of ffmpeg.</summary>
internal enum FramePipeline
{
    /// <summary>ffmpeg downscales (bilinear): fastest, but not what PySceneDetect computes.</summary>
    FfmpegScale,

    /// <summary>ffmpeg sends full-size BGR frames and <c>cv2.resize</c>'s port downscales them exactly.</summary>
    FullFrameResize,

    /// <summary>ffmpeg converts whole frames to BGR as above but sends only the pixels the exact resize reads (its remap filter): same result, a fraction of the bytes.</summary>
    SampledBgr,

    /// <summary>ffmpeg sends raw yuv420p; only the pixels the resize reads are converted (needs an <see cref="IYuv420Converter"/>).</summary>
    Yuv420Sampled,

    /// <summary>As <see cref="Yuv420Sampled"/> for yuv422p (needs an <see cref="IYuv420Converter"/> that is an <see cref="IYuv422Converter"/> too).</summary>
    Yuv422Sampled,

    /// <summary>As <see cref="Yuv420Sampled"/> for yuv420p10le (needs an <see cref="IYuv420Converter"/> that is an <see cref="IYuv420P10Converter"/> too).</summary>
    Yuv420P10Sampled,
}

/// <summary>Frame rate as an exact fraction (e.g. 30000/1001).</summary>
public readonly record struct Fps(int Num, int Den)
{
    /// <summary>The frame rate as a double, i.e. Python's float(frame_rate).</summary>
    public double Value => (double)Num / Den;

    /// <summary>The same fraction as FrameReader's <see cref="FrameReader.Rational"/> (e.g. a stream's rate from MediaProbe).</summary>
    public static implicit operator Fps(FrameReader.Rational rate) => new(rate.Num, rate.Den);

    /// <summary>The same fraction as FrameReader's <see cref="FrameReader.Rational"/>.</summary>
    public static implicit operator FrameReader.Rational(Fps fps) => new(fps.Num, fps.Den);

    /// <summary>Parses "num/den" or a whole number, as ffprobe prints rates.</summary>
    public static Fps Parse(string s)
    {
        var parts = s.Split('/');
        return new(int.Parse(parts[0], CultureInfo.InvariantCulture),
                   parts.Length > 1 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 1);
    }

    /// <summary>
    /// Port of PySceneDetect's framerate_to_fraction, applied to the float fps OpenCV reports:
    /// whole numbers stay whole, N*1000/1001 rates become exact NTSC fractions, and anything else
    /// (e.g. the average rate of a variable frame rate video) becomes Fraction(fps).limit_denominator(10000).
    /// </summary>
    public static Fps FromFloat(double fps)
    {
        if (fps == Math.Floor(fps))
            return new((int)fps, 1);
        double ntscBase = Math.Round(fps * 1001 / 1000);
        if (ntscBase > 0 && Math.Abs(ntscBase * 1000 / 1001 - fps) < 1e-3)
            return Reduce((long)ntscBase * 1000, 1001);
        var (n, d) = LimitDenominator(fps, 10000);
        return new((int)n, (int)d);
    }

    static Fps Reduce(long n, long d)
    {
        long g = (long)BigInteger.GreatestCommonDivisor(n, d);
        return new((int)(n / g), (int)(d / g));
    }

    /// <summary>Python's Fraction(x).limit_denominator(max): the closest fraction with denominator ≤ max.</summary>
    internal static (long Num, long Den) LimitDenominator(double x, long maxDen)
    {
        // Exact value of the double as n/d.
        long bits = BitConverter.DoubleToInt64Bits(x);
        int exponent = (int)((bits >> 52) & 0x7FF) - 1075;
        BigInteger n = (bits & 0xF_FFFF_FFFF_FFFF) | (1L << 52), d = BigInteger.One;
        if (exponent > 0)
            n <<= exponent;
        else
            d <<= -exponent;
        var g = BigInteger.GreatestCommonDivisor(n, d);
        (n, d) = (n / g, d / g);
        if (d <= maxDen)
            return ((long)n, (long)d);

        BigInteger num0 = n, den0 = d, p0 = 0, q0 = 1, p1 = 1, q1 = 0;
        while (true)
        {
            var a = BigInteger.Divide(n, d);
            var q2 = q0 + a * q1;
            if (q2 > maxDen)
                break;
            (p0, q0, p1, q1) = (p1, q1, p0 + a * p1, q2);
            (n, d) = (d, n - a * d);
        }

        var k = (maxDen - q0) / q1;
        var (bp, bq) = (p0 + k * p1, q0 + k * q1);

        // Pick p1/q1 if it is at least as close to num0/den0 as bp/bq (exact comparison).
        var err2 = BigInteger.Abs(p1 * den0 - num0 * q1) * bq;
        var err1 = BigInteger.Abs(bp * den0 - num0 * bq) * q1;
        return err2 <= err1 ? ((long)p1, (long)q1) : ((long)bp, (long)bq);
    }
}

/// <summary>
/// The video a detection read (<see cref="DetectionResult.Video"/>): its source and analysed sizes, frame rate, frame
/// positions and how it was decoded. Frames come from FFmpeg's libraries in this process or from the ffmpeg
/// executable (<see cref="VideoDecoder"/>), downscaled as PySceneDetect does by default (factor = max(width, height) /
/// 256 when that side is at least 256) with cv2.resize's exact arithmetic; with <see cref="DetectionOptions.FfmpegResize"/>,
/// swscale's bilinear scale instead: faster, but it averages over the whole footprint, so content_val is lower on fine
/// detail and cuts can differ from PySceneDetect's.
/// </summary>
internal sealed partial class VideoReader
{
    /// <summary>Width of the video.</summary>
    public int SourceWidth { get; }

    /// <summary>Height of the video.</summary>
    public int SourceHeight { get; }

    /// <summary>Width of the frames the detectors see (downscaled like PySceneDetect).</summary>
    public int Width { get; }

    /// <summary>Height of the frames the detectors see.</summary>
    public int Height { get; }

    /// <summary>Frame rate as OpenCV reports it to PySceneDetect (the average rate).</summary>
    public Fps Fps { get; }

    /// <summary>Container frame count from ffprobe; may be missing (0) or approximate.</summary>
    internal long FrameCountHint { get; }

    /// <summary>The frame count OpenCV reports (CAP_PROP_FRAME_COUNT), which scenedetect takes as the video's end.</summary>
    internal long OpenCvFrameCount { get; }

    /// <summary>The video stream's field order (progressive, interlaced, or unknown).</summary>
    public FieldOrder FieldOrder { get; }

    /// <summary>The video codec's FFmpeg name.</summary>
    public string Codec { get; }

    /// <summary>The container's duration; null if unknown.</summary>
    public TimeSpan? Duration { get; }

    /// <summary>Whether frames are deinterlaced (<see cref="DetectionOptions.Deinterlace"/>, Auto resolved).</summary>
    public bool Deinterlaces => _deinterlace;

    /// <summary>These properties as a <see cref="VideoInfo"/>.</summary>
    public VideoInfo Info => new()
    {
        Width = SourceWidth,
        Height = SourceHeight,
        FrameRate = Fps,
        OpenCvFrameCount = OpenCvFrameCount > 0 ? OpenCvFrameCount : null,
        Duration = Duration,
        Codec = Codec,
        PixelFormat = _pixelFormat,
        FieldOrder = FieldOrder,
        Rotation = _rotation,
        Container = Container,
        HasAudio = HasAudio,
        Streams = Streams,
    };

    /// <summary>FFmpeg's name for the container (its demuxer).</summary>
    public string Container { get; }

    /// <summary>The decoded pixel format's FFmpeg name; empty when unknown.</summary>
    internal string PixelFormat => _pixelFormat;

    /// <summary>The display rotation in degrees, counterclockwise (0 when none).</summary>
    internal int Rotation => _rotation;

    /// <summary>Whether the file has an audio stream (<see cref="Streams"/>); null for a <see cref="Stream"/>.</summary>
    public bool? HasAudio => Streams?.Any(s => s.Type == StreamType.Audio);

    /// <summary>
    /// Every stream of the file or URL; null for a <see cref="Stream"/> (it can't be read again). Looked up on first use
    /// (in-process when the libraries load, else one ffprobe call: for a URL, another request), as detection doesn't
    /// need it.
    /// </summary>
    public IReadOnlyList<StreamInfo>? Streams => _stream is not null || _source is not null || _frames is not null
        ? null
        : _streams ??= _probesInProcess ? InProcessProbe.Streams(_path, _ffmpegDirectory, _inputOptions, _cancellationToken) : FfprobeStreams();

    IReadOnlyList<StreamInfo>? _streams;

    /// <summary>The ffprobe entries <see cref="Streams"/> reads.</summary>
    internal const string StreamEntries = "stream=index,codec_type,codec_name,codec_tag_string,width,height,sample_rate,channels,channel_layout,"
        + "sample_fmt,bit_rate,duration_ts,time_base:stream_disposition=default,forced:stream_tags=language,title";

    IReadOnlyList<StreamInfo> FfprobeStreams()
    {
        string json = Run(_ffprobe, ["-v", "error", "-show_entries", StreamEntries, "-of", "json", .. _inputOptions, "-i", _path], _cancellationToken);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var result = new List<StreamInfo>();
        if (!doc.RootElement.TryGetProperty("streams", out var streams))
            return result;
        foreach (var s in streams.EnumerateArray())
        {
            string? Text(System.Text.Json.JsonElement e, string key) => e.TryGetProperty(key, out var v) ? v.ToString() : null;
            long? Long(string key) => long.TryParse(Text(s, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : null;
            int? Int(string key) => int.TryParse(Text(s, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;
            string type = Text(s, "codec_type") ?? "";
            var tags = s.TryGetProperty("tags", out var t) ? t : default;
            var disposition = s.TryGetProperty("disposition", out var d) ? d : default;
            bool Flag(string key) => disposition.ValueKind == System.Text.Json.JsonValueKind.Object && Text(disposition, key) == "1";
            result.Add(new StreamInfo
            {
                Index = Int("index") ?? result.Count,
                Type = type switch
                {
                    "video" => StreamType.Video,
                    "audio" => StreamType.Audio,
                    "subtitle" => StreamType.Subtitle,
                    "data" => StreamType.Data,
                    "attachment" => StreamType.Attachment,
                    _ => StreamType.Unknown,
                },
                Codec = Text(s, "codec_name") ?? "unknown",
                CodecTag = Text(s, "codec_tag_string") ?? "",
                Language = tags.ValueKind == System.Text.Json.JsonValueKind.Object ? Text(tags, "language") : null,
                Title = tags.ValueKind == System.Text.Json.JsonValueKind.Object ? Text(tags, "title") : null,
                IsDefault = Flag("default"),
                IsForced = Flag("forced"),
                BitRate = Long("bit_rate"),
                DurationPts = Long("duration_ts"),
                TimeBase = Text(s, "time_base") is { } tb && tb.Split('/') is [var tbNum, var tbDen]
                    && int.TryParse(tbNum, NumberStyles.Integer, CultureInfo.InvariantCulture, out int tbn)
                    && int.TryParse(tbDen, NumberStyles.Integer, CultureInfo.InvariantCulture, out int tbd) ? new(tbn, tbd) : default,
                Width = type == "video" ? Int("width") : null,
                Height = type == "video" ? Int("height") : null,
                SampleRate = type == "audio" ? Int("sample_rate") : null,
                Channels = type == "audio" ? Int("channels") : null,
                ChannelLayout = type == "audio" && Text(s, "channel_layout") is { } l && l != "unknown" ? l : null,
                SampleFormat = type == "audio" ? Text(s, "sample_fmt") : null,
            });
        }

        return result;
    }

    /// <summary>
    /// ffprobe's printed seconds (six decimals) as a TimeSpan, to the nearest tick (TimeSpan.FromSeconds truncates:
    /// 4.56 would be 4.5599999); null for N/A.
    /// </summary>
    internal static TimeSpan? Seconds(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double s) && double.IsFinite(s)
            ? TimeSpan.FromTicks((long)Math.Round(s * TimeSpan.TicksPerSecond))
            : null;

    readonly string _ffprobe;

    /// <summary>Which PySceneDetect release's frame rate, downscaling and positions this reader reproduces.</summary>
    public PySceneDetectVersion Compatibility { get; }

    /// <summary>The part of the (upright) frame analysed, in pixels: left, top, width, height. The whole frame unless cropped.</summary>
    public (int X, int Y, int Width, int Height) CropRegion { get; }

    /// <summary>Frames the stream is expected to have (from its packets), for progress; 0 if unknown (always when streaming).</summary>
    /// <remarks>
    /// MPEG-PS read in-process from the start, before its timestamps have all arrived (<see cref="TimestampsArrive"/>): the
    /// stream's frame count, else its duration × the frame rate (<see cref="OpenCvFrameCount"/>), as the frames aren't
    /// counted first.
    /// </remarks>
    public int ExpectedFrames => _ptsPending ? (int)OpenCvFrameCount : _knownPts.Length > 0 ? _knownPts.Length : (int)FrameCountHint;

    /// <summary>
    /// True when the input is read once, start to end, without probing all of it first: a
    /// <see cref="Stream"/>, a URL, or <see cref="DetectionOptions.Streaming"/>. Frame timestamps then
    /// come from ffmpeg as frames arrive, the frame count is unknown, and seeking is not available.
    /// </summary>
    public bool Streaming { get; }

    /// <summary>The ffmpeg executable used (see <see cref="DetectionOptions.FfmpegDirectory"/>).</summary>
    internal string FfmpegExe { get; }

    string _path;                      // file path or URL; "pipe:0" for a Stream; the copy of one that was read in place
    readonly Stream? _stream;          // a Stream read once
    readonly SeekableSource? _source;  // a Stream that can seek, read as a file
    bool _sourceSpilled;               // _source is read from its temporary file (_path) from here on
    readonly byte[] _prefix = [];      // what was read from _stream to probe it; fed to ffmpeg first
    readonly bool _ffmpegResize;
    readonly bool _deinterlace;        // DeinterlaceMode.On, or Auto with an interlaced stream
    readonly bool _byField;            // frames flagged interlaced are converted field by field (ConvertsByField)
    readonly int? _decodeThreads;
    readonly Dictionary<string, string> _codecOptions = []; // DetectionOptions.CodecOptions, checked
    readonly int _frameBuffers;
    readonly int? _convertThreads;
    string[] _inputOptions;            // ffmpeg/ffprobe options for the input (an image sequence's rate)
    readonly bool _fullFrames;         // tests: the full-frame pipeline instead of the sampled one
    readonly bool _alwaysBt601;        // BT.601 whatever the tags, as OpenCV 5.0's Windows wheel
    readonly VideoDecoder _decoder;
    readonly string? _ffmpegDirectory;
    readonly int _rotation;            // the display rotation ffmpeg applies (degrees); 0 if none
    readonly bool _probesInProcess;    // read with FFmpeg's libraries rather than ffprobe
    readonly CancellationToken _cancellationToken; // the constructor's, for what is read later on first use (Streams)
    readonly bool _urlInProcess;       // a URL whose protocol the libraries have: probed and decoded in-process

    /// <summary>The stream entries read from ffprobe (or the same in-process, <see cref="InProcessProbe"/>); files add :packet=pts.</summary>
    internal const string ProbeEntries = "stream=codec_name,field_order,width,height,pix_fmt,color_space,color_range,chroma_location,r_frame_rate,avg_frame_rate,time_base,start_pts,start_time,nb_frames,duration:stream_side_data=rotation:format=duration,format_name";
    readonly IYuv420Converter? _yuv420;
    readonly FrameReader.IRowDeinterlacer? _yadif;

    // blackdetect on the frames read (DetectionOptions.BlackDetect): each frame's judgement in Black, as it is given.
    readonly BlackDetectOptions? _blackDetect;
    BlackFrame? _lastBlack;

    // freezedetect on the frames read (DetectionOptions.FreezeDetect): in-process and from the caller, FrameReader's
    // detector fed as frames are decoded (its frame 0 the read's first, pts less _freezeOrigin in _freezeTimeBase); through
    // the executable, freezedetect's marks on each frame given, with its pts from the file's start.
    readonly FreezeDetectOptions? _freezeDetect;
    FrameReader.FreezeDetector? _freezeDetector;
    long _freezeOrigin;
    double _freezeTimeBase;
    int _freezeFirst;
    readonly List<(long Pts, FreezeMark Mark)> _freezeFrames = [];
    long[] _knownPts;                  // presentation timestamps of the frames, in display order (not when streaming); see Pts

    // MPEG-PS (packets without pts): each frame's timestamp comes with the frame in-process, or from ffprobe's pass
    // running alongside the executable (_passAlongside), as a read from the start reaches it (_collectedPts), instead of
    // a decoding pass first; the pass runs first only when something needs them all before then (TakeTimestampPass).
    // Cleared once a read from the start reaches the end or the pass has run.
    bool _ptsPending;
    readonly List<long> _collectedPts = [];
    TimestampPass? _passAlongside;
    readonly Action? _onFrameTimestamps;
    readonly Lazy<ProbeResult?> _probed;

    /// <summary>
    /// Every frame's pts in display order (see _knownPts): MPEG-PS's from the decoding pass first if they haven't all
    /// arrived with the frames yet (<see cref="TimestampsArrive"/>).
    /// </summary>
    long[] Pts
    {
        get
        {
            if (_ptsPending)
                _decoding!.TakeTimestampPass(_cancellationToken);
            return _knownPts;
        }
    }

    /// <summary>
    /// Whether frame timestamps arrive with the frames rather than from a probe first: MPEG-PS (packets without pts) read
    /// from a file (in-process from the frames, through the executable from ffprobe's pass alongside), until a read from
    /// the start has reached the end. A frame's position is known once it has arrived; asking for a later one, or for all
    /// of them (seeking), takes the decoding pass (or waits for the rest of the one alongside).
    /// </summary>
    internal bool TimestampsArrive => _ptsPending;

    /// <summary>
    /// Whether the timestamps start over somewhere (two streams joined), as known before the first frame: a file's packets
    /// in decode order, or MPEG-PS's frames from the decoding pass (<see cref="StartsOver"/>); while MPEG-PS's
    /// <see cref="TimestampsArrive"/>, they may. False for a stream (nothing is known before its frames). Labelled by time,
    /// the frames after such a point come before earlier ones, so cuts come out of order and shots are told at the end.
    /// </summary>
    internal bool TimestampsStartOver => _ptsPending || _startsOver;

    bool _startsOver;

    /// <summary>
    /// Whether some timestamp is below one at least 16 places earlier (in decode order: past any decoder's reordering, at
    /// most 16 frames in H.264 and HEVC), where timestamps that start over go back. A false alarm only tells the shots
    /// later. A 0 (the decoding pass's frame without a timestamp, labelled by its number) doesn't count; a reset to 0 shows
    /// in the frames after it.
    /// </summary>
    internal static bool StartsOver(IReadOnlyList<long> pts)
    {
        const int reorder = 16;
        var known = pts.Where(p => p != 0).ToList();
        long max = long.MinValue;
        for (int i = reorder; i < known.Count; i++)
        {
            max = Math.Max(max, known[i - reorder]);
            if (known[i] < max)
                return true;
        }

        return false;
    }

    /// <summary>Tests: the frames' timestamps as known now (none of MPEG-PS's while <see cref="TimestampsArrive"/>), without taking the pass.</summary>
    internal IReadOnlyList<long> KnownTimestamps => _ptsPending ? [] : _knownPts;

    readonly List<long> _livePts = []; // the same, as frames arrive, when streaming (from the stream's start)

    // For a file in 0.7.1 mode: the packet (index into Pts) of each decoded frame since _liveStart. Normally
    // frame i is packet i, but a decoder drops frames it can't decode (corrupt data), and OpenCV then labels
    // every later frame by its own time, so frame numbers skip. Read from showinfo, as frames arrive.
    readonly List<int> _livePackets = [];
    int _liveStart;
    long _startPts;

    // Frames from the caller: what black and freeze spans count from, in the stream's time base (YuvVideo.FileStartPts,
    // else StartPts). Decoded here, the file's start comes from the decoder (in-process) or ffmpeg's log (executable).
    long _spanOrigin;
    Fps _streamTimeBase = new(1, 1);
    double _timeBase;                  // seconds per pts unit, as OpenCV's r2d(time_base)
    readonly double _startSeconds;
    readonly string _pixelFormat;
    readonly (int W, int H) _codedSize; // the stream's size from its headers, before rotation
    readonly bool? _xvidIdct;          // MPEG-4 Part 2: whether FFmpeg's decoder takes the Xvid IDCT (Mpeg4Idct); null if not known

    // The first frame's chroma location and colour tags (FrameTagsArgs' output), read on first use; null where nothing
    // would use them (8-bit 4:2:0 without FastYuv, headers only). Shared with the chunks' readers (ProbeResult).
    readonly Lazy<string?>? _frameTags;
    readonly Lazy<Colours> _colours;   // what the tags make: the scale filter's chroma location, FastYuv's converter, its labels

    /// <summary>
    /// The colour settings made from the stream's tags, with the first frame's over them where those are read: the chroma
    /// location the executable's scale filter is told (<see cref="ChromaLocation"/>), _yuv420 configured for this video's
    /// layout and colours (4:2:0, 4:2:2 or 10-bit 4:2:0), and the raw-YUV pipe's setparams (every frame labelled with the
    /// first frame's colour tags).
    /// </summary>
    sealed record Colours(string? ChromaLocation, YuvConversion? YuvForVideo, string YuvLabels, FrameColour Colour, Dictionary<string, string> Stream);

    /// <summary>
    /// What a frame is converted with: its colour matrix, whether it's full range, and (10-bit 4:2:0, the only layout whose
    /// conversion interpolates chroma) where its chroma samples sit; null for the others.
    /// </summary>
    /// <param name="ColorSpace">ffprobe's name of the colour matrix.</param>
    /// <param name="FullRange">Whether the samples are full range.</param>
    /// <param name="ChromaLocation">Where the chroma sits, where that matters.</param>
    /// <param name="ByField">Whether each of the frame's fields is converted on its own (<see cref="_byField"/>), where that differs.</param>
    internal readonly record struct FrameColour(string ColorSpace, bool FullRange, string? ChromaLocation, bool ByField = false);

    /// <summary>
    /// What a file's probe read: the stream entries, every frame's pts in display order, whether those came from a
    /// decoding pass, the Xvid IDCT, and the first frame's tags (read once, by whichever reader first needs them; null
    /// where none would). Read-only once built; null for a Stream, a URL, streaming and headers only.
    /// </summary>
    internal sealed record ProbeResult(IReadOnlyDictionary<string, string> Stream, long[] Pts, bool PtsFromFrames, bool? XvidIdct, Lazy<string?>? FrameTags, bool StartsOver);

    /// <summary>This reader's probe, for another reader of the same file with the same options (a chunk's) to reuse.</summary>
    internal ProbeResult? Probed => _probed.Value;

    /// <param name="path">Video file, or a URL (http(s), rtsp, ... ; read as a stream).</param>
    /// <param name="options">Uses FfmpegResize, DecodeThreads, Yuv420Converter, Compatibility, Crop, FfmpegDirectory, Streaming and ProbeBytes.</param>
    /// <param name="cancellationToken">Cancels the ffprobe run (the process is killed).</param>
    internal VideoReader(string path, DetectionOptions? options = null, CancellationToken cancellationToken = default)
        : this(path, null, options, cancellationToken)
    {
    }

    /// <summary>
    /// Another reader of a file that <paramref name="probed"/> came from, with the same options but for
    /// <see cref="DetectionOptions.DecodeThreads"/> and <see cref="DetectionOptions.FrameBuffers"/> (a chunk's): it
    /// takes that probe instead of probing the file again.
    /// </summary>
    internal VideoReader(string path, DetectionOptions options, ProbeResult probed, CancellationToken cancellationToken)
        : this(path, null, options, cancellationToken, probed: probed)
    {
    }

    /// <summary>Probes only the headers (no packet timestamps): for <see cref="ShotDetection.Probe(string, DetectionOptions?, CancellationToken)"/>.</summary>
    internal static VideoReader Headers(string path, DetectionOptions? options, CancellationToken cancellationToken) =>
        new(path, null, options, cancellationToken, headersOnly: true);

    /// <param name="video">The video's bytes, read once, so the container headers must come first:
    /// mkv, webm, ts, mov, or an mp4 written with "faststart" (an ordinary mp4 keeps them at the end).</param>
    /// <param name="options">See <see cref="VideoReader(string, DetectionOptions?, CancellationToken)"/>.</param>
    /// <param name="cancellationToken">Cancels the ffprobe run (the process is killed).</param>
    internal VideoReader(Stream video, DetectionOptions? options = null, CancellationToken cancellationToken = default)
        : this("pipe:0", video, options, cancellationToken)
    {
    }

    /// <summary>A Stream whose first bytes (<paramref name="prefix"/>) were already read from it.</summary>
    internal VideoReader(Stream video, byte[] prefix, DetectionOptions? options, CancellationToken cancellationToken)
        : this("pipe:0", video, options, cancellationToken, prefix: prefix)
    {
    }

    /// <summary>
    /// A Stream that can seek, read in place with FFmpeg's libraries exactly as a file is (<see cref="ReadsInPlace"/>):
    /// every packet's timestamp first, seeks, and no <see cref="Streaming"/>.
    /// </summary>
    internal VideoReader(SeekableSource source, DetectionOptions options, CancellationToken cancellationToken)
        : this(SeekableSource.Name, null, options, cancellationToken, source: source)
    {
    }

    /// <summary>
    /// Whether these options read a Stream that can seek in place: FFmpeg's libraries probe and decode it. The executable
    /// reads a Stream from a pipe, which can't seek.
    /// </summary>
    internal static bool ReadsInPlace(DetectionOptions o) => !o.Streaming && !o.AlwaysBt601
        && (o.Decoder == VideoDecoder.InProcess || (o.Decoder == VideoDecoder.Auto && InProcess.CanLoad(o.FfmpegDirectory)));

    /// <summary>The Stream this reads in place; null for any other input, and once it was copied for the executable.</summary>
    internal SeekableSource? InPlace => _sourceSpilled ? null : _source;

    /// <summary>What a probe in-process reads instead of <see cref="_path"/>: a Stream's first bytes, or the one read in place.</summary>
    Stream? ProbedStream() => InPlace?.Open() ?? (_stream is null ? null : new MemoryStream(_prefix));

    /// <summary>
    /// The executable decodes after all (a codec the libraries lack, say): what was read in place goes to a temporary file,
    /// which <see cref="SeekableSource"/> deletes, and is that file from here on.
    /// </summary>
    void SpillInPlace(CancellationToken cancellationToken)
    {
        if (InPlace is not { } source)
            return;
        _path = source.Spill(cancellationToken);
        _inputOptions = InputOptions(_path);
        _sourceSpilled = true;
    }

    VideoReader(string path,
        Stream? video,
        DetectionOptions? options,
        CancellationToken cancellationToken,
        bool headersOnly = false,
        byte[]? prefix = null,
        ProbeResult? probed = null,
        SeekableSource? source = null)
    {
        var o = options ?? new DetectionOptions();
        var compatibility = o.Compatibility;
        Compatibility = compatibility;
        _yuv420 = o.Yuv420Converter;
        _yadif = o.Yadif;
        _blackDetect = o.BlackDetect;
        _freezeDetect = o.FreezeDetect;
        _path = path;
        _stream = video;
        _source = source;
        _decoding = new Decoding(this);
        _ffmpegResize = o.FfmpegResize;
        _decodeThreads = o.DecodeThreads;
        _codecOptions = CheckedCodecOptions(o.CodecOptions);
        _frameBuffers = o.FrameBuffers;
        _convertThreads = o.ConvertThreads;
        _fullFrames = o.FullFrames;
        _alwaysBt601 = o.AlwaysBt601;
        _decoder = o.Decoder;

        // The BT.601 conversion is the executable's filter, so in-process decoding would silently become the executable.
        if (_alwaysBt601 && _decoder == VideoDecoder.InProcess)
            throw new ArgumentException("AlwaysBt601 (--always-bt601) decodes with the ffmpeg executable; it can't be combined with VideoDecoder.InProcess.");
        _ffmpegDirectory = o.FfmpegDirectory;
        _cancellationToken = cancellationToken;
        FfmpegExe = Executable(o.FfmpegDirectory, "ffmpeg");
        Streaming = video is not null || o.Streaming || IsUrl(path);

        // scenedetect's frame rate override; an image sequence (no timestamps of its own) is read at that rate.
        Fps? frameRate = o.FrameRate is not { } fr ? null
            : fr <= 0 ? throw new ArgumentException("FrameRate must be positive.")
            : Fps.FromFloat(fr);
        _inputOptions = video is not null || source is not null ? StreamInputOptions
            : frameRate is { } r && IsImageSequencePattern(path) && !IsUrl(path) ? ["-framerate", $"{r.Num}/{r.Den}", .. InputOptions(path)]
            : InputOptions(path);

        // One demux-only pass: stream properties, plus every packet's pts for a file (no decoding).
        // A Stream is probed from its first bytes, which are kept to feed ffmpeg later.
        string entries = ProbeEntries + (Streaming || headersOnly ? "" : ":packet=pts");
        string ffprobe = _ffprobe = Executable(o.FfmpegDirectory, "ffprobe");
        string[] probeArgs = ["-v", "error", .. _inputOptions, "-select_streams", "v:0", "-show_entries", entries, "-of", "default=nw=1", "-i", path];
        string text;

        // A file, with FFmpeg's libraries available (as for decoding in-process): read the same with them, no ffprobe.
        // A Stream too: its first bytes, as ffprobe reads them from stdin.
        // A URL too, when the libraries have its protocol (FrameReader.Native: http and https), streamed
        // as a Stream is.
        bool libraries = _decoder != VideoDecoder.FfmpegProcess && (_decoder == VideoDecoder.InProcess || InProcess.CanLoad(_ffmpegDirectory));
        _urlInProcess = libraries && video is null && IsUrl(path) && InProcess.HasProtocol(new Uri(path).Scheme, _ffmpegDirectory);
        _probesInProcess = (video is not null || !Streaming || _urlInProcess) && libraries;

        // Auto: a URL the libraries can't open (a format they lack) goes to the executable, except http and https: a
        // failure there can be a certificate the libraries refused (an HLS playlist's https segment, key or variant),
        // which the executable doesn't check, so it is the error (docs/decisions/2026-10-19-auto-no-fallback-for-https.md).
        string? urlProbe = null;
        if (probed is null)
            o.OnProbe?.Invoke();
        if (_urlInProcess && _decoder == VideoDecoder.Auto)
        {
            try
            {
                urlProbe = InProcessProbe.Properties(path, _ffmpegDirectory, packets: false, _inputOptions, cancellationToken: cancellationToken);
            }
            catch (ShotDetectionException e) when (IsHttp(path))
            {
                throw new ShotDetectionException(e.Reason, e.Message + AutoHttpRefusal, e);
            }
            catch (ShotDetectionException)
            {
                _urlInProcess = false;
                _probesInProcess = false;
            }
        }

        if (probed is not null)
        {
            text = ""; // read below from the reader's probe this one shares
        }
        else if (urlProbe is not null)
        {
            text = urlProbe;
        }
        else if (_probesInProcess && video is not null)
        {
            _prefix = prefix ?? ReadPrefix(video, o.ProbeBytes, cancellationToken);
            try
            {
                text = InProcessProbe.Properties(path, _ffmpegDirectory, packets: false, stream: ProbedStream());
            }
            catch (ShotDetectionException e)
            {
                throw Failed(e.Reason, e.Message, e);
            }
        }
        else if (source is not null)
        {
            try
            {
                text = InProcessProbe.Properties(path, _ffmpegDirectory, packets: true, _inputOptions, ProbedStream(), cancellationToken);
            }
            catch (Exception e) when (e is ShotDetectionException or FrameReader.FrameReaderException)
            {
                source.ThrowIfFailed(); // the stream's own error, where that is why
                throw;
            }

            source.ThrowIfFailed();
        }
        else if (_probesInProcess)
        {
            text = InProcessProbe.Properties(path, _ffmpegDirectory, packets: !headersOnly && !Streaming, _inputOptions, cancellationToken: cancellationToken);
        }
        else if (video is not null)
        {
            _prefix = prefix ?? ReadPrefix(video, o.ProbeBytes, cancellationToken);
            try
            {
                text = Run(ffprobe, probeArgs, cancellationToken, stdin: _prefix);
            }
            catch (ShotDetectionException e)
            {
                throw Failed(e.Reason, e.Message, e);
            }
        }
        else
        {
            text = Run(ffprobe, probeArgs, cancellationToken);
        }

        var stream = probed is null ? new Dictionary<string, string>() : new Dictionary<string, string>(probed.Stream);
        var pts = new List<long>();
        bool missingPts = false;
        foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries))
        {
            int eq = line.IndexOf('=');
            if (eq < 0)
                continue;
            string key = line[..eq], value = line[(eq + 1)..];
            if (key == "pts")
            {
                if (long.TryParse(value, CultureInfo.InvariantCulture, out long p))
                    pts.Add(p);
                else
                    missingPts = true;
            }
            else
            {
                stream[key] = value;
            }
        }

        if (!stream.ContainsKey("width"))
            throw new ShotDetectionException(ShotDetectionError.InvalidInput, $"The input has no video stream: {path}");
        SourceWidth = int.Parse(stream["width"], CultureInfo.InvariantCulture);
        SourceHeight = int.Parse(stream["height"], CultureInfo.InvariantCulture);
        if ((long)SourceWidth * SourceHeight > FrameReader.FrameDecoderOptions.DefaultMaxPixels)
        {
            throw new ShotDetectionException(ShotDetectionError.InvalidInput,
                $"The video's frames ({SourceWidth}x{SourceHeight}) are larger than 8192 x 8192 pixels: {path}");
        }

        _codedSize = (SourceWidth, SourceHeight);

        // Phone video is often stored sideways with a rotation tag. ffmpeg and OpenCV both rotate it
        // upright when decoding, so for ±90° the frames we get (and OpenCV's reported size) are
        // height x width.
        if (double.TryParse(stream.GetValueOrDefault("rotation"), CultureInfo.InvariantCulture, out double rotation))
            _rotation = (int)Math.Round(rotation) % 360;
        if (Math.Abs(_rotation) % 180 == 90)
            (SourceWidth, SourceHeight) = (SourceHeight, SourceWidth);

        // OpenCV's CAP_PROP_FPS is the average frame rate (the nominal one only if that is unknown),
        // which matters for variable frame rate video.
        var avg = Fps.Parse(stream.GetValueOrDefault("avg_frame_rate", "0/0"));
        var rate = avg.Num > 0 && avg.Den > 0 ? avg : Fps.Parse(stream["r_frame_rate"]);

        // scenedetect turns it into a clean fraction (framerate_to_fraction).
        Fps = frameRate ?? Fps.FromFloat(rate.Value);
        FrameCountHint = long.TryParse(stream.GetValueOrDefault("nb_frames"), out var n) ? n : 0;

        // OpenCV's CAP_PROP_FRAME_COUNT: the stream's frame count, else round(duration * fps), where the
        // duration is the container's (format=duration is printed after the stream's, so it wins here).
        OpenCvFrameCount = FrameCountHint > 0 ? FrameCountHint
            : double.TryParse(stream.GetValueOrDefault("duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out double secs)
                ? (long)Math.Floor(secs * rate.Value + 0.5) : 0;

        (CropRegion, Width, Height) = AnalysedSize(SourceWidth, SourceHeight, o);
        _pixelFormat = stream.GetValueOrDefault("pix_fmt", "");

        // The first frame's chroma location and colour tags over the stream's: OpenCV converts each frame with its own
        // (sws_scale_frame), which are the codec's (an h264 stream's VUI) where a container's header can say otherwise.
        // Wanted only by FastYuv, and by the executable's scale filter where swscale interpolates the chroma (not 8-bit
        // 4:2:0), and read only when one of them first asks (Colours): the in-process default path converts each frame
        // with its own and never does (a 4K 10-bit first frame, or a live URL's, isn't waited for).
        bool wantsTags = !headersOnly && (_yuv420 is not null || _pixelFormat is not ("yuv420p" or "yuvj420p"));
        _frameTags = probed is not null ? probed.FrameTags
            : wantsTags ? new Lazy<string?>(() => FrameTags(_path, ffprobe, cancellationToken))
            : null;
        _colours = new Lazy<Colours>(() => ReadColours(stream));
        FieldOrder = stream.GetValueOrDefault("field_order") switch
        {
            "progressive" => FieldOrder.Progressive,
            "tt" => FieldOrder.TopFirst,
            "bb" => FieldOrder.BottomFirst,
            "tb" => FieldOrder.TopCodedBottomFirst,
            "bt" => FieldOrder.BottomCodedTopFirst,
            _ => FieldOrder.Unknown,
        };
        Codec = stream.GetValueOrDefault("codec_name", "");
        Container = stream.GetValueOrDefault("format_name", "");

        // MPEG-4 Part 2: whether FFmpeg's decoder takes the Xvid IDCT, from the codec tag, the extradata and the first
        // packet (one more short probe; for a URL a second connection, so a URL decodes as its file does on ARM too).
        if (Codec == "mpeg4" && !headersOnly)
            _xvidIdct = probed is not null ? probed.XvidIdct : XvidIdct(path, ffprobe, cancellationToken);
        Duration = Seconds(stream.GetValueOrDefault("duration"));
        _deinterlace = o.Deinterlace == DeinterlaceMode.On
            || (o.Deinterlace == DeinterlaceMode.Auto && FieldOrder is not (FieldOrder.Progressive or FieldOrder.Unknown));
        _byField = ConvertsByField(o.Compatibility, _deinterlace);

        var tb = Fps.Parse(stream["time_base"]);
        _timeBase = tb.Num / (double)tb.Den;
        _streamTimeBase = tb;
        _startPts = long.TryParse(stream.GetValueOrDefault("start_pts"), out var s) ? s : 0;
        _startSeconds = double.TryParse(stream.GetValueOrDefault("start_time"), NumberStyles.Float, CultureInfo.InvariantCulture, out var st) ? st : 0;
        _startsOver = probed?.StartsOver ?? (!missingPts && StartsOver(pts));
        pts.Sort(); // packets come in decode order

        // Some containers (MPEG-PS) carry no pts on every packet. OpenCV then takes the frame's
        // dts (its pts when set and non-zero, else pkt_dts), in output order: get exactly that
        // from a decoding pass, which only such files pay for.
        // Read from the start (a file, not deinterlaced: yadif's frames don't carry the decoded frame's timestamps), they
        // arrive as the frames do instead (TimestampsArrive): in-process with the frames, through the executable from
        // that pass run alongside (ffmpeg's command line gives its filters the decoder's best-effort time, which differs
        // on frames without pts and dts: docs/decisions/2026-10-29-mpeg-ps-pass-executable.md); anything else takes the
        // pass now.
        _ptsFromFrames = probed?.PtsFromFrames ?? missingPts;
        _onFrameTimestamps = o.OnFrameTimestamps;
        _knownPts = probed?.Pts ?? [.. pts];
        _ptsPending = missingPts && probed is null;
        if (_ptsPending && (o.FrameTimestampsFirst || Streaming || _stream is not null || _deinterlace))
            TakeTimestampPass(cancellationToken);
        _probed = new(() => probed ?? (Streaming || headersOnly ? null : new(stream, Pts, _ptsFromFrames, _xvidIdct, _frameTags, _startsOver)));
    }

    /// <summary>
    /// The decoding pass for every frame's timestamp (MPEG-PS: packets without pts), when they haven't all arrived with
    /// the frames (<see cref="TimestampsArrive"/>) and something needs them: the rest of the one running alongside the
    /// executable's read, else one now; nothing otherwise.
    /// </summary>
    void TakeTimestampPass(CancellationToken cancellationToken)
    {
        if (!_ptsPending)
            return;
        if (_passAlongside is { } alongside)
        {
            while (alongside.TakeNext(_collectedPts, cancellationToken))
            {
            }

            if (!alongside.Cancelled)
            {
                FinishPassAlongside();
                return;
            }

            DropPassAlongside();
        }

        _onFrameTimestamps?.Invoke();
        _knownPts = [.. _probesInProcess
            ? InProcessProbe.FrameTimestamps(_path, _ffmpegDirectory, _inputOptions, cancellationToken, ProbedStream())
            : FrameTimestamps(_ffprobe, _path, _inputOptions, cancellationToken)];
        _startsOver = StartsOver(_knownPts);
        _ptsPending = false;
    }

    /// <summary>Whether the first frame's chroma location and colour tags were read (by this reader or a chunk's sharing its probe).</summary>
    internal bool FrameTagsRead => _frameTags?.IsValueCreated == true;

    /// <summary>
    /// Where the chroma samples sit, which OpenCV's converter (sws_scale_frame) takes from the frame; ffmpeg's command line
    /// loses it on the way to its filters, so the executable's scale filter is told (every format but 8-bit 4:2:0, whose
    /// unscaled conversion doesn't interpolate chroma). Reads the first frame's tags where they're wanted.
    /// </summary>
    string? ChromaLocation => _colours.Value.ChromaLocation;

    /// <summary>
    /// _yuv420 (FastYuv) configured for this video's layout and colours; null without a converter (without reading the
    /// first frame's tags: the default path never needs them) or where it declines the video.
    /// </summary>
    YuvConversion? YuvForVideo => _yuv420 is null ? null : _colours.Value.YuvForVideo;

    /// <summary><see cref="Colours"/> from the stream's entries, with the first frame's tags over them where those are wanted.</summary>
    Colours ReadColours(Dictionary<string, string> streamEntries)
    {
        var stream = new Dictionary<string, string>(streamEntries);
        if (_frameTags is { } frameTags)
            PreferFrameTags(stream, frameTags.Value);
        string? chromaLocation = stream.GetValueOrDefault("chroma_location") is { } loc and not ("unspecified" or "unknown" or "") ? loc : null;
        var colour = ColourOf(stream, chromaLocation);

        // The raw-YUV pipe (FastYuv on the executable): ffmpeg sets its output up with the first frame's colour tags, and
        // when a later frame's matrix or range differs (a spliced or concatenated stream) it reconfigures and converts
        // that frame's samples to the first frame's tags (through RGB), so FastYuv would read other samples than the
        // decoder's. Labelled with the first frame's tags, every frame reaches the pipe untouched. A yuvj format keeps
        // its full range: labelled otherwise, ffmpeg converts it.
        string yuvLabels = YuvLabels(_pixelFormat, stream.GetValueOrDefault("color_space"), stream.GetValueOrDefault("color_range"));

        return new(chromaLocation, YuvConversionFor(colour), yuvLabels, colour, streamEntries);
    }

    /// <summary>
    /// The colours a frame with these tags (the decoder's names; null where unspecified) is converted with: its own over
    /// the stream's, as <see cref="ReadColours"/> takes the first frame's, so a frame with the first frame's tags gets the
    /// video's.
    /// </summary>
    internal FrameColour ColourOf(string? colorSpace, string? colorRange, string? chromaLocation, bool interlaced = false)
    {
        var stream = new Dictionary<string, string>(_colours.Value.Stream);
        PreferFrameTag(stream, "color_space", colorSpace);
        PreferFrameTag(stream, "color_range", colorRange);
        PreferFrameTag(stream, "chroma_location", chromaLocation);
        return ColourOf(stream,
            stream.GetValueOrDefault("chroma_location") is { } loc and not ("unspecified" or "unknown" or "") ? loc : null,
            interlaced && FieldsDiffer);
    }

    /// <summary>
    /// Whether frames flagged interlaced are converted to BGR field by field, each field a picture of its own: what
    /// opencv-python 5.1 (FFmpeg 9), which scenedetect 0.7.4 is compared with, gives scenedetect. The older modes convert
    /// every frame as progressive, as ShotDetector always did. Deinterlaced frames are progressive.
    /// </summary>
    internal static bool ConvertsByField(PySceneDetectVersion compatibility, bool deinterlaced) =>
        compatibility >= PySceneDetectVersion.V0_7_4 && !deinterlaced;

    /// <summary>
    /// Whether a frame of this format and height can be converted field by field: its bottom field has the chroma rows its
    /// height asks for. 4:2:0 of a height of 4n + 2 (486) doesn't: FFmpeg 9 reads a row past the plane there and FFmpeg
    /// 8.1.4 refuses, so such frames are converted as progressive ones (README, "Where this differs from PySceneDetect").
    /// </summary>
    internal static bool FieldsFit(string pixelFormat, int height)
    {
        int shift = pixelFormat.StartsWith("yuv410", StringComparison.Ordinal) ? 2
            : pixelFormat.Contains("420", StringComparison.Ordinal) || pixelFormat.Contains("440", StringComparison.Ordinal)
                || pixelFormat is "nv12" or "nv21" || pixelFormat.StartsWith("p01", StringComparison.Ordinal) ? 1 : 0;
        int bottom = height >> 1, rows = (1 << shift) - 1;
        return bottom > 0 && 2 * ((bottom + rows) >> shift) <= (height + rows) >> shift;
    }

    /// <summary>
    /// Whether this video's frames flagged interlaced convert to other pixels field by field, on the YUV pipelines'
    /// layouts. 8-bit 4:2:2 whose fields have even heights doesn't: every row has its own chroma row and nothing is
    /// interpolated.
    /// </summary>
    bool FieldsDiffer => _byField && FieldsFit(_pixelFormat, _codedSize.H) && (!Yuv422 || _codedSize.H % 4 != 0);

    /// <summary>The colours of a frame whose tags (over the stream's) are <paramref name="stream"/>.</summary>
    FrameColour ColourOf(Dictionary<string, string> stream, string? chromaLocation, bool byField = false)
    {
        // Like OpenCV with FFmpeg 8 (and ffmpeg's own scale filter), conversion follows the colour tags.
        bool fullRange = _pixelFormat is "yuvj420p" or "yuvj422p" || stream.GetValueOrDefault("color_range") == "pc";
        string colorSpace = _alwaysBt601 ? "bt470bg" : stream.GetValueOrDefault("color_space", "");
        return new(colorSpace, fullRange, Interpolates || (byField && _codedSize.H % 4 != 0) ? chromaLocation : null, byField);
    }

    /// <summary>_yuv420 configured for this video's layout and these colours; null where it declines them.</summary>
    internal YuvConversion? YuvConversionFor(FrameColour colour)
    {
        var (colorSpace, fullRange, chromaLocation, byField) = colour;
        if (byField)
        {
            return (_yuv420 as IYuvInterlacedConverter)?.ForInterlaced(_pixelFormat, colorSpace, fullRange, chromaLocation, _codedSize.W, _codedSize.H) is { } fields
                ? new(fields.RowToBgr, fields.FrameToBgr, fields as IYuvChromaRows)
                : null;
        }

        // 4:2:2 when the converter does that too (FastYuv's does): swscale takes the same unscaled converter for it. 10-bit
        // 4:2:0 too: swscale scales that one (interpolating the chroma from where it sits), so its converter is for the
        // size and chroma location as well, and declines sizes it doesn't reproduce.
        // 8-bit of an odd height: swscale scales that too (its unscaled converter needs an even height), as 10-bit.
        if (!TenBit && _codedSize.H % 2 != 0)
        {
            return (_yuv420 as IYuvOddHeightConverter)?.ForOddHeight(_pixelFormat, colorSpace, fullRange, chromaLocation, _codedSize.W, _codedSize.H) is { } odd
                ? new(odd.RowToBgr, odd.FrameToBgr, odd as IYuvChromaRows)
                : null;
        }

        return _pixelFormat switch
        {
            "yuv420p" or "yuvj420p" => _yuv420?.ForColor(colorSpace, fullRange) is { } c420 ? new(c420.RowToBgr, ChromaRows: c420 as IYuvChromaRows) : null,
            "yuv422p" or "yuvj422p" => (_yuv420 as IYuv422Converter)?.ForColor(colorSpace, fullRange) is { } c422
                ? new(c422.RowToBgr, ChromaRows: c422 as IYuvChromaRows)
                : null,

            // A frame at a time when the converter does that too (FastYuv's does): each chroma row filtered once per frame.
            "yuv420p10le" => (_yuv420 as IYuv420P10Converter)?.ForVideo(colorSpace, fullRange, chromaLocation, _codedSize.W, _codedSize.H) is { } c10
                ? new(c10.RowToBgr, c10 is IYuv420P10FrameConverter f ? f.FrameToBgr : null, c10 as IYuvChromaRows)
                : null,
            _ => null,
        };
    }

    static List<long> FrameTimestamps(string ffprobe, string path, string[] inputOptions, CancellationToken ct)
    {
        using var pass = new TimestampPass(ffprobe, path, inputOptions, ct);
        var result = new List<long>();
        while (pass.TakeNext(result, ct))
        {
        }

        ct.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>The pass alongside the executable's read has given every timestamp: they're the frames' from now on.</summary>
    void FinishPassAlongside()
    {
        _knownPts = [.. _collectedPts];
        _startsOver = StartsOver(_knownPts);
        _ptsPending = false;
        DropPassAlongside();
    }

    /// <summary>Stops the pass alongside the executable's read (if still running); a later one starts over.</summary>
    void DropPassAlongside()
    {
        if (_passAlongside is null)
            return;
        _passAlongside.Dispose();
        _passAlongside = null;
        if (_ptsPending)
            _collectedPts.Clear();
    }

    /// <summary>Tests: the last pass started alongside the executable's read, null if none was.</summary>
    internal TimestampPass? LastPassAlongside { get; private set; }

    /// <summary>
    /// The packet of a frame the executable decoded (from its showinfo time, <paramref name="seconds"/>): while MPEG-PS's
    /// timestamps arrive from the pass alongside, over those so far, waiting for more where they don't settle it, and
    /// over all of them once it has ended (as <see cref="PacketOfArrived"/> in-process); else from the list.
    /// </summary>
    int PacketOfFromPass(double seconds, int previous, CancellationToken cancellationToken)
    {
        while (_ptsPending && _passAlongside is { } pass)
        {
            var arrived = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_collectedPts);
            if (PacketOf(arrived, _timeBase, Fps.Value, seconds, previous, complete: false) is { } packet)
                return packet;
            if (!pass.TakeNext(_collectedPts, cancellationToken))
            {
                if (pass.Cancelled)
                    DropPassAlongside();
                else
                    FinishPassAlongside();
            }
        }

        return PacketOf(seconds, previous);
    }

    /// <summary>
    /// Whether the first frame a seek for <paramref name="startFrame"/> gave (its absolute time) is after that frame's:
    /// more than half a frame after it, or nearer the next frame's time than its own, so the frames between were lost.
    /// The second where the next frame follows within half a frame: at a join of two copied streams (a concatenation),
    /// the next copy's keyframe can come 0.016 s after the last frame at 25 fps, and the seek land there.
    /// </summary>
    internal bool SeekLandedLate(double seconds, int startFrame) =>
        seconds > Pts[startFrame] * _timeBase + 0.5 / Fps.Value
        || (startFrame + 1 < Pts.Length && seconds > (Pts[startFrame] + Pts[startFrame + 1]) / 2.0 * _timeBase);

    /// <summary>The time halfway between frame <paramref name="frame"/> and the one before it, in seconds.</summary>
    double BetweenFrames(int frame) => (Pts[frame - 1] + Pts[frame]) / 2.0 * _timeBase;

    /// <summary>How many frames early a seek goes after one that landed late <paramref name="seekBack"/> frames early.</summary>
    internal static int SeekBackAgain(int seekBack) => seekBack * 16;

    /// <summary>
    /// The packet a decoded frame is, from its absolute showinfo time: the first packet after
    /// <paramref name="previous"/> within half a frame of it; if none is (a time the packet list doesn't
    /// have), simply the next one. A time before the previous packet's (timestamps that start over, as in two
    /// streams joined) is looked up from the start: scenedetect labels frames by their time, so its numbers go
    /// back there too.
    /// </summary>
    int PacketOf(double seconds, int previous) => PacketOf(Pts, _timeBase, Fps.Value, seconds, previous, complete: true)!.Value;

    /// <summary>
    /// <see cref="PacketOf(double, int)"/> over <paramref name="pts"/> (seconds per unit <paramref name="timeBase"/>). When
    /// the list isn't <paramref name="complete"/> (MPEG-PS's timestamps as they arrive, up to this frame's), null where the
    /// answer depends on the timestamps still to come: the search ran past the last one without deciding.
    /// </summary>
    internal static int? PacketOf(ReadOnlySpan<long> pts, double timeBase, double fps, double seconds, int previous, bool complete)
    {
        double tolerance = 0.5 / fps;
        if (previous >= 0 && previous < pts.Length && seconds < pts[previous] * timeBase - tolerance)
            previous = -1;
        for (int i = previous + 1; i < pts.Length; i++)
        {
            double t = pts[i] * timeBase;
            if (Math.Abs(t - seconds) <= tolerance)
                return i;
            if (t > seconds + tolerance)
                return Math.Min(previous + 1, Math.Max(pts.Length - 1, 0));
        }

        return complete ? Math.Min(previous + 1, Math.Max(pts.Length - 1, 0)) : null;
    }

    /// <summary>
    /// The packet of a frame decoded in-process (from its decoder time, <paramref name="seconds"/>): while MPEG-PS's
    /// timestamps arrive with the frames, over those so far (<paramref name="value"/>, this frame's, added), and from the
    /// decoding pass's list (taken then) once the answer would depend on frames still to come; else as the executable's.
    /// </summary>
    int PacketOfArrived(double seconds, int previous, long value, bool collecting, CancellationToken cancellationToken)
    {
        if (collecting && _ptsPending)
        {
            _collectedPts.Add(value);
            if (PacketOf(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_collectedPts), _timeBase, Fps.Value, seconds, previous, complete: false) is { } packet)
                return packet;
            TakeTimestampPass(cancellationToken);
        }

        return PacketOf(seconds, previous);
    }

    /// <summary>An ffmpeg/ffprobe failure, explained when it is the common streaming one.</summary>
    static ShotDetectionException Failed(ShotDetectionError reason, string message, Exception? inner = null) =>
        message.Contains("moov atom not found") || (message.Contains("mp4,m4a,3gp,3g2,mj2 @") && message.Contains("partial file"))
            ? new ShotDetectionException(ShotDetectionError.InvalidInput,
                "The stream's container headers aren't at the start (an mp4 without \"faststart\"), so it can't be "
                + "read as a stream. Use mkv/webm/ts/mov, an mp4 written with -movflags +faststart, or a file path.",
                inner)
            : new ShotDetectionException(reason, message, inner);

    /// <summary>
    /// MPEG-1/2, MJPEG and MPEG-4 Part 2 with FFmpeg's C IDCT (in-process too, FrameDecoderOptions.CodecOptions): x86's
    /// default, its SIMD IDCT, gives the same frames, ARM's NEON one rounds differently, so every platform decodes these as
    /// x86 (and OpenCV there) does. Not MPEG-4 that FFmpeg decodes with the Xvid IDCT (<paramref name="xvidIdct"/>, see
    /// <see cref="Mpeg4Idct"/>), the same on every platform and not the C one; nor MPEG-4 not known to be either (null).
    /// </summary>
    internal static string[] IdctOptions(string codec, bool? xvidIdct = null) =>
        codec is "mpeg1video" or "mpeg2video" or "mjpeg" || (codec == "mpeg4" && xvidIdct == false) ? ["-idct", "simple"] : [];

    /// <summary>The decoder's options: the caller's (<see cref="DetectionOptions.CodecOptions"/>) over <see cref="IdctOptions"/>.</summary>
    Dictionary<string, string> DecoderOptions()
    {
        var options = new Dictionary<string, string>(_codecOptions);
        if (IdctOptions(Codec, _xvidIdct) is [var name, var value])
            options.TryAdd(name[1..], value);
        return options;
    }

    /// <summary>
    /// <see cref="DecoderOptions"/> as the ffmpeg executable's arguments. Its command line would take any name it knows (<c>ss</c>
    /// seeks, <c>t</c> stops early), so the caller's must be among the options ffmpeg lists for decoders; one another
    /// decoder has is refused once ffmpeg says that this one didn't use it (<see cref="UnusedCodecOption"/>).
    /// </summary>
    string[] DecoderArgs(CancellationToken cancellationToken)
    {
        if (_codecOptions.Count > 0)
        {
            var known = DecoderOptionsByFfmpeg.GetOrAdd(FfmpegExe,
                exe => ParseDecoderOptions(Run(exe, ["-hide_banner", "-h", "full"], cancellationToken, failure: ShotDetectionError.FfmpegNotFound)));
            foreach (string name in _codecOptions.Keys)
            {
                if (!known.Contains(name))
                    throw NoSuchCodecOption(name);
            }
        }

        return [.. DecoderOptions().SelectMany(o => new[] { "-" + o.Key, o.Value })];
    }

    static readonly ConcurrentDictionary<string, HashSet<string>> DecoderOptionsByFfmpeg = new(StringComparer.Ordinal);

    /// <summary>
    /// The video decoding options in <c>ffmpeg -h full</c>: libavcodec's sections, which come before libavformat's (its
    /// demuxers mark some of theirs the same way).
    /// </summary>
    internal static HashSet<string> ParseDecoderOptions(string help)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        bool codecs = false;
        foreach (string line in help.Split('\n'))
        {
            if (line.StartsWith("AVCodecContext AVOptions:", StringComparison.Ordinal))
                codecs = true;
            else if (line.StartsWith("AVFormatContext AVOptions:", StringComparison.Ordinal))
                break;
            else if (codecs && DecoderOptionLine().Match(line) is { Success: true } option)
                names.Add(option.Groups[1].Value);
        }

        return names;
    }

    /// <summary>The caller's codec options, copied; the ones that are options of ours are refused.</summary>
    static Dictionary<string, string> CheckedCodecOptions(IReadOnlyDictionary<string, string>? options)
    {
        var copy = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in options ?? new Dictionary<string, string>())
        {
            if (name == "threads")
                throw new ArgumentException("CodecOptions can't set threads: use DecodeThreads.");
            if (name == "max_pixels")
                throw new ArgumentException("CodecOptions can't set max_pixels, the limit on a frame's size.");
            copy.Add(name, value ?? throw new ArgumentException($"CodecOptions: {name} has no value."));
        }

        return copy;
    }

    static ArgumentException NoSuchCodecOption(string name) => new($"CodecOptions: this video's decoder has no option {name}.");

    /// <summary><see cref="DetectionResult.Warnings"/>' line for a run with <see cref="DetectionOptions.CodecOptions"/>, else null.</summary>
    internal string? CodecOptionsWarning => _codecOptions.Count == 0
        ? null
        : "decoded with CodecOptions (" + string.Join(", ", _codecOptions.OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => $"{o.Key}={o.Value}"))
            + "): the results can differ from PySceneDetect's";

    /// <summary>MPEG-4 Part 2: whether FFmpeg's decoder takes the Xvid IDCT for this input; null for other codecs or when not known.</summary>
    internal bool? UsesXvidIdct => _xvidIdct;

    /// <summary>
    /// <see cref="Mpeg4Idct.UsesXvidIdct"/> for this input: the codec tag, extradata and first video packet from FFmpeg's
    /// libraries when they probed it, else from ffprobe (<see cref="XvidIdctArgs"/>); a Stream's from its first bytes.
    /// Null when they can't be read (the decoder's default IDCT then).
    /// </summary>
    bool? XvidIdct(string path, string ffprobe, CancellationToken cancellationToken)
    {
        byte[]? prefix = _stream is null ? null : _prefix;
        try
        {
            return _probesInProcess
                ? InProcessProbe.XvidIdct(path, _ffmpegDirectory, _inputOptions, ProbedStream(), cancellationToken)
                : XvidIdct(Run(ffprobe, XvidIdctArgs(path, _inputOptions), cancellationToken, stdin: prefix));
        }
        catch (Exception e) when (e is ShotDetectionException or FrameReader.FrameReaderException)
        {
            return null;
        }
    }

    /// <summary>
    /// The first decoded frame's chroma location and colour tags (<see cref="FrameTagsArgs"/>' output): from FFmpeg's
    /// libraries when they probed the input, else from ffprobe; a Stream's from its first bytes. Null when no frame
    /// decodes (the stream's tags then).
    /// </summary>
    string? FrameTags(string path, string ffprobe, CancellationToken cancellationToken)
    {
        byte[]? prefix = _stream is null ? null : _prefix;
        try
        {
            return _probesInProcess
                ? InProcessProbe.FrameTags(path, _ffmpegDirectory, _inputOptions, ProbedStream(), cancellationToken)
                : Run(ffprobe, FrameTagsArgs(path, _inputOptions), cancellationToken, stdin: prefix);
        }
        catch (Exception e) when (e is ShotDetectionException or FrameReader.FrameReaderException)
        {
            return null;
        }
    }

    // The colour spaces ffmpeg's setparams takes by name (ffprobe's names; "reserved" and the like are labelled unknown).
    static readonly HashSet<string> SetParamsColorSpaces =
    [
        "gbr", "bt709", "unknown", "fcc", "bt470bg", "smpte170m", "smpte240m", "ycgco", "ycgco-re", "ycgco-ro", "bt2020nc",
        "bt2020c", "smpte2085", "chroma-derived-nc", "chroma-derived-c", "ictcp", "ipt-c2",
    ];

    /// <summary>
    /// The raw-YUV pipe's setparams filter, labelling every frame with the first frame's colour tags: a matrix setparams
    /// can't name and a range other than tv or pc are unknown, and a yuvj format is full range whatever it says.
    /// </summary>
    internal static string YuvLabels(string pixelFormat, string? colorSpace, string? colorRange)
    {
        string space = colorSpace is { } cs && SetParamsColorSpaces.Contains(cs) ? cs : "unknown";
        string range = pixelFormat.StartsWith("yuvj", StringComparison.Ordinal) ? "pc"
            : colorRange is "tv" or "pc" ? colorRange : "unknown";
        return $"setparams=colorspace={space}:range={range}";
    }

    /// <summary>
    /// Whether FFmpeg's image2 demuxer reads this path as a numbered sequence (av_filename_number_test): every '%' starts
    /// "%%" (a literal percent) or digits then 'd', and there is exactly one such number ("frames/%04d.png"). Anything
    /// else, such as "My%20Video.mp4", is a plain file name, which takes no frame rate.
    /// </summary>
    internal static bool IsImageSequencePattern(string path)
    {
        bool number = false;
        for (int i = 0; i < path.Length; i++)
        {
            if (path[i] != '%')
                continue;
            int j = i + 1;
            while (j < path.Length && char.IsAsciiDigit(path[j]))
                j++;
            if (j == path.Length)
                return false;
            if (path[j] == 'd')
            {
                if (number)
                    return false;
                number = true;
            }
            else if (path[j] != '%')
            {
                return false;
            }

            i = j;
        }

        return number;
    }

    /// <summary>ffprobe's arguments for the first video frame's chroma location and colour tags (it decodes that frame only).</summary>
    internal static string[] FrameTagsArgs(string path, string[] inputOptions) =>
        ["-v", "error", .. inputOptions, "-select_streams", "v:0", "-read_intervals", "%+#1",
            "-show_entries", "frame=chroma_location,color_space,color_range", "-of", "default=nw=1", "-i", path];

    /// <summary>
    /// The frame's chroma location, colour space and range (<paramref name="frameTags"/>, ffprobe's frame entries) in
    /// <paramref name="stream"/>'s place, each where the frame has one: the decoder's values, which a container's header
    /// can contradict.
    /// </summary>
    internal static void PreferFrameTags(Dictionary<string, string> stream, string? frameTags)
    {
        foreach (var line in (frameTags ?? "").Split('\n', StringSplitOptions.TrimEntries))
        {
            int eq = line.IndexOf('=');
            if (eq < 0)
                continue;
            PreferFrameTag(stream, line[..eq], line[(eq + 1)..]);
        }
    }

    /// <summary>One of a frame's tags over the stream's, where the frame says one.</summary>
    static void PreferFrameTag(Dictionary<string, string> stream, string key, string? value)
    {
        if (key is "chroma_location" or "color_space" or "color_range" && value is not (null or "unspecified" or "unknown" or ""))
            stream[key] = value;
    }

    /// <summary>ffprobe's arguments for the codec tag, extradata and first packet of the first video stream (hex dumps).</summary>
    internal static string[] XvidIdctArgs(string path, string[] inputOptions) =>
        ["-v", "error", .. inputOptions, "-select_streams", "v:0", "-show_entries", "stream=codec_tag_string,extradata:packet=data",
            "-show_data", "-read_intervals", "%+#1", "-of", "default=nw=1", "-i", path];

    /// <summary><see cref="Mpeg4Idct.UsesXvidIdct"/> from <see cref="XvidIdctArgs"/>' output; null without a packet.</summary>
    internal static bool? XvidIdct(string probed)
    {
        string tag = "";
        List<byte> extradata = [];
        List<byte>? packet = null, into = null;
        foreach (var raw in probed.Split('\n'))
        {
            string line = raw.TrimEnd('\r');

            // A hex dump line: "00000010: 0120 00bc 0406 ...  . ......", the bytes in the 39 characters after the offset.
            if (into is not null && line.Length > 10 && line[8] == ':' && line[9] == ' ')
            {
                var hex = line.AsSpan(10, Math.Min(39, line.Length - 10));
                for (int i = 0; i + 1 < hex.Length; i++)
                {
                    if (hex[i] == ' ')
                        continue;
                    into.Add(byte.Parse(hex.Slice(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    i++;
                }

                continue;
            }

            into = null;
            if (line.StartsWith("codec_tag_string=", StringComparison.Ordinal))
                tag = line["codec_tag_string=".Length..];
            else if (line == "extradata=")
                into = extradata;
            else if (line == "data=" && packet is null)
                into = packet = [];
        }

        return packet is null ? null : Mpeg4Idct.UsesXvidIdct(tag, [.. extradata], [.. packet]);
    }

    /// <summary>
    /// ffmpeg's decoder option against crafted files claiming huge frames (FrameReader's default, which in-process decoding
    /// gets): a frame of more than 8192 x 8192 pixels fails to decode.
    /// </summary>
    internal static readonly string[] MaxPixels = ["-max_pixels", FrameReader.FrameDecoderOptions.DefaultMaxPixels.ToString(CultureInfo.InvariantCulture)];

    /// <summary>
    /// A Stream's input (pipe:0, or FrameReader's own I/O in-process): nothing it names may open another protocol (a
    /// playlist piped in would otherwise reach files or the network), as a file reads only as a file.
    /// </summary>
    internal static readonly string[] StreamInputOptions = ["-protocol_whitelist", "pipe"];

    /// <summary>
    /// What <see cref="VideoDecoder.Auto"/> adds to an in-process failure to open an http or https URL, which it doesn't
    /// hand to the ffmpeg executable.
    /// </summary>
    internal const string AutoHttpRefusal = " (FFmpeg's libraries, in-process: Auto doesn't take an http or https URL on to the ffmpeg "
        + "executable, which doesn't check the certificates of the https segments, keys and variants it fetches; "
        + "Decoder = FfmpegProcess, --decoder process, uses it)";

    static bool IsHttp(string? path) =>
        Uri.TryCreate(path, UriKind.Absolute, out var url) && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp);

    static bool IsUrl(string path) =>
        Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.Scheme.Length > 1 && uri.Scheme != Uri.UriSchemeFile;

    /// <summary>
    /// <see cref="DetectionResult.Warnings"/>' line for an http or https HLS playlist decoded by an ffmpeg executable
    /// older than FFmpeg 9, else null: such an executable checks an https playlist's own certificate, but opens its
    /// segments, keys and variants without the check (FFmpeg's HLS demuxer doesn't pass tls_verify on, and an http
    /// playlist's input has none to pass), so any of them on https goes unchecked; in-process, FrameReader checks them
    /// too. FFmpeg 9 (libavformat 63) checks every https connection by default, so it gets no warning
    /// (docs/decisions/2026-11-03-hls-warning-ffmpeg-9.md); <paramref name="libavformatMajor"/> is asked only when the
    /// rest would warn, and an unknown version (null) warns. The playlist isn't read to see whether it names any https
    /// entry. A local playlist can't reach https (its whitelist is file,crypto).
    /// </summary>
    internal static string? ExecutableHlsWarning(string? path, string container, bool decodedInProcess, Func<int?> libavformatMajor) =>
        !decodedInProcess && container == "hls" && IsHttp(path) && !(libavformatMajor() >= 63)
            ? "decoded by an ffmpeg older than FFmpeg 9, which fetches any https segments, keys and variants without "
            + "checking their certificates; FFmpeg 9 and in-process decoding (the FrameReader.Native packages) check them."
            : null;

    /// <summary>
    /// FFmpeg options for an input path or URL: only the protocols it needs. A file (a plain path, or an FFmpeg
    /// pseudo-protocol string such as concat: or subfile:, which then fails) reads as a file; an http(s) or rtsp URL its
    /// own family, a second layer over FFmpeg's checks of what it serves (an HLS playlist's entries); another network
    /// URL (scheme://host: srt, udp, rtmp...) none, as before.
    /// </summary>
    internal static string[] InputOptions(string path)
    {
        string[] files = ["-protocol_whitelist", "file,crypto"];
        if (!IsUrl(path))
            return files;
        string scheme = new Uri(path).Scheme.ToLowerInvariant();
        return scheme switch
        {
            // A read that waits more than 30 s fails rather than hanging (rw_timeout, in microseconds); https checks the
            // server's certificate (tls_verify, which FFmpeg 8 leaves off; FrameReader turns it on in-process too). Not
            // for http: nothing there takes tls_verify, and ffmpeg refuses an option nothing took.
            "http" => ["-protocol_whitelist", "http,https,tcp,tls,crypto,httpproxy", "-rw_timeout", "30000000"],
            "https" => ["-protocol_whitelist", "http,https,tcp,tls,crypto,httpproxy", "-rw_timeout", "30000000", "-tls_verify", "1"],
            "rtsp" or "rtsps" => ["-protocol_whitelist", "rtsp,rtsps,rtp,srtp,udp,tcp,tls"],
            _ when path.StartsWith(scheme + "://", StringComparison.OrdinalIgnoreCase) => [],
            _ => files,
        };
    }

    /// <summary>
    /// Whether an MP4/MOV's media data (mdat) comes before its headers (moov) in these first bytes: an mp4 without
    /// "faststart", which can't be read from a pipe. False for other containers and when the bytes don't tell.
    /// </summary>
    internal static bool HeadersLast(ReadOnlySpan<byte> data)
    {
        long pos = 0;
        while (pos + 8 <= data.Length)
        {
            var box = data[(int)pos..];
            long size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(box);
            var type = box.Slice(4, 4);
            if (pos == 0 && !(type.SequenceEqual("ftyp"u8) || type.SequenceEqual("wide"u8) || type.SequenceEqual("free"u8)
                || type.SequenceEqual("skip"u8) || type.SequenceEqual("mdat"u8) || type.SequenceEqual("moov"u8)))
            {
                return false; // not an ISO media file
            }

            if (type.SequenceEqual("moov"u8))
                return false;
            if (type.SequenceEqual("mdat"u8))
                return true;
            if (size == 1)
            {
                if (box.Length < 16)
                    return false;
                size = (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(box[8..]);
            }

            if (size < 8)
                return false; // to the end of the file (0), or not a box
            pos += size;
        }

        return false;
    }

    /// <summary>
    /// ffprobe's decoding pass for per-frame timestamps: it decodes, so it gets the input's options (protocols, timeout,
    /// certificate check) and the frame size cap like every other read.
    /// </summary>
    internal static string[] FrameTimestampsArgs(string path, string[] inputOptions) =>
        ["-v", "error", .. inputOptions, .. MaxPixels, "-select_streams", "v:0", "-show_entries", "frame=pts,pkt_dts", "-of", "default=nw=1", "-i", path];

    /// <summary>
    /// The whole stream (<paramref name="prefix"/>, already read, then the rest) in a temporary file, deleted when the
    /// result is disposed: for an mp4 without "faststart", whose headers come last.
    /// </summary>
    internal static TempFile Spill(byte[] prefix, Stream video, CancellationToken cancellationToken)
    {
        var file = new TempFile("spill.mp4");
        try
        {
            using var output = File.Create(file.Path);
            output.Write(prefix);
            var buffer = new byte[1 << 20];
            int n;
            while ((n = video.Read(buffer)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                output.Write(buffer, 0, n);
            }

            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    internal static byte[] ReadPrefix(Stream video, int bytes, CancellationToken cancellationToken)
    {
        var buffer = new byte[bytes];
        int total = 0;
        while (total < bytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int n = video.Read(buffer, total, bytes - total);
            if (n == 0)
                break;
            total += n;
        }

        return buffer[..total];
    }

    /// <summary>
    /// The decoded frame's position as PySceneDetect's OpenCV backend reports it: CAP_PROP_POS_MSEC
    /// ((pts - start) * time_base * 1000) rounded to µs, or (frame - 1) / fps when that is not positive.
    /// Assumes OpenCV's best-effort timestamps equal the sorted packet pts, which holds for the
    /// sample clips (mp4, mov, m4v, mkv, ogg) but not for every stream (e.g. missing pts).
    /// </summary>
    public FrameTime Position(int frame)
    {
        if (_frames is not null)
            return FramePosition(frame);
        int packet = frame - _liveStart is int k && k >= 0 && k < _livePackets.Count ? _livePackets[k] : frame;
        long? pts = Streaming ? (frame < _livePts.Count ? _livePts[frame] : null)
            : _ptsPending && packet < _collectedPts.Count ? _collectedPts[packet]
            : packet < Pts.Length ? Pts[packet] : null;
        if (pts is { } p)
        {
            double ms = (Streaming ? p : p - _startPts) * _timeBase * 1000;
            long micros = (long)Math.Round(ms * 1000);
            if (micros > 0)
                return FrameTime.Pts(micros, 1_000_000, Fps);
        }

        // PySceneDetect's fallback uses frame_number - 1 with frame_number already advanced, i.e. this frame.
        return FrameTime.Pts((long)frame * Fps.Den, Fps.Num, Fps);
    }

    /// <summary>
    /// The frame PySceneDetect's OpenCV backend reads after seek(seconds): FrameTimecode(seconds).frame_num,
    /// i.e. Python's round(seconds * fps), ties to even on the double product. Matched scenedetect on
    /// all 120 thumbnails probed across 24, 25 and 29.97 fps clips.
    /// Differs: for variable frame rate video OpenCV reads forward to correct its estimate; this
    /// keeps the average-fps estimate, so thumbnails can be a few frames off there.
    /// </summary>
    internal int FrameAt(double seconds) => (int)Math.Round(seconds * Fps.Value);

    /// <summary>
    /// The frame a start time selects: the one scenedetect's OpenCV seek lands on for constant frame
    /// rate video (round(seconds × fps)). On variable frame rate video OpenCV's seek is an artifact of
    /// its frame counting (it can land a second off), so there this is the first frame at or after
    /// half a frame before the time instead.
    /// </summary>
    internal int SeekFrame(double seconds)
    {
        if (_frames is not null)
            return FramesSeekFrame(seconds);
        if (Streaming)
            throw new NotSupportedException("A streamed input can't be seeked; StartTime isn't available.");
        if (seconds <= 0 || Pts.Length == 0)
            return 0;

        // OpenCV counts a seek's frames from its first frame (first_frame_number), the frames' times from start_time.
        double first = FirstFrameNumber / Fps.Value;
        int estimate = Math.Clamp(FrameAt(seconds), 0, Pts.Length - 1);
        if (Math.Abs(Position(estimate).Seconds - first - seconds) <= 1.0 / Fps.Value)
            return estimate;
        double target = seconds + first - 0.5 / Fps.Value;
        int lo = 0, hi = Pts.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (Position(mid).Seconds >= target)
                hi = mid;
            else
                lo = mid + 1;
        }

        return lo;
    }

    /// <summary>
    /// OpenCV's first_frame_number: the first frame's number counted from the stream's start time (dts_to_frame_number:
    /// seconds after start_time times the rate, plus 0.5, truncated), from which its seek counts frames while the frames'
    /// times count from start_time. 0 unless ffprobe's start_pts is before the first frame, as when the video's first
    /// packet is past libavformat's probe (a video 5 s after the audio): FFmpeg then gives the stream the format's start
    /// (docs/decisions/2026-11-09-start-pts-past-the-probe.md).
    /// </summary>
    int FirstFrameNumber => Pts.Length == 0 ? 0 : (int)(Fps.Value * ((Pts[0] - _startPts) * _timeBase) + 0.5);

    /// <summary>
    /// How much later a start time lands than the frames' times say (<see cref="FirstFrameNumber"/> frames): the seek
    /// counts from the first frame, the times from start_time. Zero for frames from the caller and streams.
    /// </summary>
    internal TimeSpan SeekShift => _frames is not null || Streaming ? TimeSpan.Zero : TimeSpan.FromSeconds(FirstFrameNumber / Fps.Value);

    /// <summary>
    /// The position PySceneDetect 0.7.2 reads once decoding has stopped. OpenCV reports CAP_PROP_POS_MSEC
    /// as 0 at that point, so it is always the frame-number fallback for the last frame.
    /// The last scene ends one frame after it. 0.7.3 keeps the last frame's own position instead (#561).
    /// </summary>
    internal FrameTime PositionAfterDecoding(int frameCount) => FrameTime.Pts((long)(frameCount - 1) * Fps.Den, Fps.Num, Fps);

    /// <summary>
    /// The part of the upright frame analysed and the size the detectors see: crop like scenedetect, inclusive corners. The
    /// "effective size" its downscale factor comes from is the crop's from 0.7.4; before, it was one pixel larger in both
    /// directions (its crop setter adds 1 to the far corner and detect_scenes added 1 again), while the frame was sliced to
    /// the real crop. Reproduced as is.
    /// </summary>
    internal static ((int X, int Y, int Width, int Height) Crop, int Width, int Height) AnalysedSize(int sourceWidth, int sourceHeight, DetectionOptions o)
    {
        var crop = (X: 0, Y: 0, Width: sourceWidth, Height: sourceHeight);
        var effective = (Width: sourceWidth, Height: sourceHeight);
        if (o.Crop is { } c)
        {
            int minX = Math.Min(c.X0, c.X1), minY = Math.Min(c.Y0, c.Y1), maxX = Math.Max(c.X0, c.X1), maxY = Math.Max(c.Y0, c.Y1);
            if (minX < 0 || minY < 0)
                throw new ArgumentException("Crop coordinates must be >= 0.");
            if (minX >= sourceWidth || minY >= sourceHeight)
                throw new ArgumentException("Crop starts outside the video.");
            crop = (minX, minY, Math.Min(maxX + 1, sourceWidth) - minX, Math.Min(maxY + 1, sourceHeight) - minY);
            effective = o.Compatibility >= PySceneDetectVersion.V0_7_4 ? (crop.Width, crop.Height) : (crop.Width + 1, crop.Height + 1);
        }

        var (width, height) = o.Downscale is { } d
            ? d <= 1
                ? (crop.Width, crop.Height)
                : (Math.Max(1, (int)Math.Round(crop.Width / (double)d)), Math.Max(1, (int)Math.Round(crop.Height / (double)d)))
            : DownscaledSize(effective.Width, effective.Height, crop.Width, crop.Height);
        return (crop, width, height);
    }

    /// <summary>PySceneDetect 0.7.1's compute_downscale_factor + resize size (Python round = half to even).</summary>
    internal static (int W, int H) DownscaledSize(int width, int height, int minWidth = 256) => DownscaledSize(width, height, width, height, minWidth);

    /// <summary>The factor comes from the effective size, the result from the frame's actual size.</summary>
    internal static (int W, int H) DownscaledSize(int effectiveWidth, int effectiveHeight, int width, int height, int minWidth = 256)
    {
        int largest = Math.Max(effectiveWidth, effectiveHeight);
        if (largest < minWidth)
            return (width, height);
        double factor = largest / (double)minWidth;
        return (Math.Max(1, (int)Math.Round(width / factor)), Math.Max(1, (int)Math.Round(height / factor)));
    }

    /// <summary>
    /// The clockwise quarter turn OpenCV gives the frames, in degrees (0, 90, 180, 270): the display matrix's angle alone
    /// (-round(av_display_rotation_get), so flips are ignored), applied to the converted image (cv::rotate). ffmpeg's
    /// autorotate rotates the planes before converting and applies flips, which differs where conversion interpolates
    /// chroma (4:2:2 at 90 degrees, 10-bit): never used.
    /// </summary>
    internal int Turn => ((-_rotation) % 360 + 360) % 360;

    /// <summary>
    /// ffmpeg's filters for <see cref="Turn"/>, on bgr24: a pure rearrangement, as cv::rotate. The YUV pipelines send the
    /// planes as decoded and turn after converting
    /// (<see cref="CvResize.ResizeYuv(byte[], byte[], YuvConversion, int, int, int, int, int)"/>), as turning the planes
    /// first would differ where the chroma layout doesn't survive the turn (4:2:2 at 90 and 270, odd sizes).
    /// </summary>
    string TurnFilters => Turn switch { 90 => ",transpose=clock", 180 => ",hflip,vflip", 270 => ",transpose=cclock", _ => "" };

    /// <summary>How frames get from ffmpeg to the downscaled BGR the detectors see.</summary>
    public FramePipeline Pipeline => !_ffmpegResize && (Width, Height) != (CropRegion.Width, CropRegion.Height)

        // The converter declines what it doesn't reproduce (YuvForVideo null); an odd 8-bit height only with
        // IYuvOddHeightConverter (swscale's unscaled yuv420p/yuv422p converter needs an even one).
        ? (YuvForVideo is not null && !_sizeChanges ? YuvPipeline
            : _fullFrames || (!DecodesInProcess && !SampledPays(CropRegion.Width, CropRegion.Height, Width, Height))
                ? FramePipeline.FullFrameResize : FramePipeline.SampledBgr)
        : FramePipeline.FfmpegScale;

    /// <summary>Whether the video is 4:2:2 (yuv422p or yuvj422p): a chroma row for every row.</summary>
    bool Yuv422 => _pixelFormat is "yuv422p" or "yuvj422p";

    /// <summary>Whether the video is 10-bit 4:2:0 (yuv420p10le): two bytes a sample.</summary>
    bool TenBit => _pixelFormat == "yuv420p10le";

    /// <summary>
    /// ffmpeg's yadif for frames of <paramref name="pixelFormat"/>: above 8 bits (a format named with its byte order) on
    /// one thread, as FrameReader's in-process yadif: FFmpeg 8.1's x86 code there gives a different picture on every run
    /// with slice threads (docs/ffmpeg-yadif-16bit-report.md), and on one it equals the C code (`-cpuflags 0`).
    /// </summary>
    internal static string Yadif(string pixelFormat) =>
        pixelFormat.EndsWith("le", StringComparison.Ordinal) || pixelFormat.EndsWith("be", StringComparison.Ordinal) ? "yadif=threads=1" : "yadif";

    /// <summary>
    /// Whether swscale scales this video to BGR, interpolating the chroma from where it sits (so the chroma location
    /// matters): 10-bit, and 8-bit of an odd height (its unscaled converter needs an even one).
    /// </summary>
    bool Interpolates => TenBit || _codedSize.H % 2 != 0;

    /// <summary>The YUV pipeline for the video's layout.</summary>
    FramePipeline YuvPipeline => TenBit ? FramePipeline.Yuv420P10Sampled : Yuv422 ? FramePipeline.Yuv422Sampled : FramePipeline.Yuv420Sampled;

    /// <summary>Whether a pipeline is one of the YUV ones (raw planes from the decoder, converted where the resize reads).</summary>
    internal static bool IsYuv(FramePipeline pipeline) =>
        pipeline is FramePipeline.Yuv420Sampled or FramePipeline.Yuv422Sampled or FramePipeline.Yuv420P10Sampled;

    /// <summary>Size in bytes of one of the YUV pipelines' frames: tightly packed planes, at the decoded size.</summary>
    int YuvFrameSize => TenBit ? IYuv420P10Converter.FrameSize(_codedSize.W, _codedSize.H)
        : Yuv422 ? IYuv422Converter.FrameSize(_codedSize.W, _codedSize.H)
        : IYuv420Converter.FrameSize(_codedSize.W, _codedSize.H);

    /// <summary>
    /// Whether the ffmpeg executable should send only the pixels the resize reads (its remap filter) rather than whole
    /// frames: when they are under a quarter of the frame. Above that, remap and its looping maps cost ffmpeg more than
    /// the pipe saves (Linux, 2 CPUs: whole frames 37-41% faster at 640x360 and 426x240, where the resize reads 64% and
    /// all of the pixels; equal at 1280x534, 16%; sampled far ahead at 1080p, 7%). Same results either way.
    /// </summary>
    internal static bool SampledPays(int sourceWidth, int sourceHeight, int width, int height) =>
        Math.Min(1.0, 2.0 * width / sourceWidth) * Math.Min(1.0, 2.0 * height / sourceHeight) < 0.25;

    /// <summary>
    /// Yields every decoded frame, downscaled. A background thread drains the pipe while the caller
    /// processes the current frame, so a yielded buffer is only valid until the next one.
    /// Cancelling <paramref name="cancellationToken"/> kills ffmpeg and throws OperationCanceledException.
    /// Pipelines: "yuv420p+sampled" (with a yuv420 converter) has ffmpeg send raw yuv420p (no conversion, half the bytes of BGR)
    /// and converts only the pixels cv2.resize reads (yuv422p the same way, with a converter for it); "bgr24+resize" has
    /// ffmpeg convert whole frames; "ffmpeg-scale" has ffmpeg downscale (--ffmpeg-resize, or when no resize is needed).
    /// </summary>
    internal IEnumerable<byte[]> Frames(CancellationToken cancellationToken = default) => Frames(0, null, cancellationToken);

    // The executable's YUV pipeline met a frame of another size or pixel format than the stream's: ffmpeg scales or
    // converts such frames in YUV (to the stream's size and -pix_fmt) before the converter sees them, where OpenCV does
    // it inside its one conversion to BGR. From then on this video takes the BGR pipelines, which convert them as OpenCV
    // does. The same for a frame whose colour tags FastYuv declines.
    bool _sizeChanges;

    /// <summary>
    /// Yields frames <paramref name="startFrame"/> .. <paramref name="startFrame"/> + <paramref name="count"/> - 1
    /// (count null: to the end), downscaled; see <see cref="Frames(CancellationToken)"/>.
    /// </summary>
    /// <remarks>
    /// A seek goes <paramref name="seekBack"/> frames early. Where it lands after the wanted frame anyway (MPEG-TS has no
    /// index: libavformat's seek finds a packet by time, and decoding starts at the next keyframe after it), frames would
    /// be lost, so the read starts over from <see cref="SeekBackAgain"/> frames early, up to from the start.
    /// </remarks>
    internal IEnumerable<byte[]> Frames(int startFrame, int? count, CancellationToken cancellationToken = default, int seekBack = 2)
    {
        var frames = _decoding is { } decoding ? decoding.Frames(startFrame, count, cancellationToken, seekBack) : FramesFromCaller(startFrame, count, cancellationToken);
        return _blackDetect is null && _freezeDetect is null ? frames : Judged(frames, startFrame);
    }

    /// <summary>The detector freezedetect's options make for FrameReader (no frame rate: a duration without pts is 0).</summary>
    static FrameReader.FreezeOptions FreezeOptions(FreezeDetectOptions o) => new() { Noise = o.Noise, MinDuration = o.MinDuration };

    /// <summary>
    /// freezedetect's still pictures over the first <paramref name="count"/> frames the last read gave
    /// (<see cref="DetectionOptions.FreezeDetect"/>), from its first frame: FrameReader's detector's, or the executable's
    /// marks (a freeze_start's time is its first frame's, matched among the frames given).
    /// </summary>
    internal IReadOnlyList<FreezeSpan> FreezeSpans(int count)
    {
        if (_freezeDetector is { } d)
        {
            double tb = _freezeTimeBase;
            return [.. d.Finish(count).Select(s => new FreezeSpan(_freezeFirst + s.FirstFrame, s.EndFrame + _freezeFirst, (s.StartPts - _freezeOrigin) * tb, s.EndPts is { } e ? (e - _freezeOrigin) * tb : null)
            {
                Duration = s.DurationMicros / 1e6,
            })];
        }

        var spans = new List<FreezeSpan>();
        (int Frame, double Start)? open = null;
        double timeBase = BlackTimeBase;
        int n = Math.Min(count, _freezeFrames.Count);
        for (int i = 0; i < n; i++)
        {
            var (pts, mark) = _freezeFrames[i];
            if (mark.Start is { } start)
            {
                int at = i;
                while (at > 0 && _freezeFrames[at].Mark.Time != start)
                    at--;
                open = (_freezeFirst + at, _freezeFrames[at].Pts * timeBase);
            }

            if (mark.End && open is { } o)
            {
                spans.Add(new FreezeSpan(o.Frame, _freezeFirst + i, o.Start, pts * timeBase) { Duration = mark.Micros / 1e6 });
                open = null;
            }
        }

        if (open is { } running)
            spans.Add(new FreezeSpan(running.Frame, null, running.Start, null) { Duration = null });
        return spans;
    }

    /// <summary>
    /// The frames of a read with blackdetect's judgement of each kept in <see cref="Black"/>, in the order given (a read
    /// started again from further back gives each frame once: the judgement is the last one set before it came out).
    /// </summary>
    IEnumerable<byte[]> Judged(IEnumerable<byte[]> frames, int startFrame)
    {
        Black = null;
        _freezeFrames.Clear();
        if (!_freezeSeeded)
            _freezeDetector = null; // a range's seeded detector (SeedFrozen) holds its still picture already
        _freezeFirst = startFrame;
        foreach (var frame in frames)
        {
            if (_blackDetect is not null)
            {
                var judged = _lastBlack ?? throw new InvalidOperationException("A frame came without its black judgement.");
                (Black ??= new BlackFrames(BlackTimeBase, startFrame)).Frames.Add(judged);
            }

            // Through the executable: freezedetect's marks on the frame.
            if (_lastBlack is { Freeze: { } mark } marked)
                _freezeFrames.Add((marked.Pts, mark));
            _lastBlack = null;
            yield return frame;
        }

        if (_blackDetect is not null)
            Black ??= new BlackFrames(BlackTimeBase, startFrame);
    }

    /// <summary>
    /// blackdetect's judgement of each frame the last read gave (<see cref="DetectionOptions.BlackDetect"/>), from its
    /// first; null without it, or before a read.
    /// </summary>
    internal BlackFrames? Black { get; set; }

    /// <summary>
    /// The time base the black judgements' pts are in (av_q2d): blackdetect's input's, the stream's, or half of it after
    /// yadif, which doubles the pts.
    /// </summary>
    internal double BlackTimeBase => (_blackTimeBase ?? (_frames is not null && !_framesTimed ? 1 / _framesRate : _timeBase)) / (_deinterlace && _blackTimeBase is null ? 2 : 1);

    // The time base showinfo reports, beside blackdetect in the executable's graph.
    double? _blackTimeBase;

    /// <summary>
    /// Where a read through the executable goes on after a frame whose chroma siting isn't the one its scale filter was
    /// told: from that frame (its absolute time, <paramref name="Seconds"/>) with <paramref name="Location"/>.
    /// </summary>
    internal sealed record SitingRestart(double Seconds, string? Location);

    /// <summary>A frame's chroma siting as the executable's scale filter would be told it: its own, else the stream's.</summary>
    internal static string? SitingOf(string? frameLocation, string? streamLocation) =>
        frameLocation is not (null or "unspecified" or "unknown" or "") ? frameLocation
        : streamLocation is not (null or "unspecified" or "unknown" or "") ? streamLocation
        : null;

    /// <summary>The first frame (index into the packet list) within half a frame of <paramref name="seconds"/> or after it.</summary>
    int FirstAtOrAfter(double seconds)
    {
        int lo = 0, hi = Pts.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (Pts[mid] * _timeBase < seconds - 0.5 / Fps.Value)
                lo = mid + 1;
            else
                hi = mid;
        }

        return Math.Min(lo, Math.Max(Pts.Length - 1, 0));
    }

    /// <summary>
    /// Whether a stream's chroma siting changed midway where its frames were converted by ffmpeg's scale filter, which
    /// takes one siting (a file is read again from the change instead: <see cref="SitingRestart"/>).
    /// </summary>
    internal bool SitingChangeNotFollowed { get; private set; }

    /// <summary>How many times a read went on from a chroma siting change (<see cref="SitingRestart"/>).</summary>
    internal int SitingRestarts { get; private set; }

    /// <summary><see cref="DetectionResult.Warnings"/>' line for <see cref="SitingChangeNotFollowed"/>, else null.</summary>
    internal string? SitingChangeWarning => SitingChangeNotFollowed
        ? "the video's chroma siting changes midway; ffmpeg converted every frame of the stream with the first frame's "
        + "(a file is read again from each change), so per-frame stats after the change can differ from scenedetect's."
        : null;

    /// <summary><see cref="Frames(int, int?, CancellationToken, int)"/> for a decoded input (<see cref="IDecoding"/>).</summary>
    /// <param name="startFrame">The first frame.</param>
    /// <param name="count">How many frames; null: to the end.</param>
    /// <param name="cancellationToken">Kills ffmpeg.</param>
    /// <param name="seekBack">How many frames early a seek goes.</param>
    /// <param name="restart">
    /// Going on after a chroma siting change (files, executable, BGR pipelines): the scale filter is told its location,
    /// and the frames before the first one with it (already given: in two joined encodes the earlier one's last frames
    /// can share the later one's first times) are dropped.
    /// </param>
    IEnumerable<byte[]> FramesDecoded(int startFrame, int? count, CancellationToken cancellationToken, int seekBack, SitingRestart? restart)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (count is <= 0)
            yield break;
        if (Streaming && startFrame > 0)
            throw new NotSupportedException("A streamed input can't be seeked.");
        if (DecodesInProcess)
        {
            bool any = false;
            foreach (var frame in FramesInProcess(startFrame, count, cancellationToken, seekBack))
            {
                any = true;
                yield return frame;
            }

            // Auto: libraries that can't decode this codec (AV1 needs dav1d, which FrameReader.Native leaves out)
            // give no frames at all; the ffmpeg executable decodes it instead, from here on.
            // A Stream can't be read twice: what it gave is what there is.
            if (any || _decoder != VideoDecoder.Auto || (Pts.Length > 0 ? Pts.Length : FrameCountHint) <= startFrame || _stream is not null)
                yield break;
            _inProcessGaveNothing = true;
        }

        SpillInPlace(cancellationToken);

        // The executable: every frame's timestamp first (MPEG-PS's from the decoding pass), except MPEG-PS read from the
        // start, which runs that pass alongside the read and labels each frame from its timestamps so far
        // (PacketOfFromPass), as in-process from the frames.
        bool alongside = _ptsPending && startFrame == 0 && restart is null;
        if (alongside)
        {
            if (_passAlongside is { Cancelled: true })
                DropPassAlongside();
            _passAlongside ??= LastPassAlongside = new(_ffprobe, _path, _inputOptions, cancellationToken);
        }
        else
        {
            TakeTimestampPass(cancellationToken);
        }

        var pipeline = Pipeline;
        bool resizeHere = pipeline != FramePipeline.FfmpegScale, yuv = IsYuv(pipeline);

        // On Windows, stdout redirection uses a 4 KB pipe, which makes full-size frames crawl
        // (19 s vs 12 s for 5000 1080p frames), so ffmpeg writes to a named pipe with a big buffer.
        string pipeName = $"shotdetector_{Guid.NewGuid():N}";
        using var server = OperatingSystem.IsWindows()
            ? new NamedPipeServerStream(pipeName,
                PipeDirection.In,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, // only this user (ffmpeg, started by us) can connect
                inBufferSize: 8 << 20,
                outBufferSize: 0)
            : null;

        var psi = new ProcessStartInfo(FfmpegExe)
        {
            RedirectStandardOutput = server is null,
            RedirectStandardError = true,
            RedirectStandardInput = _stream is not null,
        };

        // Emit every decoded frame once, like OpenCV does (no CFR dup/drop).
        // Seeking exactly: which frame ffmpeg's -ss starts on depends on the codec, so seek two
        // frames early (to a keyframe before that), keep the original timestamps, and let a select
        // filter drop everything before the wanted frame's pts.
        string[] seek = [], select = [];

        // Deinterlacing after a seek, the frame before the wanted one passes the select too (and is dropped below): yadif
        // needs it for the wanted frame, and only its arrival shows that the seek decoded it (MPEG-TS can land on the
        // wanted frame itself, a keyframe; then the read starts again from further back).
        bool keepBefore = false;
        if (startFrame > 0 && startFrame < Pts.Length)
        {
            int early = Math.Max(startFrame - seekBack, 0);
            if (early > 0)
                seek = ["-ss", ((Pts[early] - _startPts) * _timeBase).ToString("R", CultureInfo.InvariantCulture), "-copyts"];
            keepBefore = _deinterlace && early > 0;

            // yadif halves the time base, so after it compare times: halfway between the frame before and the wanted one.
            select = ["-vf", _deinterlace
                ? $"select=gte(t\\,{BetweenFrames(keepBefore ? startFrame - 1 : startFrame).ToString("R", CultureInfo.InvariantCulture)})"
                : $"select=gte(pts\\,{Pts[startFrame]})"];
        }

        string[] limit = count is { } n && restart is null ? ["-frames:v", (keepBefore ? n + 1 : n).ToString(CultureInfo.InvariantCulture)] : [];

        // The crop (an exact pixel copy) comes after the colour conversion, as OpenCV converts the
        // whole frame and scenedetect slices the result; in the yuv420p pipeline it happens here instead.
        string crop = CropRegion.Width == SourceWidth && CropRegion.Height == SourceHeight
            ? ""
            : $",crop={CropRegion.Width}:{CropRegion.Height}:{CropRegion.X}:{CropRegion.Y}";

        // Each frame's timestamp is read from showinfo's log line, so ffmpeg logs at info level and the lines are
        // parsed as they arrive: when streaming there is no packet list, and for a file it says which packet it is.
        // Absolute timestamps for files, so they compare with the packet list as they are (without
        // -copyts ffmpeg shifts by the container's start, which can differ from the video stream's). Streamed too:
        // without it ffmpeg makes an MPEG-TS timestamp that starts over (two encodes joined) continue (fftools'
        // ts_discontinuity_detect), where OpenCV, libavformat alone, gives it as it is; the stderr reader below subtracts the start.
        if (seek.Length == 0)
            seek = ["-copyts"];
        string[] noStdin = _stream is null ? ["-nostdin"] : [];

        // SampledBgr: two 16-bit maps (source column and row of every pixel the resize reads, crop included)
        // that remap uses to keep just those pixels of the converted frame.
        bool sampled = pipeline == FramePipeline.SampledBgr;
        var resizer = resizeHere ? new CvResize(CropRegion.Width, CropRegion.Height, Width, Height) : null;
        string? maps = sampled ? WriteMaps(resizer!) : null;

        // Each map is read and decoded once and repeated by the loop filter (in the graph below): as looping image
        // inputs (-loop 1) ffmpeg demuxed and decoded both files again for every frame.
        string[] mapInputs = maps is null ? [] : ["-i", Path.Combine(maps, "x.pgm"), "-i", Path.Combine(maps, "y.pgm")];

        // Rotated as OpenCV does (Turn), not by ffmpeg's autorotate; not cropped to the container's clean aperture either.
        string[] args = ["-v", "info", "-nostats", .. noStdin, "-y",
            "-threads", $"{DecodeThreads}", .. seek, .. _inputOptions, .. DecoderArgs(cancellationToken), .. MaxPixels,
            .. IgnoreContainerCropping(FfmpegExe, cancellationToken), "-noautorotate", "-i", _path,
            .. mapInputs, .. sampled ? Array.Empty<string>() : ["-map", "0:v:0"], "-fps_mode", "passthrough", .. limit];

        // blackdetect (DetectionOptions.BlackDetect) on the frames detection reads, as decoded (deinterlaced when
        // deinterlacing): before the crop and the conversion. At d=0, so every run is marked (the duration is applied over
        // the whole run's judgements, chunks joined: BlackFrames.Spans); metadata=print logs each mark with its frame's pts.
        string black = _blackDetect is { } bd ? bd.Filter(0) + ",metadata=mode=print," : "";

        // freezedetect (DetectionOptions.FreezeDetect) beside it, its lines read as showinfo's: each frame's marks precede
        // the frame's showinfo line.
        string freeze = _freezeDetect is { } fd ? fd.Filter() + "," : "";
        select = ["-vf", (select.Length > 0 ? select[1] + "," : "") + black + freeze + "showinfo=checksum=0"];

        // Deinterlacing first, so the frames a seek decodes early still feed yadif, as in the copy it stands for (the
        // select keeps the frame before the wanted one: keepBefore).
        if (_deinterlace)
            select = ["-vf", Yadif(_pixelFormat) + (select.Length > 0 ? "," + select[1] : "")];

        // yadif doubles the pts (and halves the time base): the file's start in showinfo's units.
        long startScale = _deinterlace ? 2 : 1;
        string prefix = select.Length > 0 ? select[1] + "," : "";

        // The stream's size, explicitly: a frame of another size (a resolution change) is scaled to it in the same
        // conversion, as OpenCV's sws_scale_frame does into its buffer (ffmpeg would convert, then scale at the encoder).
        string? siting = restart is null ? ChromaLocation : restart.Location;
        if (siting is not null)
            siting = ScaleChromaLocation(siting, _pixelFormat, FfmpegExe, ScaleHasChromaLocation(FfmpegExe, cancellationToken));

        // Frames flagged interlaced field by field (interl=-1), as OpenCV 5.1; others are the same either way.
        string toBgr = $"scale={_codedSize.W}:{_codedSize.H}:flags=bicubic" + (_byField && FieldsFit(_pixelFormat, _codedSize.H) ? ":interl=-1" : "")
            + (siting is { } cl ? ":in_chroma_loc=" + cl : "")
            + (_alwaysBt601 ? ":in_color_matrix=bt601" : "") + ",format=bgr24" + TurnFilters;
        args = pipeline switch
        {
            // The source's own format, so ffmpeg passes the samples through untouched; turned after converting.
            FramePipeline.Yuv420Sampled or FramePipeline.Yuv422Sampled or FramePipeline.Yuv420P10Sampled => [.. args, "-vf", select[1] + "," + _colours.Value.YuvLabels, "-f", "rawvideo", "-pix_fmt", _pixelFormat],

            // Like OpenCV: SWS_BICUBIC, colour matrix and range from the stream's tags (BT.601 if untagged).
            FramePipeline.FullFrameResize => [.. args, "-vf", prefix + toBgr + crop,
                "-f", "rawvideo", "-pix_fmt", "bgr24"],
            FramePipeline.SampledBgr => [.. args, "-filter_complex",
                $"[0:v]{prefix}{toBgr}[c];[1:v]loop=loop=-1:size=1[x];[2:v]loop=loop=-1:size=1[y];[c][x][y]remap=format=color[out]", "-map", "[out]",
                "-f", "rawvideo", "-pix_fmt", "bgr24"],
            _ => [.. args, "-vf", prefix + toBgr + crop + $",scale={Width}:{Height}:flags=bilinear",
                "-f", "rawvideo", "-pix_fmt", "bgr24"],
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        psi.ArgumentList.Add(server is null ? "-" : $@"\\.\pipe\{pipeName}");

        using var proc = Start(psi);
        using var livePts = new BlockingCollection<(long Pts, bool NewLayout, string Size, FrameColourTags Tags, BlackFrame Black)>();
        string streamSize = $"{_codedSize.W}x{_codedSize.H}"; // OpenCV's buffer, as scale= in the BGR pipelines
        double liveTimeBase = _timeBase;
        if (!Streaming && restart is null)
        {
            _livePackets.Clear();
            _liveStart = startFrame;
        }

        int packetMark = _livePackets.Count; // what a restart after a siting change found already (kept)

        var log = new System.Text.StringBuilder();
        string? unusedOption = null; // said before the first frame

        // stderr: the frames' timestamps come out of it, and anything else is kept for errors.
        var stderr = Task.Run(() =>
            {
                // The YUV pipelines convert each frame with its own colour tags, as OpenCV does: its chroma siting is on
                // showinfo's frame line, its matrix and range on a line of their own after it (and any side data), which
                // showinfo prints for every frame before the frame goes on, so a frame is handed over once that line is
                // read (or, without one, at the next frame's line or the end). A tag missing from its line, or garbled
                // (ffmpeg's other threads can write into the middle of a line: the muxer's dts warnings on variable frame
                // rate), is the previous frame's.
                (long Pts, bool NewLayout, string Size, FrameColourTags Tags, BlackFrame Black)? pending = null;
                FrameColourTags previous = default;

                // blackdetect's marks (lavfi.black_start, lavfi.black_end at a frame's pts), in order, applied to each
                // frame showinfo sees at or after them: whether it is black.
                var marks = new Queue<(long Pts, bool Black)>();
                long markPts = 0;
                bool blackNow = false;

                // freezedetect's lines since the last frame: they are the next frame's.
                string? freezeStart = null;
                long? freezeMicros = null;
                bool freezeEnd = false;

                // Streamed (with -copyts, as files, so ffmpeg leaves a timestamp that starts over as it is, as OpenCV
                // does): times from the input's start, as ffmpeg's shift without -copyts gives them. The start from the
                // line under "Input #0" (the maps are inputs too), the one connection that is read.
                bool firstInput = false;
                long startMicros = 0, timeBaseNum = 1, timeBaseDen = 1;
                string? line;
                while ((line = proc.StandardError.ReadLine()) is not null)
                {
                    if (_blackDetect is not null && BlackMark(line, ref markPts, marks))
                        continue;
                    if (_freezeDetect is not null && FreezeLine(line, ref freezeStart, ref freezeMicros, ref freezeEnd))
                        continue;
                    var frame = ShowInfoLine().Match(line);
                    if (frame.Success)
                    {
                        if (pending is { } before)
                            livePts.Add(before);

                        // showinfo sees the decoded frame, before the output's -pix_fmt conversion.
                        var format = FormatField().Match(line);
                        long framePts = long.Parse(frame.Groups[1].Value, CultureInfo.InvariantCulture);
                        while (marks.TryPeek(out var mark) && mark.Pts <= framePts)
                            blackNow = marks.Dequeue().Black;

                        // Black and freeze spans from the file's start, as ffmpeg prints them without -copyts: it shifts
                        // each packet by the input's start rescaled to the stream's time base (ts_offset), which is
                        // before the video's when another stream starts first.
                        long start = Streaming ? MicrosIn(startMicros, timeBaseNum, timeBaseDen) : MicrosIn(startMicros, _streamTimeBase.Num, _streamTimeBase.Den) * startScale;
                        var judged = new BlackFrame(framePts - start,
                            blackNow,
                            _freezeDetect is null ? null : new FreezeMark(BlackSpan.Time(framePts * liveTimeBase), freezeStart, freezeMicros, freezeEnd));
                        (freezeStart, freezeMicros, freezeEnd) = (null, null, false);
                        if (Streaming)
                            framePts -= start;
                        (long, bool, string, FrameColourTags, BlackFrame) info = (framePts,
                            frame.Groups[2].Value != streamSize || (format.Success && format.Groups[1].Value != _pixelFormat),
                            frame.Groups[2].Value,
                            previous = previous with
                            {
                                ChromaLocation = SitingField(line) ?? previous.ChromaLocation,
                                Interlaced = InterlacedField(line) ?? previous.Interlaced,
                            },
                            judged);
                        if (yuv)
                            pending = info;
                        else
                            livePts.Add(info);
                        continue;
                    }

                    if (pending is { } waiting && ColourTags(line, waiting.Tags) is { } tags)
                    {
                        livePts.Add(waiting with { Tags = previous = tags });
                        pending = null;
                        continue;
                    }

                    var timeBase = TimeBaseLine().Match(line);
                    if (timeBase.Success)
                    {
                        // The filter's time base can differ from the container's (mp4: 1/1000000).
                        timeBaseNum = long.Parse(timeBase.Groups[1].Value, CultureInfo.InvariantCulture);
                        timeBaseDen = long.Parse(timeBase.Groups[2].Value, CultureInfo.InvariantCulture);
                        liveTimeBase = timeBaseNum / (double)timeBaseDen;
                        _blackTimeBase = liveTimeBase; // blackdetect's, beside showinfo
                        if (Streaming)
                            _timeBase = liveTimeBase;
                        continue;
                    }

                    if (line.StartsWith("Input #"))
                    {
                        firstInput = line.StartsWith("Input #0,");
                    }
                    else if (firstInput && InputStart(line) is { } start)
                    {
                        startMicros = start;
                        firstInput = false;
                    }

                    if (_codecOptions.Count > 0 && UnusedCodecOption().Match(line) is { Success: true } unused)
                        unusedOption = unused.Groups[1].Value;

                    if (log.Length < 16_000 && !line.StartsWith("  ") && !line.StartsWith("Input #") && !line.StartsWith("Output #") && !line.StartsWith("Stream mapping"))
                        log.AppendLine(line);
                }

                if (pending is { } last)
                    livePts.Add(last);
                livePts.CompleteAdding();
                return log.ToString();
            });

        // A Stream is fed to ffmpeg's stdin: the probed prefix first, then the rest.
        var feeder = _stream is null ? Task.CompletedTask : Task.Run(() =>
        {
            try
            {
                var stdin = proc.StandardInput.BaseStream;
                stdin.Write(_prefix);
                _stream.CopyTo(stdin);
                stdin.Close();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
            } // ffmpeg stopped reading
        });
        Stream input = server ?? proc.StandardOutput.BaseStream;
        if (server is not null)
        {
            var connected = server.WaitForConnectionAsync(cancellationToken);
            try
            {
                if (Task.WaitAny([connected, proc.WaitForExitAsync(cancellationToken)], cancellationToken) != 0)
                    throw Failed(ShotDetectionError.DecodeFailed, $"ffmpeg failed ({proc.ExitCode}): {stderr.Result}");
            }
            catch (OperationCanceledException)
            {
                Kill(proc);
                throw;
            }
        }

        // The reader thread only drains the pipe (the bottleneck); resizing happens on the caller's
        // thread. Three buffers: one being filled, one queued, one being resized/processed.
        // Cancelled by the caller's token, or by us when the caller stops iterating.
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var free = new BlockingCollection<byte[]>();
        using var full = new BlockingCollection<byte[]>();
        int readSize = yuv ? YuvFrameSize
            : sampled ? resizer!.SourceCols.Length * resizer.SourceRows.Length * 3
            : resizeHere ? CropRegion.Width * CropRegion.Height * 3
            : Width * Height * 3;
        for (int i = 0; i < 3; i++)
            free.Add(new byte[readSize]);
        var reader = Task.Run(() =>
        {
            try
            {
                while (true)
                {
                    var buffer = free.Take(cancel.Token);
                    if (input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) != buffer.Length)
                        break;
                    full.Add(buffer);
                }
            }

            // Stopped: cancelled, or (if it ever outlived the grace period below) its buffers were disposed.
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
            {
            }
            finally
            {
                try
                {
                    full.CompleteAdding();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        });

        int emitted = 0;
        bool again = false;
        int againBack = seekBack;
        var conversions = yuv ? new FrameConversions(this, null, null) : null;

        // ffmpeg's scale filter converts with one chroma siting, where OpenCV's sws_scale_frame takes each frame's: a frame
        // with another (two encodes joined) has a file read again from it with that one (SitingRestart). Not on the YUV
        // pipelines (FastYuv converts each frame with its own) nor 8-bit 4:2:0 (its unscaled conversion doesn't
        // interpolate chroma).
        bool followSiting = !yuv && _pixelFormat is not ("yuv420p" or "yuvj420p");
        string? streamSiting = followSiting ? _colours.Value.Stream.GetValueOrDefault("chroma_location") : null;
        SitingRestart? next = null;
        bool waitingForSiting = restart is not null, stopped = false;
        try
        {
            var small = new byte[Width * Height * 3];
            byte[]? previous = null;
            foreach (var buffer in full.GetConsumingEnumerable(cancel.Token))
            {
                if (previous is not null)
                    free.Add(previous);

                // The frame's timestamp precedes it on stderr; without one the frame can't be placed.
                if (!livePts.TryTake(out var info, Timeout.Infinite, cancel.Token))
                    throw Failed(ShotDetectionError.DecodeFailed, $"ffmpeg gave no timestamp for frame {_livePts.Count + _livePackets.Count}: {stderr.Result}");
                if (unusedOption is { } unused)
                    throw NoSuchCodecOption(unused);
                long pts = info.Pts;

                // The seek landed after the wanted frame: again from further back.
                if (emitted == 0 && seek.Length > 1 && SeekLandedLate(pts * liveTimeBase, startFrame))
                {
                    again = true;
                    againBack = SeekBackAgain(seekBack);
                    break;
                }

                // A new size or pixel format on a YUV pipeline: read again on a BGR pipeline (after the finally
                // below). Files only: a stream can't be read twice.
                if (yuv && info.NewLayout && _stream is null && !Streaming)
                {
                    _sizeChanges = again = true;
                    break;
                }

                // The frame's own colours' conversion; where FastYuv declines them (a matrix it lacks), the BGR pipelines
                // for this video from here on, as for a new size (the default path's frames). A stream can't be read
                // again: the first frame's conversion there.
                var conversion = yuv ? conversions!.For(info.Tags) : null;
                if (yuv && conversion is null && _stream is null && !Streaming)
                {
                    _sizeChanges = again = true;
                    break;
                }

                // Deinterlacing: the frame before the wanted one, kept for yadif, isn't given (after
                // the layout check: in a new layout it switches the read too).
                if (keepBefore && pts * liveTimeBase < BetweenFrames(startFrame))
                {
                    keepBefore = false;
                    free.Add(buffer);
                    continue;
                }

                // ... and without it first (the seek landed on the wanted frame, a keyframe, or after it), yadif had no
                // previous frame for the wanted one: again from further back.
                if (keepBefore && emitted == 0)
                {
                    again = true;
                    againBack = SeekBackAgain(seekBack);
                    break;
                }

                if (followSiting && SitingOf(info.Tags.ChromaLocation, streamSiting) is var frameSiting && frameSiting != siting)
                {
                    // Going on after a change: the frames before the one it went on from were given already.
                    if (waitingForSiting)
                    {
                        free.Add(buffer);
                        continue;
                    }

                    // A stream can't be read again. Nor does a read go back to where it went on from (it would never end).
                    if (_stream is not null || Streaming)
                    {
                        SitingChangeNotFollowed = true;
                    }
                    else if (restart is null || pts * liveTimeBase > restart.Seconds + (0.5 / Fps.Value))
                    {
                        next = new(pts * liveTimeBase, frameSiting);
                        SitingRestarts++;
                        break;
                    }
                }

                waitingForSiting = false;

                // A chunk's first frame must have the first chunk's size (ShotDetection.ScoreChunked), as in-process.
                if (FirstFrameSize is null && info.Size.Split('x') is [var w, var h])
                    FirstFrameSize = (int.Parse(w, CultureInfo.InvariantCulture), int.Parse(h, CultureInfo.InvariantCulture));
                _lastBlack = info.Black;
                if (Streaming)
                    _livePts.Add(pts); // from the input's start already (the stderr reader)
                else
                    _livePackets.Add(PacketOfFromPass(pts * liveTimeBase, _livePackets.Count > 0 ? _livePackets[^1] : startFrame - 1, cancellationToken));
                if (resizer is null)
                {
                    previous = buffer;
                    emitted++;
                    yield return buffer;
                    if (restart is not null && emitted == count)
                    {
                        stopped = true;
                        break;
                    }

                    continue;
                }

                if (yuv)
                    resizer.ResizeYuv(buffer, small, conversion?.Yuv ?? YuvForVideo!, _codedSize.W, _codedSize.H, Turn, CropRegion.X, CropRegion.Y);
                else if (sampled)
                    resizer.ResizeSampled(buffer, small);
                else
                    resizer.Resize(buffer, small);
                free.Add(buffer);
                emitted++;
                yield return small;
                if (restart is not null && emitted == count)
                {
                    stopped = true;
                    break;
                }
            }

            // No frame at all: the seek landed after the last keyframe.
            if (emitted == 0 && !again && next is null && seek.Length > 1)
            {
                again = true;
                againBack = SeekBackAgain(seekBack);
            }

            if (!again && next is null && !stopped)
            {
                reader.Wait(); // rethrows read errors
                proc.WaitForExit();
                if (proc.ExitCode != 0)
                    throw Failed(ShotDetectionError.DecodeFailed, $"ffmpeg failed ({proc.ExitCode}): {stderr.Result}");

                // Read from the start to the end (not just to a count): the rest of the pass alongside (frames ffmpeg
                // didn't give).
                if (alongside && (count is null || emitted < count))
                    TakeTimestampPass(cancellationToken);
            }
        }
        finally
        {
            // Caller stopped early (or we failed): stop the reader and ffmpeg before disposing, and the pass alongside
            // unless the read goes on from here (a later frame's timestamp then takes a pass, as in-process).
            if (alongside && !again && next is null)
                DropPassAlongside();
            cancel.Cancel();
            Kill(proc);
            try
            {
                reader.Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
            }

            try
            {
                feeder.Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
            }

            if (maps is not null)
            {
                try
                {
                    Directory.Delete(maps, recursive: true);
                }
                catch (IOException)
                {
                }
            }
        }

        // From the same start (a seek by time could land in the other encode: joined encodes' times start over),
        // without the frames already given.
        if (again)
        {
            if (restart is not null)
                _livePackets.RemoveRange(packetMark, _livePackets.Count - packetMark);
            foreach (var frame in FramesDecoded(startFrame, count, cancellationToken, againBack, restart).Skip(emitted))
                yield return frame;
        }

        // A new chroma siting: again from that frame (the first at its time; the frames before it there are dropped),
        // with the exact seek.
        else if (next is not null)
        {
            foreach (var frame in FramesDecoded(FirstAtOrAfter(next.Seconds), count - emitted, cancellationToken, 2, next))
                yield return frame;
        }
    }

    /// <summary>OpenCV's decoder threads: the CPUs available up to 16 (Environment.ProcessorCount honours container limits).</summary>
    internal static int OpenCvDecodeThreads(int cpus) => Math.Clamp(cpus, 1, 16);

    /// <summary>
    /// The decoder threads when the caller set none, sequential runs and the total a chunked run shares out alike:
    /// OpenCV's (<see cref="OpenCvDecodeThreads"/>), or, for a decoder that decodes several frames at once
    /// (<paramref name="frameThreads"/>: h264, HEVC, ...) and frames up to <see cref="MoreThreadsMaxPixels"/>, twice the
    /// CPUs, at most 16. Such a decoder waits on the frames it has in flight, one per thread: 8 threads instead of 4
    /// decoded sequential 1080p h264 1.19-1.22x as fast on 4 vCPUs, and 2 chunks of 2 threads left the cores idle where 2
    /// of 4 decoded 1.11x (8-bit) and 1.22x (10-bit) as fast in the same CPU time, for 30 MB more (2026-10-21). Clean
    /// video decodes the same with any count; damaged video's concealment differs from run to run at any count above
    /// one, in OpenCV too (docs/decisions/2026-10-22-damaged-files-best-effort.md,
    /// docs/decisions/2026-10-31-sequential-decoder-threads-remeasure.md). Slice-threaded decoders (MPEG-2) gain
    /// nothing; at 3840 x 2160 it was 1.09x for 125 MB more (each thread holds 4K frames), so larger frames keep OpenCV's.
    /// </summary>
    internal static int DefaultDecodeThreads(int cpus, bool frameThreads, long pixels) =>
        frameThreads && pixels <= MoreThreadsMaxPixels ? Math.Clamp(2 * cpus, 1, 16) : OpenCvDecodeThreads(cpus);

    /// <summary>The largest frame <see cref="DefaultDecodeThreads"/> gives a frame-threaded decoder twice the CPUs for: 1920 x 1080.</summary>
    internal const long MoreThreadsMaxPixels = 1920L * 1080;

    /// <summary>The decoder threads this reader's decoder opens with: the caller's, else <see cref="DefaultDecodeThreads"/>.</summary>
    int DecodeThreads => _decodeThreads ?? DefaultDecodeThreads(Environment.ProcessorCount, HasFrameThreads, (long)SourceWidth * SourceHeight);

    /// <summary>remap's maps as 16-bit PGM files in a new temp folder: x.pgm (source column) and y.pgm (source row).</summary>
    string WriteMaps(CvResize resizer)
    {
        string dir = Directory.CreateTempSubdirectory("shotdetector-").FullName;
        int w = resizer.SourceCols.Length, h = resizer.SourceRows.Length;
        void Write(string name, Func<int, int, int> value)
        {
            using var f = File.Create(Path.Combine(dir, name));
            f.Write(System.Text.Encoding.ASCII.GetBytes($"P5\n{w} {h}\n65535\n"));
            var row = new byte[w * 2];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(row.AsSpan(x * 2), (ushort)value(x, y));
                f.Write(row);
            }
        }

        Write("x.pgm", (x, _) => CropRegion.X + resizer.SourceCols[x]);
        Write("y.pgm", (_, y) => CropRegion.Y + resizer.SourceRows[y]);
        return dir;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\] n:\s*\d+ pts:\s*(-?\d+) .* s:(\d+x\d+) ")]
    private static partial System.Text.RegularExpressions.Regex ShowInfoLine();

    // An option line of ffmpeg -h full whose flags say decoding (D) and video (V).
    [System.Text.RegularExpressions.GeneratedRegex(@"^\s+-(\S+)\s+<\w+>\s+.D.V")]
    private static partial System.Text.RegularExpressions.Regex DecoderOptionLine();

    // ffmpeg's warning for an option of a decoder other than the one it opened.
    [System.Text.RegularExpressions.GeneratedRegex(@"Codec AVOption (\S+) .*has not been used for any stream")]
    private static partial System.Text.RegularExpressions.Regex UnusedCodecOption();

    [System.Text.RegularExpressions.GeneratedRegex(@" fmt:(\S+) ")]
    private static partial System.Text.RegularExpressions.Regex FormatField();

    [System.Text.RegularExpressions.GeneratedRegex(@" cl:([a-z]+) ")]
    private static partial System.Text.RegularExpressions.Regex ChromaLocationField();

    [System.Text.RegularExpressions.GeneratedRegex(@" i:([PTB]) ")]
    private static partial System.Text.RegularExpressions.Regex InterlacedFlag();

    // showinfo's line after a frame's (FFmpeg's names; "unknown" where unspecified).
    [System.Text.RegularExpressions.GeneratedRegex(@"\] color_range:([a-z]*)(?= |$)(?: color_space:([a-z0-9-]*)(?= |$))?")]
    private static partial System.Text.RegularExpressions.Regex ColourLine();

    // FFmpeg's names (av_chroma_location_name, av_color_range_name, av_color_space_name).
    static readonly HashSet<string> Sitings = ["unspecified", "left", "center", "topleft", "top", "bottomleft", "bottom"];
    static readonly HashSet<string> Ranges = ["unknown", "tv", "pc"];
    static readonly HashSet<string> ColourSpaces = [.. SetParamsColorSpaces, "reserved"];

    /// <summary>The chroma siting on a showinfo frame line; null where it has none of FFmpeg's names (a garbled line).</summary>
    internal static string? SitingField(string line) =>
        ChromaLocationField().Match(line) is { Success: true } m && Sitings.Contains(m.Groups[1].Value) ? m.Groups[1].Value : null;

    /// <summary>Whether a showinfo frame line says the frame is interlaced (i:T or i:B, top or bottom field first; i:P: progressive); null where it doesn't say.</summary>
    internal static bool? InterlacedField(string line) => InterlacedFlag().Match(line) is { Success: true } m ? m.Groups[1].Value != "P" : null;

    /// <summary>
    /// A frame's colour range and matrix from showinfo's colour line, each one <paramref name="frame"/>'s where the line
    /// has none of FFmpeg's names for it (garbled: another thread's output written into it); null if it isn't that line.
    /// </summary>
    internal static FrameColourTags? ColourTags(string line, FrameColourTags frame)
    {
        var m = ColourLine().Match(line);
        if (!m.Success)
            return null;
        string range = m.Groups[1].Value, space = m.Groups[2].Value;
        return frame with
        {
            ColorRange = Ranges.Contains(range) ? range : frame.ColorRange,
            ColorSpace = ColourSpaces.Contains(space) ? space : frame.ColorSpace,
        };
    }

    /// <summary>
    /// A line of metadata=print after blackdetect (the executable's graph with <see cref="DetectionOptions.BlackDetect"/>):
    /// a frame's header (its pts, kept in <paramref name="markPts"/>) or one of blackdetect's marks on it, queued in
    /// <paramref name="marks"/>. False for any other line.
    /// </summary>
    internal static bool BlackMark(string line, ref long markPts, Queue<(long Pts, bool Black)> marks)
    {
        if (!line.StartsWith("[Parsed_metadata_", StringComparison.Ordinal))
            return false;
        var header = MetadataFrameLine().Match(line);
        if (header.Success)
        {
            markPts = long.Parse(header.Groups[1].Value, CultureInfo.InvariantCulture);
            return true;
        }

        if (line.Contains("] lavfi.black_start=", StringComparison.Ordinal))
            marks.Enqueue((markPts, true));
        else if (line.Contains("] lavfi.black_end=", StringComparison.Ordinal))
            marks.Enqueue((markPts, false));
        return true;
    }

    /// <summary>
    /// A line of freezedetect's in the executable's graph (<see cref="DetectionOptions.FreezeDetect"/>): its mark (the
    /// freeze_start time as printed, freeze_duration in microseconds, freeze_end) kept for the next frame. False for any
    /// other line. FFmpeg 8 prefixes the lines with the filter's instance name (<c>[Parsed_freezedetect_0 @</c>), older
    /// ones such as 6.1 with its class's (<c>[freezedetect @</c>); the rest of the line is the same (issue #708).
    /// </summary>
    internal static bool FreezeLine(string line, ref string? start, ref long? micros, ref bool end)
    {
        if (!line.StartsWith("[Parsed_freezedetect_", StringComparison.Ordinal) && !line.StartsWith("[freezedetect @ ", StringComparison.Ordinal))
            return false;
        int at = line.IndexOf("] lavfi.freezedetect.", StringComparison.Ordinal);
        if (at < 0)
            return true;
        string rest = line[(at + "] lavfi.freezedetect.".Length)..];
        int colon = rest.IndexOf(": ", StringComparison.Ordinal);
        if (colon < 0)
            return true;
        string value = rest[(colon + 2)..].Trim();
        switch (rest[..colon])
        {
            case "freeze_start":
                start = value;
                break;
            case "freeze_duration":
                micros = (long)Math.Round(double.Parse(value, CultureInfo.InvariantCulture) * 1e6); // printed to the microsecond
                break;
            case "freeze_end":
                end = true;
                break;
        }

        return true;
    }

    // metadata=print's frame header: "[Parsed_metadata_1 @ 0x...] frame:73   pts:37376   pts_time:2.92".
    [System.Text.RegularExpressions.GeneratedRegex(@"\] frame:\s*\d+\s+pts:\s*(-?\d+)\s")]
    private static partial System.Text.RegularExpressions.Regex MetadataFrameLine();

    [System.Text.RegularExpressions.GeneratedRegex(@"config in time_base: (\d+)/(\d+)")]
    private static partial System.Text.RegularExpressions.Regex TimeBaseLine();

    // av_dump_format's line under "Input #n": "  Duration: N/A, start: 1.480000, bitrate: N/A" (no start: without one).
    [System.Text.RegularExpressions.GeneratedRegex(@"^  Duration: [^,]*(?:, start: (-?)(\d+)\.(\d{6}))?")]
    private static partial System.Text.RegularExpressions.Regex DurationLine();

    /// <summary>
    /// The input's start time in µs on ffmpeg's Duration line (printed to the µs, AV_TIME_BASE, so exact; 0 where it has
    /// none, start N/A), or null if it isn't that line: what ffmpeg subtracts from every timestamp without -copyts.
    /// </summary>
    internal static long? InputStart(string line)
    {
        var m = DurationLine().Match(line);
        if (!m.Success)
            return null;
        if (!m.Groups[2].Success)
            return 0;
        long micros = (long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 1_000_000) + long.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        return m.Groups[1].Value == "-" ? -micros : micros;
    }

    /// <summary>µs in a time base num/den, rounded to the nearest, halves away from 0 (av_rescale_q, AV_ROUND_NEAR_INF).</summary>
    internal static long MicrosIn(long micros, long num, long den)
    {
        Int128 n = (Int128)Math.Abs(micros) * den, d = (Int128)num * 1_000_000;
        long r = (long)((n + (d / 2)) / d);
        return micros < 0 ? -r : r;
    }

    /// <summary>Kills a process unless it has already exited (which can happen at any moment, so no check-then-kill).</summary>
    static void Kill(Process proc)
    {
        try
        {
            proc.Kill();
        }
        catch (InvalidOperationException)
        {
        }
    }

    static Process Start(ProcessStartInfo psi)
    {
        try
        {
            return Process.Start(psi)!;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new ShotDetectionException(ShotDetectionError.FfmpegNotFound,
                $"Could not start {psi.FileName}: {e.Message}. Install ffmpeg (which includes ffprobe) and put it on PATH, "
                + "or set DetectionOptions.FfmpegDirectory.",
                e);
        }
    }

    /// <summary>
    /// That executable in <paramref name="directory"/>, else next to the app, else the first on PATH (absolute folders
    /// only). Not left to the process start, which would also look in the current folder (Windows' CreateProcess and
    /// .NET on Unix both do), where a file someone else put there would run.
    /// </summary>
    internal static string Executable(string? directory, string name)
    {
        string file = OperatingSystem.IsWindows() ? name + ".exe" : name;
        if (directory is not null)
            return Path.Combine(directory, file);
        string beside = Path.Combine(AppContext.BaseDirectory, file);
        if (File.Exists(beside))
            return beside;
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(dir.Trim('"'), file);
            if (Path.IsPathFullyQualified(candidate) && File.Exists(candidate))
                return candidate;
        }

        return beside; // not found: starting it fails with FfmpegNotFound
    }

    /// <summary>
    /// The chroma location to give ffmpeg's scale filter (<paramref name="siting"/>), or null to leave it out. in_chroma_loc
    /// came with FFmpeg 7.1, and an older ffmpeg rejects it. That only matters where the conversion interpolates chroma:
    /// 8-bit 4:2:0's unscaled one doesn't (as FramesDecoded's followSiting), so there it's left out; any other format fails.
    /// </summary>
    /// <exception cref="ShotDetectionException">The ffmpeg is too old for this format (<see cref="ShotDetectionError.FfmpegNotFound"/>).</exception>
    internal static string? ScaleChromaLocation(string siting, string pixelFormat, string ffmpeg, bool ffmpegHasIt)
    {
        if (ffmpegHasIt)
            return siting;
        if (pixelFormat is "yuv420p" or "yuvj420p")
            return null;
        throw new ShotDetectionException(ShotDetectionError.FfmpegNotFound,
            $"{ffmpeg} is older than FFmpeg 7.1: its scale filter has no in_chroma_loc, which {pixelFormat} video needs "
            + "(the chroma siting OpenCV converts with). Use FFmpeg 7.1 or newer, or VideoDecoder.InProcess.");
    }

    static readonly ConcurrentDictionary<string, bool> ChromaLocationByFfmpeg = new(StringComparer.Ordinal);

    static readonly ConcurrentDictionary<string, bool> ContainerCroppingByFfmpeg = new(StringComparer.Ordinal);

    /// <summary>
    /// The input options that keep this ffmpeg from cropping to the container's clean aperture (MOV/MP4's 'clap', which
    /// iPhones write; Matroska's PixelCrop), as OpenCV, libavcodec alone, doesn't: <c>-apply_cropping codec</c>, which
    /// still applies the codec's own cropping (H.264's SPS), as libavcodec does. ffmpeg's command line crops to the
    /// container's from FFmpeg 7.1 (its <c>-apply_cropping</c>, which takes the choice); an older one has neither, and
    /// none is needed. Asked once per executable (<c>ffmpeg -h long</c>).
    /// </summary>
    internal static string[] IgnoreContainerCropping(string ffmpeg, CancellationToken cancellationToken)
    {
        if (!ContainerCroppingByFfmpeg.TryGetValue(ffmpeg, out bool has))
        {
            has = Run(ffmpeg, ["-hide_banner", "-h", "long"], cancellationToken, failure: ShotDetectionError.FfmpegNotFound)
                .Contains("-apply_cropping[", StringComparison.Ordinal);
            has = ContainerCroppingByFfmpeg.GetOrAdd(ffmpeg, has);
        }

        return has ? ["-apply_cropping", "codec"] : [];
    }

    static readonly ConcurrentDictionary<string, int?> LibavformatByFfmpeg = new(StringComparer.Ordinal);

    /// <summary>
    /// This ffmpeg's libavformat major version (<c>ffmpeg -version</c>'s <c>libavformat 63. 1.102</c> line: 62 is
    /// FFmpeg 8, 63 FFmpeg 9), asked once per executable; null when it doesn't say or can't be run.
    /// </summary>
    internal static int? LibavformatMajor(string ffmpeg, CancellationToken cancellationToken)
    {
        if (LibavformatByFfmpeg.TryGetValue(ffmpeg, out int? major))
            return major;
        try
        {
            major = ParseLibavformatMajor(Run(ffmpeg, ["-hide_banner", "-version"], cancellationToken, failure: ShotDetectionError.FfmpegNotFound));
        }
        catch (ShotDetectionException)
        {
            major = null;
        }

        return LibavformatByFfmpeg.GetOrAdd(ffmpeg, major);
    }

    /// <summary>The major version on <c>ffmpeg -version</c>'s libavformat line; null when there's none.</summary>
    internal static int? ParseLibavformatMajor(string version)
    {
        foreach (string line in version.Split('\n'))
        {
            string[] words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words is ["libavformat", var number, ..] && number.Split('.')[0] is var digits
                && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int major))
            {
                return major;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether this ffmpeg's scale filter takes <c>in_chroma_loc</c> (FFmpeg 7.1 and newer), asked once per executable
    /// (<c>ffmpeg -h filter=scale</c>).
    /// </summary>
    internal static bool ScaleHasChromaLocation(string ffmpeg, CancellationToken cancellationToken)
    {
        if (ChromaLocationByFfmpeg.TryGetValue(ffmpeg, out bool has))
            return has;
        has = Run(ffmpeg, ["-hide_banner", "-h", "filter=scale"], cancellationToken, failure: ShotDetectionError.FfmpegNotFound)
            .Contains("in_chroma_loc", StringComparison.Ordinal);
        return ChromaLocationByFfmpeg.GetOrAdd(ffmpeg, has);
    }

    /// <summary>Runs ffmpeg/ffprobe to completion and returns its stdout; cancelling kills it.</summary>
    internal static string Run(string exe,
        IEnumerable<string> args,
        CancellationToken cancellationToken,
        byte[]? stdin = null,
        ShotDetectionError failure = ShotDetectionError.InvalidInput)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = stdin is not null };
        using var proc = Start(psi);
        if (stdin is not null)
        {
            _ = Task.Run(() =>
            {
                // The process may stop reading before the end (ffprobe needs only the headers).
                try
                {
                    proc.StandardInput.BaseStream.Write(stdin);
                    proc.StandardInput.Close();
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException)
                {
                }
            });
        }

        using var kill = cancellationToken.Register(() =>
        {
            Kill(proc);
        });
        var stderr = proc.StandardError.ReadToEndAsync(CancellationToken.None);
        string output = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit();
        cancellationToken.ThrowIfCancellationRequested();
        if (proc.ExitCode != 0)
            throw new ShotDetectionException(failure, $"{exe} failed ({proc.ExitCode}): {stderr.Result}");
        return output;
    }
}

/// <summary>A temporary file in a new folder of its own (only the user can open it on Unix), both deleted on Dispose.</summary>
internal sealed class TempFile(string name) : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("shotdetector-").FullName;

    public string Path => System.IO.Path.Combine(_dir, name);

    /// <inheritdoc/>
    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
