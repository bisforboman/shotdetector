using System.Globalization;
using FieldOrder = FrameReader.FieldOrder;

namespace ShotDetector;

/// <summary>
/// Frames the caller decoded (<see cref="ShotDetection.Detect(YuvVideo, IEnumerable{YuvFrame}, DetectionOptions?, CancellationToken)"/>):
/// no probe, no ffmpeg, no FFmpeg libraries. The video's description stands in for the probe; the frames' planes go
/// through the same converter (FastYuv's) and resize as a file's on the YUV pipeline, so a file's frames give its result.
/// </summary>
internal sealed partial class VideoReader
{
    readonly IEnumerator<YuvFrame>? _frames; // the caller's frames; null for every other input
    readonly bool _framesTimed;              // the frames carry pts (YuvVideo.TimeBase set)
    readonly double _framesRate;             // the video's own rate, for the constant-rate check
    readonly long[]? _frameTimestamps;       // every frame's pts (YuvVideo.FrameTimestamps), in place of that check
    int _lastEntry = -1;                     // the entry of _frameTimestamps the last frame taken is at
    readonly List<long> _framePts = [];      // each frame's pts as it arrives
    readonly int _frameSkip;                 // frames FrameSkip won't analyse aren't converted
    readonly int _frameBase;                 // the first frame's index in the video (a range's, ShotDetection.ScoreRange); 0 otherwise
    int _framesRead;                         // the index after the last frame taken from _frames
    bool _framesEnded;
    YuvFrame _currentFrame;                  // the last frame taken: valid until the next MoveNext
    byte[][]? _held;                         // deinterlacing: the last three frames taken, copied (frame k in k % 3)
    readonly bool[] _heldTff = new bool[3];  // each held frame's field order as yadif's auto parity reads it
    readonly FrameColourTags[] _heldTags = new FrameColourTags[3]; // each held frame's colour tags

    /// <summary>Whether the frames come from the caller (<see cref="YuvVideo"/>), not a decoder.</summary>
    internal bool FromFrames => _frames is not null;

    /// <param name="video">What the headers would say.</param>
    /// <param name="frames">The frames, not yet started.</param>
    /// <param name="o">The resolved options.</param>
    /// <param name="frameBase">The index in the video of the first frame <paramref name="frames"/> gives: 0, or a range's
    /// first frame (<see cref="ShotDetection.ScoreRange(YuvVideo, IEnumerable{YuvFrame}, long, DetectionOptions?, CancellationToken)"/>),
    /// whose frames aren't checked for the constant rate here (that needs frame 0's pts: <see cref="ShotDetection.Merge"/> checks them);
    /// with <see cref="YuvVideo.FrameTimestamps"/>, its first frame must be at that frame's entry.</param>
    /// <param name="converts">False: no frame will be converted (<see cref="ShotDetection.LoadScenes(YuvVideo, TextReader, string, DetectionOptions?)"/>),
    /// so what only converting needs (the converter, yadif, the pixel format, an even height, colours it takes) isn't asked for.</param>
    internal VideoReader(YuvVideo video, IEnumerator<YuvFrame> frames, DetectionOptions o, int frameBase = 0, bool converts = true)
    {
        if (converts)
            CheckConversion(video, o);
        if (video.Width < 1 || video.Height < 1 || (long)video.Width * video.Height > FrameReader.FrameDecoderOptions.DefaultMaxPixels)
            throw new ArgumentException($"The frames' size ({video.Width}x{video.Height}) must be positive and at most 8192 x 8192 pixels.");
        if (video.FrameRate.Num <= 0 || video.FrameRate.Den <= 0)
            throw new ArgumentException("YuvVideo.FrameRate must be positive.");
        if (video.TimeBase is { } t && (t.Num <= 0 || t.Den <= 0))
            throw new ArgumentException("YuvVideo.TimeBase must be positive.");
        if (video.FrameTimestamps is { } entries)
        {
            if (video.TimeBase is null)
                throw new ArgumentException("YuvVideo.FrameTimestamps are in YuvVideo.TimeBase, which isn't set.");
            for (int i = 1; i < entries.Count; i++)
            {
                if (entries[i] <= entries[i - 1])
                {
                    throw new ArgumentException(string.Create(CultureInfo.InvariantCulture,
                        $"YuvVideo.FrameTimestamps must rise from each frame to the next (presentation order): entry {i} is {entries[i]}, after {entries[i - 1]}."));
                }
            }

            _frameTimestamps = [.. entries];
        }

        if (video.Rotation % 90 != 0 || Math.Abs(video.Rotation) >= 360)
            throw new ArgumentException($"YuvVideo.Rotation must be a quarter turn (0, 90, 180, 270, or -90, -180, -270), not {video.Rotation}.");

        Compatibility = o.Compatibility;
        _yuv420 = o.Yuv420Converter;
        _path = "";
        _ffprobe = "";
        FfmpegExe = "";
        _inputOptions = [];
        _knownPts = [];
        _probed = new((ProbeResult?)null);
        _decoder = VideoDecoder.Auto;
        _frameBuffers = o.FrameBuffers;
        _frameSkip = o.FrameSkip;
        _frames = frames;
        _frameBase = frameBase;
        _framesRead = frameBase;
        SourceWidth = video.Width;
        SourceHeight = video.Height;
        _codedSize = (video.Width, video.Height);

        // As a file's: frames turned upright after converting (Turn), the upright size reported and analysed.
        _rotation = video.Rotation;
        if (Math.Abs(_rotation) % 180 == 90)
            (SourceWidth, SourceHeight) = (SourceHeight, SourceWidth);

        // As a file's: scenedetect's fraction of the average rate, or the frame rate override.
        _framesRate = video.FrameRate.Value;
        Fps = o.FrameRate is not { } fr ? Fps.FromFloat(_framesRate)
            : fr <= 0 ? throw new ArgumentException("FrameRate must be positive.")
            : Fps.FromFloat(fr);
        FrameCountHint = video.FrameCount ?? 0;
        OpenCvFrameCount = FrameCountHint > 0 ? FrameCountHint
            : video.Duration is { } length ? (long)Math.Floor(length.TotalSeconds * _framesRate + 0.5) : 0;
        Duration = video.Duration;
        GivenTone = video.ReferenceTone;
        (CropRegion, Width, Height) = AnalysedSize(SourceWidth, SourceHeight, o);
        _pixelFormat = video.PixelFormat;
        var stream = new Dictionary<string, string>
        {
            ["color_space"] = video.ColorSpace,
            ["color_range"] = video.FullRange ? "pc" : "",
            ["chroma_location"] = video.ChromaLocation ?? "",
        };
        _colours = new Lazy<Colours>(() => ReadColours(stream));
        if (converts && YuvForVideo is null)
        {
            throw new ArgumentException(video.PixelFormat == "yuv420p10le" || video.Height % 2 != 0
                ? $"The converter doesn't take this video's colours or size (color_space '{video.ColorSpace}', full range {video.FullRange}, chroma location '{video.ChromaLocation}', {video.Width}x{video.Height}; FastYuv converts 10-bit, and 8-bit of an odd height, at an even width)."
                : $"The converter doesn't take this video's colours (color_space '{video.ColorSpace}', full range {video.FullRange}).");
        }

        FieldOrder = video.FieldOrder;
        _deinterlace = DeinterlacesFrames(video, o);
        _byField = ConvertsByField(o.Compatibility, _deinterlace);
        _yadif = o.Yadif;
        Codec = video.Codec;
        Container = video.Container;
        _framesTimed = video.TimeBase is not null;
        _timeBase = video.TimeBase is { } tb ? tb.Num / (double)tb.Den : 0;
        _startPts = video.StartPts;
        _spanOrigin = video.FileStartPts ?? video.StartPts;
        _blackDetect = o.BlackDetect;
        _freezeDetect = o.FreezeDetect;
        _framesTimeBase = video.TimeBase is { } given ? given : new FrameReader.Rational(video.FrameRate.Den, video.FrameRate.Num);
        _framesFullRange = video.FullRange || video.PixelFormat.StartsWith("yuvj", StringComparison.Ordinal);
    }

    // The video's range (full: yuvj, or YuvVideo.FullRange), each frame's own where it says (blackdetect's threshold).
    bool _framesFullRange;

    // The frames' pts' time base: YuvVideo.TimeBase, or the frame rate's for untimed frames (frame n at n).
    FrameReader.Rational _framesTimeBase;

    /// <summary>
    /// freezedetect's comparison of frame <paramref name="k"/> (DetectionOptions.FreezeDetect): its planes as given, or
    /// deinterlaced whole when deinterlacing, with FrameReader's detector, at its pts (untimed: k).
    /// </summary>
    unsafe void CompareFrozen(int k, FreezeDetectOptions o)
    {
        int w = _codedSize.W, h = _codedSize.H, cw = (w + 1) / 2, ch = ChromaHeight, b = BytesPerSample;
        if (_freezeDetector is null)
        {
            // freezedetect's plane sizes: the chroma's height shifted down (an odd height's last row left out).
            int fh = Yuv422 ? h : h >> 1;
            _freezeDetector = new FrameReader.FreezeDetector([(w, h), (cw, fh), (cw, fh)], b == 2 ? 10 : 8, _framesTimeBase, FreezeOptions(o));
            (_freezeOrigin, _freezeTimeBase) = (_framesTimed ? _spanOrigin : 0, _framesTimeBase.Num / (double)_framesTimeBase.Den);
        }

        long? pts = _framesTimed && k - _frameBase is >= 0 and var given && given < _framePts.Count ? _framePts[given] : k;
        if (_deinterlace)
        {
            int u = w * h * b, v = u + (cw * ch * b);
            _freezePlanes ??= new byte[PackedFrameSize];
            var cur = _held![k % 3];
            fixed (byte* p = _held[Math.Max(k - 1, 0) % 3], c = cur, n = _framesRead > k + 1 ? _held[(k + 1) % 3] : cur, d = _freezePlanes)
            {
                int parity = _heldTff[k % 3] ? 0 : 1;
                DeinterlacePlane(_yadif!, p, c, n, d, w, h, Enumerable.Range(0, h), parity, b);
                DeinterlacePlane(_yadif!, p + u, c + u, n + u, d + u, cw, ch, Enumerable.Range(0, ch), parity, b);
                DeinterlacePlane(_yadif!, p + v, c + v, n + v, d + v, cw, ch, Enumerable.Range(0, ch), parity, b);
            }

            _freezeDetector.Add(pts, _freezePlanes.AsSpan(0, u), w * b, _freezePlanes.AsSpan(u, v - u), cw * b, _freezePlanes.AsSpan(v), cw * b);
        }
        else
        {
            var f = _currentFrame;
            _freezeDetector.Add(pts, f.Y.Span, f.YStride, f.U.Span, f.UStride, f.V.Span, f.VStride);
        }
    }

    byte[]? _freezePlanes; // deinterlacing: a frame's planes, deinterlaced whole, for freezedetect

    bool _freezeSeeded; // a range's detector was given its still picture's first frame before the range (SeedFrozen)

    /// <summary>
    /// A range's freezedetect comparisons start from frame <paramref name="k"/>, taken before the range's frames
    /// (<see cref="ShotDetection.ScoreRange(YuvVideo, IEnumerable{RangeScores}, IEnumerable{YuvFrame}, long, DetectionOptions?, CancellationToken)"/>
    /// inside a still): the detector's first frame, its still picture. Called once it is taken, deinterlacing once its
    /// next is.
    /// </summary>
    internal void SeedFrozen(int k)
    {
        CompareFrozen(k, _freezeDetect ?? throw new InvalidOperationException("Seeding freezedetect without FreezeDetect."));
        _freezeSeeded = true;
    }

    /// <summary>The frames taken from the caller so far, as the index one past the last (from <c>frameBase</c>).</summary>
    internal int FramesTaken => _framesRead;

    /// <summary>
    /// freezedetect's comparison of each of the first <paramref name="frames"/> frames its detector was given: whether
    /// it was within n of the still picture's first (the first frame's: false). Read off the detector's spans at d = 0,
    /// where every frame after the first is inside a span (within n) or ends one (not): a range's detector runs at
    /// d = 0 (ShotDetection's RangeSteps), the merge replays freezedetect with the real d over the flags.
    /// </summary>
    internal bool[] FrozenFlags(int frames)
    {
        var flags = new bool[frames];
        foreach (var s in _freezeDetector?.Finish(frames) ?? [])
        {
            for (int i = s.FirstFrame + 1; i < (s.EndFrame ?? frames) && i < frames; i++)
                flags[i] = true;
        }

        return flags;
    }

    /// <summary>The freezedetect pts' time base: YuvVideo.TimeBase, or the frame rate's for untimed frames (frame n at n).</summary>
    internal FrameReader.Rational FreezeTimeBase => _framesTimeBase;

    /// <summary>The pts freezedetect's times are counted from: the file's start (<see cref="YuvVideo.FileStartPts"/>), or 0 for untimed frames.</summary>
    internal long FreezeOrigin => _framesTimed ? _spanOrigin : 0;

    /// <summary>
    /// blackdetect's pts of frame <paramref name="k"/>, frames from the caller: its pts (<paramref name="pts"/>) from the
    /// file's start (<see cref="YuvVideo.FileStartPts"/>), or k untimed; doubled deinterlacing (yadif's), in <see cref="BlackTimeBase"/>.
    /// </summary>
    internal long BlackPts(int k, long? pts) => (pts is { } p ? p - _spanOrigin : k) * (_deinterlace ? 2 : 1);

    /// <summary>
    /// blackdetect's judgement of frame <paramref name="k"/> (DetectionOptions.BlackDetect): its luma as given, or
    /// deinterlaced whole when deinterlacing (yadif's doubled pts then), counted by FrameReader's
    /// <see cref="FrameReader.BlackPixels"/>. Untimed frames (no <see cref="YuvVideo.TimeBase"/>) at k frames of the rate.
    /// </summary>
    unsafe BlackFrame JudgeBlack(int k, BlackDetectOptions o, FrameColourTags tags)
    {
        int w = _codedSize.W, h = _codedSize.H, b = BytesPerSample;
        bool full = tags.ColorRange is { } range and not "" ? range == "pc" || _pixelFormat.StartsWith("yuvj", StringComparison.Ordinal) : _framesFullRange;
        int depth = b == 2 ? 10 : 8;
        uint threshold = FrameReader.BlackPixels.Threshold(depth, full, o.PixelThreshold);
        int black;
        if (_deinterlace)
        {
            _blackLuma ??= new byte[w * h * b];
            var cur = _held![k % 3];
            fixed (byte* p = _held[Math.Max(k - 1, 0) % 3], c = cur, n = _framesRead > k + 1 ? _held[(k + 1) % 3] : cur, d = _blackLuma)
                DeinterlacePlane(_yadif!, p, c, n, d, w, h, Enumerable.Range(0, h), _heldTff[k % 3] ? 0 : 1, b);
            black = FrameReader.BlackPixels.Count(_blackLuma, w * b, w, h, depth, threshold);
        }
        else
        {
            black = FrameReader.BlackPixels.Count(_currentFrame.Y.Span, _currentFrame.YStride, w, h, depth, threshold);
        }

        long? framePts = _framesTimed && k - _frameBase is >= 0 and var given && given < _framePts.Count ? _framePts[given] : null;
        return new BlackFrame(BlackPts(k, framePts), (double)black / (w * h) >= o.PictureThreshold);
    }

    byte[]? _blackLuma; // deinterlacing: a frame's whole luma, deinterlaced, for blackdetect

    /// <summary>What converting frames from the caller needs: the converter, yadif when deinterlacing, a format it takes (the size: the converter decides).</summary>
    static void CheckConversion(YuvVideo video, DetectionOptions o)
    {
        if (o.Yuv420Converter is null)
        {
            throw new ArgumentException("Frames from the caller need DetectionOptions.Yuv420Converter (SwscaleYuv420 from the "
                + "ShotDetector.FastYuv package): without FFmpeg there is no other conversion to BGR.");
        }

        if (DeinterlacesFrames(video, o) && o.Yadif is null)
        {
            throw new ArgumentException("Deinterlacing frames from the caller needs DetectionOptions.Yadif (Yadif from the "
                + "ShotDetector.FastYuv package): without FFmpeg there is no yadif filter.");
        }

        if (o.FfmpegResize)
            throw new ArgumentException("FfmpegResize isn't available for frames from the caller (it is ffmpeg's scaler).");
        if (video.PixelFormat is not ("yuv420p" or "yuvj420p" or "yuv422p" or "yuvj422p" or "yuv420p10le"))
            throw new ArgumentException($"Frames from the caller must be yuv420p, yuvj420p, yuv422p, yuvj422p or yuv420p10le so far, not {video.PixelFormat}.");
    }

    /// <summary>
    /// Whether frames from the caller are deinterlaced: <see cref="DeinterlaceMode.On"/>, or
    /// <see cref="DeinterlaceMode.Auto"/> with an interlaced <see cref="YuvVideo.FieldOrder"/>, as a file's stream.
    /// </summary>
    internal static bool DeinterlacesFrames(YuvVideo video, DetectionOptions o) => o.Deinterlace == DeinterlaceMode.On
        || (o.Deinterlace == DeinterlaceMode.Auto && video.FieldOrder is not (FieldOrder.Progressive or FieldOrder.Unknown));

    /// <summary>
    /// Takes the next frame: checks its planes, records its pts and that it comes at the constant rate. Deinterlacing,
    /// copies it (yadif reads it again as the next frame's previous, after the caller may have reused its buffers).
    /// </summary>
    bool TakeFrame()
    {
        if (_framesEnded || !_frames!.MoveNext())
        {
            _framesEnded = true;
            return false;
        }

        var f = _frames.Current;
        int w = _codedSize.W, h = _codedSize.H, cw = (w + 1) / 2, ch = ChromaHeight, b = BytesPerSample;
        if ((f.Width == 0 ? w : f.Width, f.Height == 0 ? h : f.Height) != (w, h))
        {
            // A resolution change: the file path scales the frame to the stream's size (bicubic, as OpenCV), which the
            // frame source can't yet; read at the video's size, its planes would give another video's results.
            throw new ShotDetectionException(ShotDetectionError.InvalidInput, string.Create(CultureInfo.InvariantCulture,
                $"Frame {_framesRead} is {(f.Width == 0 ? w : f.Width)}x{(f.Height == 0 ? h : f.Height)}, not the video's {w}x{h}: frames of another size (a resolution change midway) aren't supported for frames from the caller yet."));
        }

        CheckPlane(f.Y, f.YStride, w * b, h, "Y");
        CheckPlane(f.U, f.UStride, cw * b, ch, "U");
        CheckPlane(f.V, f.VStride, cw * b, ch, "V");
        if (_frameTimestamps is { } entries)
        {
            // At its entry: the first frame given at its own (frame 0's, or a range's first frame's), each next one at a
            // later one. Skipping entries is a frame the decoder dropped, which a file's run takes as it comes (the
            // frame keeps its own time, the numbers go on); ranges are checked frame by frame when merged.
            int entry = _lastEntry < 0
                ? (_framesRead < entries.Length && entries[_framesRead] == f.Pts ? _framesRead : -1)
                : Array.BinarySearch(entries, _lastEntry + 1, entries.Length - _lastEntry - 1, f.Pts);
            if (entry < 0)
            {
                throw new ShotDetectionException(ShotDetectionError.InvalidInput, _lastEntry < 0
                    ? string.Create(CultureInfo.InvariantCulture, $"Frame {_framesRead}'s pts is {f.Pts}, not its entry in YuvVideo.FrameTimestamps ({(_framesRead < entries.Length ? entries[_framesRead].ToString(CultureInfo.InvariantCulture) : "none: there are " + entries.Length)}): is it that frame?")
                    : string.Create(CultureInfo.InvariantCulture, $"Frame {_framesRead}'s pts ({f.Pts}) isn't in YuvVideo.FrameTimestamps after the previous frame's ({entries[_lastEntry]}): frames must come in presentation order, at their timestamps."));
            }

            _lastEntry = entry;
            _framePts.Add(f.Pts);
        }
        else if (_framesTimed)
        {
            // Frame k at k / rate from the first, within half a frame: no variable rate, no frame the decoder dropped
            // (a file's frames are labelled by their packets, which frames from the caller can't say). A range's frames
            // are checked from frame 0's when the ranges are merged.
            if (_framePts.Count > 0 && _frameBase == 0)
                CheckConstantRate(_framePts[0], f.Pts, _framesRead, _timeBase, _framesRate);
            _framePts.Add(f.Pts);
        }

        if (_deinterlace)
        {
            // Packed planes (stride = width), as the converter takes them.
            _held ??= [new byte[PackedFrameSize], new byte[PackedFrameSize], new byte[PackedFrameSize]];
            var held = _held[_framesRead % 3];
            for (int r = 0; r < h; r++)
                f.Y.Span.Slice(r * f.YStride, w * b).CopyTo(held.AsSpan(r * w * b, w * b));
            for (int r = 0; r < ch; r++)
            {
                f.U.Span.Slice(r * f.UStride, cw * b).CopyTo(held.AsSpan((w * h + r * cw) * b, cw * b));
                f.V.Span.Slice(r * f.VStride, cw * b).CopyTo(held.AsSpan((w * h + cw * ch + r * cw) * b, cw * b));
            }

            // As yadif's auto parity (FrameDecoder's row path): top first unless flagged interlaced bottom first.
            _heldTff[_framesRead % 3] = !f.Interlaced || f.TopFieldFirst;
            _heldTags[_framesRead % 3] = TagsOf(f);
        }

        _currentFrame = f;
        _framesRead++;
        return true;

        void CheckPlane(ReadOnlyMemory<byte> plane, int stride, int width, int height, string name)
        {
            if (stride < width || plane.Length < (long)stride * (height - 1) + width)
            {
                throw new ArgumentException(string.Create(CultureInfo.InvariantCulture,
                    $"Frame {_framesRead}'s {name} plane ({plane.Length} bytes, stride {stride}) is smaller than {width} bytes x {height} rows."));
            }
        }
    }

    /// <summary>A frame's own colour tags, as the decoder's are named (null: the video's).</summary>
    static FrameColourTags TagsOf(YuvFrame f) => new(f.ColorSpace, f.FullRange is { } full ? (full ? "pc" : "tv") : null, f.ChromaLocation, f.Interlaced);

    /// <summary>Bytes per sample of the frames' planes: 2 for yuv420p10le (16-bit little-endian), else 1.</summary>
    int BytesPerSample => TenBit ? 2 : 1;

    /// <summary>Rows of each chroma plane: the frame's height for 4:2:2, half of it (rounded up) for 4:2:0.</summary>
    int ChromaHeight => Yuv422 ? _codedSize.H : (_codedSize.H + 1) / 2;

    /// <summary>Bytes of a frame with packed planes (stride = width), Y then U then V, as the converters take it.</summary>
    int PackedFrameSize => ((_codedSize.W * _codedSize.H) + (2 * ((_codedSize.W + 1) / 2) * ChromaHeight)) * BytesPerSample;

    /// <summary>
    /// Frame <paramref name="frame"/> (at <paramref name="pts"/>) at frame / rate after frame 0 (at <paramref name="firstPts"/>),
    /// within half a frame; else a <see cref="ShotDetectionException"/> (<see cref="ShotDetectionError.InvalidInput"/>). The
    /// sequential run's check of each frame and the merge's of every range's.
    /// </summary>
    internal static void CheckConstantRate(long firstPts, long pts, int frame, double timeBase, double rate)
    {
        double from = (pts - firstPts) * timeBase, expected = frame / rate;
        if (!(Math.Abs(from - expected) <= 0.5 / rate))
        {
            throw new ShotDetectionException(ShotDetectionError.InvalidInput,
                string.Create(CultureInfo.InvariantCulture,
                    $"Frame {frame} is {from:0.######} s after the first, not {expected:0.######} s: frames from the caller must come at a constant frame rate (variable frame rate and dropped frames aren't supported yet)."));
        }
    }

    /// <summary>
    /// Whether the frames ended before the video did: the last frame taken is before <see cref="YuvVideo.FrameTimestamps"/>'
    /// last entry (the caller stopped, or gave only some). The run then ends as a file's stopped at that frame does, at the
    /// frame's own time plus one frame, not at scenedetect 0.7.2's end of the stream (the frame count over the average rate;
    /// 0.7.3's end is the last frame's time plus one frame as well).
    /// Without the timestamps the frames come at the constant rate, where both are the same frame.
    /// </summary>
    internal bool FramesStoppedEarly => _frameTimestamps is { } entries && _framePts.Count > 0 && _framePts[^1] < entries[^1];

    /// <summary>Every frame's pts, <see cref="YuvVideo.FrameTimestamps"/>; null when not given.</summary>
    internal IReadOnlyList<long>? GivenTimestamps => _frameTimestamps;

    /// <summary>The reference tone the caller found, <see cref="YuvVideo.ReferenceTone"/>; null when not given.</summary>
    internal IReadOnlyList<FrameReader.ToneSegment>? GivenTone { get; }

    /// <summary>
    /// Where frame 0 (the video stream's start) is on a tone's timeline, which counts from the file's start as
    /// FrameReader's audio does (AudioReader subtracts the format's start time): how much later the video starts than the
    /// file. Frames from the caller: <see cref="YuvVideo.StartPts"/> less <see cref="YuvVideo.FileStartPts"/> (zero when
    /// that isn't given, or the frames are untimed). A file's is <see cref="FileToneOrigin"/>.
    /// </summary>
    internal TimeSpan FramesToneOrigin => _framesTimed ? TimeSpan.FromSeconds((_startPts - _spanOrigin) * _timeBase) : TimeSpan.Zero;

    /// <summary>
    /// <see cref="FramesToneOrigin"/> for a file: its video's start against the file's, from FFmpeg's libraries (which
    /// the tone search loads anyway). Reached only through the decoded input (ShotDetection.Decoded.cs), so frames from
    /// the caller never reach FFmpeg's code (ci.yml's wasm-trim job).
    /// </summary>
    internal TimeSpan FileToneOrigin(CancellationToken cancellationToken)
    {
        try
        {
            InProcess.Load(_ffmpegDirectory);
            using var decoder = new FrameReader.FrameDecoder(_path, new() { CancellationToken = cancellationToken });
            return TimeSpan.FromSeconds((_startPts + decoder.StartOffset) * _timeBase);
        }
        catch (FrameReader.FrameReaderException e)
        {
            throw InProcess.Map(e, _ffmpegDirectory);
        }
    }

    /// <summary>Whether the frames carry pts (<see cref="YuvVideo.TimeBase"/> set).</summary>
    internal bool FramesTimed => _framesTimed;

    /// <summary>The frames' own rate (the video's average rate, not the <see cref="DetectionOptions.FrameRate"/> override).</summary>
    internal double FramesRate => _framesRate;

    /// <summary>The time base of the frames' pts in seconds.</summary>
    internal double FramesTimeBase => _timeBase;

    /// <summary>Each frame's pts as it arrived, from the first given (<c>frameBase</c>); empty without <see cref="YuvVideo.TimeBase"/>.</summary>
    internal IReadOnlyList<long> FramePts => _framePts;

    /// <summary>
    /// A reader for frames already read elsewhere (<see cref="ShotDetection.Merge"/>): <paramref name="count"/> frames from
    /// frame 0, at <paramref name="pts"/> (one each, or none when untimed), so <see cref="Position"/> gives each frame's as
    /// the sequential run's reader does. Nothing more is taken from the caller.
    /// </summary>
    internal void LoadFrames(IReadOnlyList<long> pts, int count)
    {
        if (_frameBase != 0 || _framesRead != 0)
            throw new InvalidOperationException("Frames are loaded into a new reader from frame 0 only.");
        _framePts.AddRange(pts);
        _framesRead = count;
        _framesEnded = true;
        _framesStarted = true;
    }

    /// <summary>One more frame for a reader of <see cref="LoadFrames"/>: a range's next, as it is scored (ShotDetection.LiveShots).</summary>
    internal void LoadFrame(long? pts)
    {
        if (pts is { } p)
            _framePts.Add(p);
        _framesRead++;
    }

    /// <summary>The frame's position, as <see cref="Position"/> computes a file's: from its pts, else from its number.</summary>
    FrameTime FramePosition(int frame)
    {
        // Before the frames are read (where a run starts): taken without converting them. Once reading has started,
        // a frame past the last one taken has no pts, as a file's past its last packet. With every frame's timestamp
        // given, a frame not taken is at its entry, as a file's frame is at its packet's.
        while (frame >= _framesRead && !_framesStarted && _frameTimestamps is null && TakeFrame())
        {
        }

        if (_framesTimed && frame - _frameBase is >= 0 and var given && given < _framePts.Count)
            return PtsPosition(_framePts[given], frame);
        if (_frameTimestamps is { } entries && frame >= 0 && frame < entries.Length)
            return PtsPosition(entries[frame], frame);
        return FrameTime.Pts((long)frame * Fps.Den, Fps.Num, Fps);
    }

    /// <summary>Frame <paramref name="frame"/>'s position at <paramref name="pts"/>: in microseconds from the start, or by its number where that isn't positive.</summary>
    FrameTime PtsPosition(long pts, int frame)
    {
        double ms = (pts - _startPts) * _timeBase * 1000;
        long micros = (long)Math.Round(ms * 1000);
        return micros > 0 ? FrameTime.Pts(micros, 1_000_000, Fps) : FrameTime.Pts((long)frame * Fps.Den, Fps.Num, Fps);
    }

    bool _framesStarted; // FramesFromCaller has begun: frames are taken only there from then on

    /// <summary>
    /// <see cref="SeekFrame"/> for frames from the caller: round(seconds × fps), as for a constant-rate file, clamped to
    /// the frame count when known. The file path's search for the nearest frame needs every timestamp first: with
    /// <see cref="YuvVideo.FrameTimestamps"/> it is that search; without them, at a constant rate the estimate is the frame.
    /// </summary>
    int FramesSeekFrame(double seconds)
    {
        if (seconds <= 0)
            return 0;
        int estimate = StartEstimate(seconds);
        while (estimate >= _framesRead)
        {
            if (!TakeFrame())
                throw new ArgumentException($"StartTime is after the last frame ({_framesRead} frames).");
        }

        if (_frameTimestamps is { } entries)
        {
            // Frame k at entry k, as the file path's frame after its seek is the one at that packet: a frame dropped
            // before it would number the frames from there otherwise.
            if (_framePts[estimate - _frameBase] != entries[estimate])
            {
                throw new ShotDetectionException(ShotDetectionError.InvalidInput,
                    string.Create(CultureInfo.InvariantCulture, $"Frame {estimate}, where StartTime starts, isn't at its entry in YuvVideo.FrameTimestamps: a frame before it was dropped."));
            }

            return estimate;
        }

        // Within a frame, as Position's check for a file; else (the start past the last frame) the last.
        double at = FramePosition(estimate).Seconds;
        if (Math.Abs(at - seconds) <= 1.0 / Fps.Value || (estimate == FrameCountHint - 1 && at < seconds))
            return estimate;
        throw new ShotDetectionException(ShotDetectionError.InvalidInput,
            string.Create(CultureInfo.InvariantCulture, $"Frame {estimate} is at {at} s, too far from the start time {seconds} s for a constant frame rate."));
    }

    /// <summary>
    /// The frame <see cref="FramesSeekFrame"/> starts from: round(seconds × fps), clamped to the frame count when known;
    /// with <see cref="YuvVideo.FrameTimestamps"/>, the file path's frame (<see cref="SeekFrame"/>) from them.
    /// </summary>
    internal int StartEstimate(double seconds)
    {
        if (_frameTimestamps is { Length: > 0 } entries)
        {
            // As the file's: the estimate when it is within a frame, else the first frame at or after half a frame before the time.
            int at = Math.Clamp(FrameAt(seconds), 0, entries.Length - 1);
            if (Math.Abs(PtsPosition(entries[at], at).Seconds - seconds) <= 1.0 / Fps.Value)
                return at;
            double target = seconds - (0.5 / Fps.Value);
            int lo = 0, hi = entries.Length - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (PtsPosition(entries[mid], mid).Seconds >= target)
                    hi = mid;
                else
                    lo = mid + 1;
            }

            return lo;
        }

        int estimate = FrameAt(seconds);
        return FrameCountHint > 0 ? (int)Math.Clamp(estimate, 0, FrameCountHint - 1) : estimate;
    }

    /// <summary>
    /// Whether a run's start (<see cref="Position"/> of frame 0, then <see cref="SeekFrame"/> to
    /// <paramref name="startSeconds"/>) would take another frame from the caller. The run takes those one at a time
    /// (<see cref="TakeBeforeStart"/>), each in a step of its own, so its driver can put each in the feed first; the start
    /// then finds them taken. False for every other input.
    /// </summary>
    internal bool TakesBeforeStart(double? startSeconds) =>
        _frames is not null && !_framesStarted && !_framesEnded
        && _framesRead <= (startSeconds is { } s && s > 0 ? StartEstimate(s) : 0) + FramesAhead;

    /// <summary>The frames taken past the one converted: deinterlacing, its next (yadif's), so one step takes one frame.</summary>
    int FramesAhead => _deinterlace ? 1 : 0;

    /// <summary>
    /// Whether a range's reading from <paramref name="frame"/> would take another frame first: deinterlacing, the frames
    /// given before it (yadif's previous frame for the frame before the range) and its next, one per step
    /// (<see cref="TakeBeforeStart"/>), so the range's driver can put each in the feed first. False otherwise: the
    /// reading takes its first frame itself.
    /// </summary>
    internal bool TakesBeforeFrame(int frame) =>
        _frames is not null && !_framesStarted && !_framesEnded && _framesRead < frame + FramesAhead;

    /// <summary>Takes one of the frames <see cref="TakesBeforeStart"/> wants.</summary>
    internal void TakeBeforeStart() => TakeFrame();

    /// <summary>
    /// <see cref="Frames(int, int?, CancellationToken, int)"/> for frames from the caller: the frames before
    /// <paramref name="startFrame"/> are taken but not converted, nor are those FrameSkip won't analyse. Deinterlaced as
    /// FrameDecoder's row-wise yadif: output k from frames k-1, k and k+1 (frame 0 its own previous, the last its own
    /// next), only the rows the conversion reads, at frame k's time.
    /// </summary>
    IEnumerable<byte[]> FramesFromCaller(int startFrame, int? count, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (count is <= 0)
            yield break;
        bool resize = (Width, Height) != (CropRegion.Width, CropRegion.Height);
        var resizer = resize ? new CvResize(CropRegion.Width, CropRegion.Height, Width, Height) : null;
        int w = _codedSize.W, h = _codedSize.H, cw = (w + 1) / 2, ch = ChromaHeight, b = BytesPerSample;
        var yuv = new byte[PackedFrameSize];
        var small = new byte[Width * Height * 3];

        // Each frame converted with its own colour tags (the video's unless it says otherwise), as the file path
        // in-process: one conversion per set of colours, with the rows the resize reads, when the converter says which
        // chroma rows those take; every row without a resize.
        var conversions = new FrameConversions(this, resizer, resizer is not null ? YuvRowsRead(resizer) : null);
        int[] allLuma = [.. Enumerable.Range(0, h)], allChroma = [.. Enumerable.Range(0, ch)];
        int turn = Turn;
        int[] cols = turn != 0 ? [.. Enumerable.Range(0, w)] : [.. Enumerable.Range(CropRegion.X, CropRegion.Width)];
        var bgrRow = resize ? [] : new byte[w * 3];
        var bgr = resize || turn == 0 ? [] : new byte[w * h * 3];
        _framesStarted = true;
        for (int k = startFrame; count is null || k < startFrame + count; k++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            while (_framesRead <= k + FramesAhead && TakeFrame())
            {
            }

            if (_framesRead <= k)
                yield break;
            if (_framesRead > k + 1 + FramesAhead)
                throw new InvalidOperationException($"Frame {k} was passed before it was converted.");
            if ((k - startFrame) % (_frameSkip + 1) == 0)
            {
                var tags = _deinterlace ? _heldTags[k % 3] : TagsOf(_currentFrame);
                var conversion = conversions.For(tags) ?? throw new ShotDetectionException(ShotDetectionError.InvalidInput, string.Create(CultureInfo.InvariantCulture,
                    $"Frame {k}'s colours (color_space '{tags.ColorSpace}', color_range '{tags.ColorRange}', chroma location '{tags.ChromaLocation}'{(tags.Interlaced ? ", interlaced" : "")}) aren't ones the converter takes (the file path converts such a frame with FFmpeg)."));
                var convert = conversion.Yuv;
                int[] luma = conversion.Rows?.Luma ?? allLuma, chroma = conversion.Rows?.Chroma ?? allChroma;
                if (_deinterlace)
                {
                    var cur = _held![k % 3];
                    Deinterlace(_held[Math.Max(k - 1, 0) % 3], cur, _framesRead > k + 1 ? _held[(k + 1) % 3] : cur, _heldTff[k % 3], yuv, luma, chroma, w, h, ch, b);
                }
                else
                {
                    var f = _currentFrame;
                    foreach (int r in luma)
                        f.Y.Span.Slice(r * f.YStride, w * b).CopyTo(yuv.AsSpan(r * w * b, w * b));
                    foreach (int r in chroma)
                    {
                        f.U.Span.Slice(r * f.UStride, cw * b).CopyTo(yuv.AsSpan((w * h + r * cw) * b, cw * b));
                        f.V.Span.Slice(r * f.VStride, cw * b).CopyTo(yuv.AsSpan((w * h + cw * ch + r * cw) * b, cw * b));
                    }
                }

                if (resizer is not null)
                {
                    resizer.ResizeYuv(yuv, small, convert, w, h, turn, CropRegion.X, CropRegion.Y);
                }
                else if (turn != 0)
                {
                    // Turned without a resize (ffmpeg's scale,format=bgr24 and transpose or flips, then the crop, for a
                    // file): the whole frame converted, then the crop's pixels taken from where the turn puts them.
                    for (int y = 0; y < h; y++)
                        convert.Row(yuv, w, h, y, cols, bgr.AsSpan(y * w * 3, w * 3));
                    for (int y = 0; y < CropRegion.Height; y++)
                    {
                        for (int x = 0; x < CropRegion.Width; x++)
                        {
                            var (sx, sy) = CvResize.TurnedSource(turn, CropRegion.X + x, CropRegion.Y + y, w, h);
                            bgr.AsSpan(((sy * w) + sx) * 3, 3).CopyTo(small.AsSpan(((y * CropRegion.Width) + x) * 3));
                        }
                    }
                }
                else
                {
                    // No resize (ffmpeg's scale,format=bgr24 then the crop, for a file): the crop's pixels converted.
                    for (int y = 0; y < CropRegion.Height; y++)
                    {
                        convert.Row(yuv, w, h, CropRegion.Y + y, cols, bgrRow);
                        bgrRow.AsSpan(CropRegion.X * 3, CropRegion.Width * 3).CopyTo(small.AsSpan(y * CropRegion.Width * 3));
                    }
                }
            }

            if (_blackDetect is { } bd)
                _lastBlack = JudgeBlack(k, bd, _deinterlace ? _heldTags[k % 3] : TagsOf(_currentFrame));
            if (_freezeDetect is { } fz)
                CompareFrozen(k, fz);
            yield return small;
        }
    }

    /// <summary>
    /// yadif (mode 0) on rows <paramref name="luma"/> of the luma plane and <paramref name="chroma"/> of each chroma plane,
    /// into <paramref name="yuv"/>: as FrameDecoder's row path, the rows of the field yadif keeps copied from
    /// <paramref name="cur"/>, the others interpolated from the three frames (packed planes, stride = width).
    /// </summary>
    unsafe void Deinterlace(byte[] prev, byte[] cur, byte[] next, bool tff, byte[] yuv, int[] luma, int[] chroma, int w, int h, int ch, int b)
    {
        int cw = (w + 1) / 2, parity = tff ? 0 : 1; // yadif filters with parity tff ^ 1: these rows are interpolated
        fixed (byte* p = prev, c = cur, n = next, d = yuv)
        {
            DeinterlacePlane(_yadif!, p, c, n, d, w, h, luma, parity, b);
            int u = w * h * b;
            DeinterlacePlane(_yadif!, p + u, c + u, n + u, d + u, cw, ch, chroma, parity, b);
            int v = ((w * h) + (cw * ch)) * b;
            DeinterlacePlane(_yadif!, p + v, c + v, n + v, d + v, cw, ch, chroma, parity, b);
        }
    }

    /// <summary>One plane's <paramref name="rows"/> of <see cref="Deinterlace"/> (packed, stride = width × bytes a sample).</summary>
    static unsafe void DeinterlacePlane(FrameReader.IRowDeinterlacer yadif, byte* prev, byte* cur, byte* next, byte* dst, int width, int height, IEnumerable<int> rows, int parity, int b)
    {
        int stride = width * b;
        foreach (int y in rows)
        {
            if (((y ^ parity) & 1) != 0)
                yadif.FilterRow((nint)dst, (nint)prev, (nint)cur, (nint)next, stride, stride, width, height, y, b);
            else
                new ReadOnlySpan<byte>(cur + ((long)y * stride), stride).CopyTo(new Span<byte>(dst + ((long)y * stride), stride));
        }
    }
}
