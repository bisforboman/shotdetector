using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text;

namespace ShotDetector;

/// <summary>
/// The shot list in editors' timeline formats, as scenedetect's save-edl, save-fcp, save-otio, save-qp and
/// save-chapters
/// write them (byte for byte, except that the EDL's comment line names ShotDetector).
/// </summary>
public static class Timeline
{
    /// <summary>save-edl: a CMX 3600 edit decision list, one cut event per shot.</summary>
    /// <param name="result">The detection result.</param>
    /// <param name="title">The TITLE line ($VIDEO_NAME is the video's name); default the video's name.</param>
    /// <param name="reel">The reel name of every event.</param>
    /// <param name="startTimecode">SMPTE "HH:MM:SS:FF" (or "HHMMSSFF") added to every event, to match the source's own timecode.</param>
    public static string Edl(DetectionResult result, string? title = null, string reel = "AX", string? startTimecode = null)
    {
        var shots = result.Shots;
        int? nominal = result.Video.Compatibility >= PySceneDetectVersion.V0_7_3 ? EdlNominalRate(result.Video.Reader.Fps) : null;
        int offset = startTimecode is { } tc && tc.Trim().Length > 0 && shots.Count > 0 ? ParseSmpte(tc, result.Video.Reader.Fps, nominal) : 0;
        var sb = new StringBuilder($"* CREATED WITH SHOTDETECTOR {Version}\n");
        sb.Append($"TITLE: {Template(title ?? "$VIDEO_NAME", result)}\nFCM: NON-DROP FRAME\n\n");
        for (int i = 0; i < shots.Count; i++)
        {
            string a = EdlTimecode(shots[i].Start.PlusFrames(offset), nominal), b = EdlTimecode(shots[i].End.PlusFrames(offset), nominal);
            sb.Append(CultureInfo.InvariantCulture, $"{i + 1:000}  {reel} V     C        {a} {b} {a} {b}\n");
        }

        return sb.ToString();
    }

    /// <summary>save-fcp --format fcpx: Final Cut Pro X XML (FCPXML 1.9) with one asset clip per shot.</summary>
    /// <param name="result">The detection result; needs the video's path.</param>
    /// <param name="name">Name of the asset, event and project; default the video's name.</param>
    public static string Fcpx(DetectionResult result, string? name = null)
    {
        var (shots, video) = (result.Shots, result.Video.Reader);
        if (shots.Count == 0)
            throw new InvalidOperationException("No shots to export.");
        name = Template(name ?? "$VIDEO_NAME", result);
        var fps = video.Fps;
        string total = Rational(Exact(shots[^1].End.Minus(shots[0].Start)));
        var root = new Xml("fcpxml", ("version", "1.9"));
        var resources = root.Add("resources");
        resources.Add("format",
            ("id", "r1"),
            ("name", $"FFVideoFormat{video.SourceHeight}p{Math.Round(fps.Value * 100):0000}"),
            ("frameDuration", Rational(Reduce(fps.Den, fps.Num))),
            ("width", $"{video.SourceWidth}"),
            ("height", $"{video.SourceHeight}"));
        resources.Add("asset", ("id", "r2"), ("name", name), ("start", "0s"), ("duration", total), ("hasVideo", "1"), ("format", "r1"))
            .Add("media-rep", ("kind", "original-media"), ("src", FileUri(PathOf(result))));
        var spine = root.Add("library").Add("event", ("name", name)).Add("project", ("name", name))
            .Add("sequence", ("format", "r1"), ("duration", total), ("tcStart", "0s"), ("tcFormat", "NDF"))
            .Add("spine");
        for (int i = 0; i < shots.Count; i++)
        {
            string start = Rational(Exact(shots[i].Start));
            spine.Add("asset-clip",
                ("name", $"Shot {i + 1}"),
                ("ref", "r2"),
                ("offset", start),
                ("start", start),
                ("duration", Rational(Exact(shots[i].End.Minus(shots[i].Start)))));
        }

        return root.Document();
    }

    /// <summary>save-fcp --format fcp7: Final Cut Pro 7 XML (xmeml 5), one clip item per shot.</summary>
    /// <param name="result">The detection result; needs the video's path.</param>
    /// <param name="name">Name of the project and sequence; default the video's name.</param>
    public static string Fcp7(DetectionResult result, string? name = null)
    {
        var (shots, video) = (result.Shots, result.Video.Reader);
        if (shots.Count == 0)
            throw new InvalidOperationException("No shots to export.");
        name = Template(name ?? "$VIDEO_NAME", result);
        double fps = video.Fps.Value;
        string ntsc = video.Fps.Den != 1 ? "True" : "False", timebase = Int(fps);
        void Rate(Xml parent)
        {
            var rate = parent.Add("rate");
            rate.Add("timebase").Text = timebase;
            rate.Add("ntsc").Text = ntsc;
        }

        var root = new Xml("xmeml", ("version", "5"));
        var project = root.Add("project");
        project.Add("name").Text = name;
        var sequence = project.Add("sequence");
        sequence.Add("name").Text = name;
        sequence.Add("duration").Text = Int(shots[^1].End.Minus(shots[0].Start).Seconds * fps);
        Rate(sequence);
        var timecode = sequence.Add("timecode");
        Rate(timecode);
        timecode.Add("frame").Text = "0";
        timecode.Add("displayformat").Text = "NDF";
        var videoNode = sequence.Add("media").Add("video");
        var chars = videoNode.Add("format").Add("samplecharacteristics");
        chars.Add("width").Text = $"{video.SourceWidth}";
        chars.Add("height").Text = $"{video.SourceHeight}";
        var track = videoNode.Add("track");

        // The source's duration: OpenCV's frame count from the base timecode (frame-based seconds).
        string sourceFrames = Int(FrameTime.Frame(video.OpenCvFrameCount, video.Fps).Seconds * fps);
        for (int i = 0; i < shots.Count; i++)
        {
            var clip = track.Add("clipitem");
            clip.Add("name").Text = $"Shot {i + 1}";
            clip.Add("enabled").Text = "TRUE";
            clip.Add("duration").Text = sourceFrames;
            Rate(clip);
            string start = Int(shots[i].Start.Seconds * fps), end = Int(shots[i].End.Seconds * fps);
            clip.Add("start").Text = start;
            clip.Add("end").Text = end;
            clip.Add("in").Text = start;
            clip.Add("out").Text = end;
            var file = clip.Add("file", ("id", "file1"));
            if (i == 0)
            {
                file.Add("name").Text = name;
                file.Add("pathurl").Text = FileUri(PathOf(result));
                file.Add("duration").Text = sourceFrames;
                Rate(file);
                var fileChars = file.Add("media").Add("video").Add("samplecharacteristics");
                fileChars.Add("width").Text = $"{video.SourceWidth}";
                fileChars.Add("height").Text = $"{video.SourceHeight}";
            }

            var link = clip.Add("link");
            link.Add("linkclipref").Text = "file1";
            link.Add("mediatype").Text = "video";
        }

        return root.Document();
    }

    /// <summary>
    /// save-otio: an OpenTimelineIO Timeline.1 JSON document with a video track (and an audio track) of one clip per
    /// shot. Each clip's available range is the video's length (OpenCV's frame count; null when unknown), as scenedetect
    /// 0.7.3 writes it; before 0.7.3 (<see cref="DetectedVideo.Compatibility"/>) it is 1980 frames, whatever the length.
    /// </summary>
    /// <param name="result">The detection result; needs the video's path.</param>
    /// <param name="name">The timeline's name; default "{video} (PySceneDetect)", scenedetect's.</param>
    /// <param name="audio">Include an audio track.</param>
    public static string Otio(DetectionResult result, string? name = null, bool audio = true)
    {
        string path = Path.GetFullPath(PathOf(result)), file = Path.GetFileName(path);
        double fps = result.Video.Reader.Fps.Value;
        string rate = Stats.PyFloat(fps);

        // write_scene_list_otio's source_duration: base timecode + trunc(CAP_PROP_FRAME_COUNT), round(seconds * fps, 6).
        double? available = result.Video.Compatibility < PySceneDetectVersion.V0_7_3 ? 1980.0
            : result.Video.OpenCvFrameCount is { } count ? Round6(FrameTime.Frame(count, result.Video.Reader.Fps).Seconds * fps)
            : null;
        string Time(double value, int indent)
        {
            string pad = new(' ', indent);
            return $"{{\n{pad}    \"OTIO_SCHEMA\": \"RationalTime.1\",\n{pad}    \"rate\": {rate},\n{pad}    \"value\": {Stats.PyFloat(value)}\n{pad}}}";
        }

        static double Round6(double x) => FrameTime.RoundScaled(x, 1_000_000) / 1e6;  // Python's round(x, 6)
        string Clip(Shot s, string pad) => $$"""
            {
            {{pad}}    "OTIO_SCHEMA": "Clip.2",
            {{pad}}    "name": {{Json(file)}},
            {{pad}}    "source_range": {
            {{pad}}        "OTIO_SCHEMA": "TimeRange.1",
            {{pad}}        "duration": {{Time(Round6(s.End.Minus(s.Start).Seconds * fps), pad.Length + 8)}},
            {{pad}}        "start_time": {{Time(Round6(s.Start.Seconds * fps), pad.Length + 8)}}
            {{pad}}    },
            {{pad}}    "enabled": true,
            {{pad}}    "media_references": {
            {{pad}}        "DEFAULT_MEDIA": {
            {{pad}}            "OTIO_SCHEMA": "ExternalReference.1",
            {{pad}}            "name": {{Json(file)}},
            {{pad}}            "available_range": {{AvailableRange(pad + "            ")}},
            {{pad}}            "available_image_bounds": null,
            {{pad}}            "target_url": {{Json(path)}}
            {{pad}}        }
            {{pad}}    },
            {{pad}}    "active_media_reference_key": "DEFAULT_MEDIA"
            {{pad}}}
            """.Replace("\r\n", "\n");
        string AvailableRange(string pad) => available is not { } duration ? "null" : $$"""
            {
            {{pad}}    "OTIO_SCHEMA": "TimeRange.1",
            {{pad}}    "duration": {{Time(duration, pad.Length + 4)}},
            {{pad}}    "start_time": {{Time(0.0, pad.Length + 4)}}
            {{pad}}}
            """.Replace("\r\n", "\n");
        string Track(string trackName, string kind)
        {
            const string pad = "                    ";
            string clips = string.Join(",\n" + pad, result.Shots.Select(s => Clip(s, pad)));
            string children = result.Shots.Count == 0 ? "[]" : $"[\n{pad}{clips}\n                ]";
            return $$"""
                {
                                "OTIO_SCHEMA": "Track.1",
                                "name": {{Json(trackName)}},
                                "enabled": true,
                                "children": {{children}},
                                "kind": {{Json(kind)}}
                            }
                """.Replace("\r\n", "\n");
        }

        var tracks = new List<string> { Track("Video 1", "Video") };
        if (audio)
            tracks.Add(Track("Audio 1", "Audio"));
        return $$"""
            {
                "OTIO_SCHEMA": "Timeline.1",
                "name": {{Json(Template(name ?? "$VIDEO_NAME (PySceneDetect)", result))}},
                "global_start_time": {{Time(0.0, 4)}},
                "tracks": {
                    "OTIO_SCHEMA": "Stack.1",
                    "enabled": true,
                    "children": [
                        {{string.Join(",\n            ", tracks)}}
                    ]
                }
            }

            """.Replace("\r\n", "\n");
    }

    /// <summary>
    /// save-qp: an x264/x265 QP file forcing a keyframe (I) at frame 0 and at every cut, for encoding the
    /// video so each shot starts on a keyframe.
    /// </summary>
    /// <param name="result">The detection result.</param>
    /// <param name="shiftStart">With a start time, number frames from it (scenedetect's default); false keeps the video's numbers.</param>
    public static string Qp(DetectionResult result, bool shiftStart = true)
    {
        var shots = result.Shots;
        long start = shots.Count > 0 ? shots[0].Start.FrameNum : 0, offset = shiftStart ? start : 0;
        var sb = new StringBuilder().Append(CultureInfo.InvariantCulture, $"{(shiftStart ? 0 : start)} I -1\n");
        foreach (var cut in result.Cuts)
            sb.Append(CultureInfo.InvariantCulture, $"{cut.FrameNum - offset} I -1\n");
        return sb.ToString();
    }

    /// <summary>
    /// scenedetect 0.7.2's save-keyframes: Aegisub's keyframe format v1 (<c>fps 0</c>, as Aegisub documents), frame 0 and
    /// each cut's frame number, one per line.
    /// </summary>
    public static string Keyframes(DetectionResult result)
    {
        var sb = new StringBuilder("# keyframe format v1\nfps 0\n0\n");
        foreach (var cut in result.Cuts)
            sb.Append(CultureInfo.InvariantCulture, $"{cut.FrameNum}\n");
        return sb.ToString();
    }

    /// <summary>
    /// Subtitle Edit's shot changes (its .shotchanges files, and what its Import shot changes reads as seconds): each
    /// cut's time in seconds, one per line, as <see cref="FrameTime.SecondsText"/> writes it (invariant culture,
    /// milliseconds, always with a '.', which is how SE's import picks seconds over frames). The cut frame's
    /// presentation time, so variable frame rates place it right. No line for the video's start (unlike
    /// <see cref="Keyframes"/>); lines joined by '\n' with no newline after the last, as SE's ShotChangesHelper.ToText.
    /// Not a scenedetect output.
    /// </summary>
    /// <param name="result">The detection result.</param>
    public static string ShotChanges(DetectionResult result) => string.Join('\n', result.Cuts.Select(c => c.SecondsText()));

    /// <summary>
    /// scenedetect 0.7.4's save-chapters: a chapter per shot in FFmpeg's metadata format (FFMETADATA1), which ffmpeg adds to
    /// a video without re-encoding: <c>ffmpeg -i video.mp4 -i chapters.txt -map_chapters 1 -codec copy out.mp4</c>. Times
    /// are the shots' exact ones rounded up to a millisecond, so a chapter never starts before its shot's first frame.
    /// </summary>
    /// <param name="result">The detection result.</param>
    /// <param name="title">Each chapter's title: $SCENE_NUMBER is the shot's number, $VIDEO_NAME the video's name, $$ a '$'.</param>
    public static string Chapters(DetectionResult result, string title = "Scene $SCENE_NUMBER")
    {
        var sb = new StringBuilder(";FFMETADATA1\n");
        var values = new Dictionary<string, string> { ["VIDEO_NAME"] = VideoName(result) };
        for (int i = 0; i < result.Shots.Count; i++)
        {
            values["SCENE_NUMBER"] = (i + 1).ToString(CultureInfo.InvariantCulture);
            sb.Append(CultureInfo.InvariantCulture, $"[CHAPTER]\nTIMEBASE=1/1000\nSTART={Milliseconds(result.Shots[i].Start)}\nEND={Milliseconds(result.Shots[i].End)}\n");
            sb.Append("title=").Append(EscapeMetadata(Export.Substitute(title, values))).Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>The time's exact milliseconds, rounded up.</summary>
    static BigInteger Milliseconds(FrameTime t)
    {
        var (num, den) = Exact(t);
        var whole = BigInteger.DivRem(num * 1000, den, out var rest);
        return rest.Sign > 0 ? whole + 1 : whole;
    }

    /// <summary>
    /// scenedetect's _escape_ffmetadata: a backslash before each '\\', '=', ';', '#' and line break, and a space after one
    /// that ends the value, which would escape the line's own end.
    /// </summary>
    internal static string EscapeMetadata(string value)
    {
        var sb = new StringBuilder();
        foreach (char c in value)
        {
            if (c is '\\' or '=' or ';' or '#' or '\n' or '\r')
                sb.Append('\\');
            sb.Append(c);
        }

        return (value.EndsWith('\\') ? sb.Append(' ') : sb).ToString();
    }

    /// <summary>
    /// YouTube's video chapters, for the video's description: a line per chapter, its start in whole seconds ("m:ss",
    /// "h:mm:ss" from an hour on) and a title, "Chapter 1", "Chapter 2"... for the user to rename. YouTube's rules: the
    /// first chapter at 0:00, at least three chapters, each at least 10 s long, the last one too. Shots merge into
    /// chapters greedily: a cut starts a new chapter only when the current one has run at least
    /// <paramref name="minLength"/> seconds by the written times; a last chapter shorter than that joins the one before.
    /// Each cut's time is rounded up to a second, so a chapter starts in its first shot, never on the previous one's last
    /// frames. Times are the cut frames' presentation times from the video's start; the last chapter ends where the
    /// last shot does. Not a scenedetect output (docs/decisions/2026-10-31-youtube-chapters.md).
    /// </summary>
    /// <param name="result">The detection result.</param>
    /// <param name="minLength">Each chapter's least length in seconds: 10 (YouTube's) or more.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minLength"/> is under 10.</exception>
    /// <exception cref="InvalidOperationException">The shots make fewer than three chapters.</exception>
    public static string YouTubeChapters(DetectionResult result, double minLength = 10)
    {
        if (!(minLength >= 10))
            throw new ArgumentOutOfRangeException(nameof(minLength), minLength, "YouTube's chapters are 10 s or longer.");
        var starts = Merge(result, minLength);
        if (starts.Count < 3)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
                $"YouTube needs at least three chapters of {minLength:0.###} s or more; these shots make {starts.Count}."));
        }

        var sb = new StringBuilder();
        for (int i = 0; i < starts.Count; i++)
            sb.Append(CultureInfo.InvariantCulture, $"{ChapterTime(starts[i])} Chapter {i + 1}\n");
        return sb.ToString();
    }

    /// <summary>
    /// Chapter points from the shots, by <see cref="YouTubeChapters"/>' rule with any least length: the first at 0, then
    /// each cut, rounded up to a whole second, that comes at least <paramref name="minLength"/> seconds after the chapter
    /// before; a last chapter shorter than that joins the one before. For any player's chapters (YouTube's own checks,
    /// 10 s and three chapters, are <see cref="YouTubeChapters"/>'), so every export picks the same points from the same
    /// shots.
    /// </summary>
    /// <param name="result">The detection result.</param>
    /// <param name="minLength">Each chapter's least length in seconds, above 0.</param>
    /// <returns>The chapters' starts, whole seconds from the video's start; one (at 0) when the shots make one chapter.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minLength"/> isn't above 0.</exception>
    public static IReadOnlyList<TimeSpan> ChapterStarts(DetectionResult result, double minLength = 10) =>
        [.. Merge(result, minLength).Select(s => TimeSpan.FromSeconds(s))];

    static List<long> Merge(DetectionResult result, double minLength)
    {
        var shots = result.Shots;
        return ChapterStarts(result.Cuts.Select(c => c.Seconds), shots.Count > 0 ? shots[^1].End.Seconds : 0, minLength);
    }

    /// <summary>
    /// The chapters' starts in whole seconds: 0, then each cut rounded up (from its milliseconds, so a float a hair over
    /// a whole second stays on it) that is at least <paramref name="minLength"/> after the chapter before; the last start
    /// dropped while its chapter would end under <paramref name="minLength"/> before <paramref name="end"/>.
    /// </summary>
    internal static List<long> ChapterStarts(IEnumerable<double> cutSeconds, double end, double minLength)
    {
        if (!(minLength > 0))
            throw new ArgumentOutOfRangeException(nameof(minLength), minLength, "A chapter's least length is above 0 s.");
        var starts = new List<long> { 0 };
        foreach (double cut in cutSeconds)
        {
            long t = (long)Math.Ceiling(Math.Round(cut, 3, MidpointRounding.AwayFromZero));
            if (t - starts[^1] >= minLength)
                starts.Add(t);
        }

        while (starts.Count > 1 && end - starts[^1] < minLength)
            starts.RemoveAt(starts.Count - 1);
        return starts;
    }

    /// <summary>A chapter's timestamp as YouTube shows them: "m:ss", or "h:mm:ss" from an hour on.</summary>
    internal static string ChapterTime(long seconds) => seconds >= 3600
        ? string.Create(CultureInfo.InvariantCulture, $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}")
        : string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");

    /// <summary>scenedetect's name templates: $VIDEO_NAME is the video's name.</summary>
    static string Template(string text, DetectionResult result) => text.Replace("$VIDEO_NAME", VideoName(result));

    static string Version => typeof(Timeline).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "";

    static string PathOf(DetectionResult result) =>
        result.VideoPath ?? throw new InvalidOperationException("This export needs the video as a file path; the input was a Stream.");

    /// <summary>The video's name as scenedetect gives it: the file name without extension, cut at an image sequence's '%'.</summary>
    internal static string VideoName(DetectionResult result) =>
        result.VideoPath is { } path ? VideoName(path, result.Video.Compatibility) : "stream";

    /// <summary>
    /// $VIDEO_NAME in output file names (split-video, save-images, the CLI's paths): the file name without its extension,
    /// and from 0.7.3 a URL's name as <see cref="VideoName(string, PySceneDetectVersion)"/> gives it.
    /// </summary>
    internal static string FileNameOf(string path, PySceneDetectVersion compatibility) =>
        compatibility >= PySceneDetectVersion.V0_7_3 && path.Contains("://", StringComparison.Ordinal)
            ? VideoName(path, compatibility)
            : Path.GetFileNameWithoutExtension(path);

    /// <summary>
    /// VideoStreamCv2.name: get_file_name(path) without the extension (from the last '.'), cut at an image sequence's
    /// last '%'. From 0.7.3 a URL (anything with "://") is named by its path's last non-empty segment, percent-decoded,
    /// so the query and fragment stay out; with no path, by its host (and "_port"), extension kept (#197).
    /// </summary>
    internal static string VideoName(string path, PySceneDetectVersion compatibility)
    {
        string name;
        if (compatibility >= PySceneDetectVersion.V0_7_3 && path.Contains("://", StringComparison.Ordinal))
        {
            var (host, urlPath) = SplitUrl(path);
            string? segment = urlPath.Split('/').LastOrDefault(seg => seg.Length > 0);
            if (segment is null)
                return Sequence(host);
            name = Uri.UnescapeDataString(segment);
        }
        else
        {
            name = Path.GetFileName(path);
        }

        int dot = name.LastIndexOf('.');
        if (dot >= 0)
            name = name[..dot];
        return Sequence(name);

        static string Sequence(string n) => n.LastIndexOf('%') is var seq and >= 0 ? n[..seq] : n;
    }

    /// <summary>urllib.parse.urlsplit's path, and its hostname (lower case, no userinfo) with "_port" when there is one.</summary>
    static (string Host, string Path) SplitUrl(string url)
    {
        string rest = url;
        int colon = url.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0 && char.IsAsciiLetter(url[0]) && url[..colon].All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.'))
            rest = url[(colon + 1)..];
        string netloc = "";
        if (rest.StartsWith("//", StringComparison.Ordinal))
        {
            int end = rest.IndexOfAny(['/', '?', '#'], 2);
            netloc = end < 0 ? rest[2..] : rest[2..end];
            rest = end < 0 ? "" : rest[end..];
        }

        int stop = rest.IndexOfAny(['?', '#']);
        string urlPath = stop < 0 ? rest : rest[..stop];
        string hostPort = netloc[(netloc.LastIndexOf('@') + 1)..], host = hostPort, port = "";
        if (hostPort.StartsWith('[') && hostPort.IndexOf(']', StringComparison.Ordinal) is var close and > 0)
            (host, port) = (hostPort[1..close], hostPort[(close + 1)..].StartsWith(':') ? hostPort[(close + 2)..] : "");
        else if (hostPort.IndexOf(':', StringComparison.Ordinal) is var c and >= 0)
            (host, port) = (hostPort[..c], hostPort[(c + 1)..]);
        host = host.ToLowerInvariant();
        bool hasPort = port.Length > 0 && port.All(char.IsAsciiDigit) && int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > 0;
        return (host.Length > 0 && hasPort ? $"{host}_{int.Parse(port, CultureInfo.InvariantCulture)}" : host, urlPath);
    }

    /// <summary>
    /// _edl_nominal_rate (0.7.3): frames per timecode second for non-drop-frame timecode, the whole rate for whole
    /// rates and N for N * 1000/1001 (framerate_to_fraction of the float rate); null for any other rate.
    /// </summary>
    internal static int? EdlNominalRate(Fps fps)
    {
        var canonical = Fps.FromFloat(fps.Value);
        return canonical.Den == 1 ? canonical.Num
            : canonical.Den == 1001 && canonical.Num % 1000 == 0 ? canonical.Num / 1000
            : null;
    }

    /// <summary>
    /// _edl_timecode: with a nominal rate (0.7.3), HH:MM:SS:FF counting the frame number at that rate; otherwise from
    /// the float seconds, frames as int((seconds * fps) % fps).
    /// </summary>
    static string EdlTimecode(FrameTime t, int? nominal)
    {
        if (nominal is { } rate)
        {
            long frameNum = t.FrameNum, total = PyFloorDiv(frameNum, rate);
            return string.Create(CultureInfo.InvariantCulture,
                $"{PyFloorDiv(total, 3600):00}:{PyMod(PyFloorDiv(total, 60), 60):00}:{PyMod(total, 60):00}:{PyMod(frameNum, rate):00}");
        }

        double s = t.Seconds, fps = t.Fps.Value;
        int hours = (int)PyFloorDiv(s, 3600), minutes = (int)PyFloorDiv(PyMod(s, 3600), 60), seconds = (int)PyMod(s, 60);
        int frames = (int)PyMod(s * fps, fps);
        return string.Create(CultureInfo.InvariantCulture, $"{hours:00}:{minutes:00}:{seconds:00}:{frames:00}");
    }

    /// <summary>Python's int //: floored.</summary>
    static long PyFloorDiv(long a, long b) => (long)Math.Floor((decimal)a / b);

    /// <summary>Python's int %: the divisor's sign.</summary>
    static long PyMod(long a, long b) => a - (b * PyFloorDiv(a, b));

    /// <summary>Python's float %: fmod, moved into the divisor's sign.</summary>
    static double PyMod(double a, double b)
    {
        double m = a % b;
        if (m != 0 && (m < 0) != (b < 0))
            m += b;
        return m;
    }

    /// <summary>Python's float // (float_floor_div): (a - fmod(a, b)) / b, floored, with its rounding correction.</summary>
    static double PyFloorDiv(double a, double b)
    {
        double mod = a % b, div = (a - mod) / b;
        if (mod != 0 && (b < 0) != (mod < 0))
            div -= 1.0;
        if (div == 0)
            return 0.0;
        double floor = Math.Floor(div);
        return div - floor > 0.5 ? floor + 1.0 : floor;
    }

    /// <summary>
    /// _parse_edl_start_timecode: SMPTE HH:MM:SS:FF or HHMMSSFF to a frame count; with a nominal rate (0.7.3), the
    /// seconds count that many frames each.
    /// </summary>
    static int ParseSmpte(string value, Fps fps, int? nominal)
    {
        string v = value.Trim();
        string[] parts = v.Contains(':') ? v.Split(':')
            : v.Length == 8 && v.All(char.IsDigit) ? [v[..2], v[2..4], v[4..6], v[6..]]
            : throw new ArgumentException($"Invalid start timecode '{value}': expected HH:MM:SS:FF or 8 digits (HHMMSSFF).");
        if (parts.Length != 4 || !parts.All(p => p.Length > 0 && p.All(char.IsDigit)))
            throw new ArgumentException($"Invalid start timecode '{value}': expected HH:MM:SS:FF or 8 digits (HHMMSSFF).");
        int[] n = parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        int maxFrames = nominal ?? (int)Math.Ceiling(fps.Value);
        if (n[1] >= 60 || n[2] >= 60 || n[3] >= maxFrames)
            throw new ArgumentException($"Invalid start timecode '{value}': MM<60, SS<60, FF<{maxFrames} required.");
        int seconds = (n[0] * 3600) + (n[1] * 60) + n[2];
        return nominal is { } rate ? (seconds * rate) + n[3] : (int)Math.Round(seconds * fps.Value) + n[3];
    }

    /// <summary>Python's round() to an integer (half to even), as text.</summary>
    static string Int(double x) => ((long)Math.Round(x, MidpointRounding.ToEven)).ToString(CultureInfo.InvariantCulture);

    /// <summary>FrameTimecode's exact seconds: pts × time_base (a frame number counts in 1/fps).</summary>
    static (BigInteger Num, BigInteger Den) Exact(FrameTime t) =>
        t.TbDen > 0 ? Reduce(t.Value, t.TbDen) : Reduce((BigInteger)t.FrameNum * t.Fps.Den, t.Fps.Num);

    static (BigInteger Num, BigInteger Den) Reduce(BigInteger num, BigInteger den)
    {
        var g = BigInteger.GreatestCommonDivisor(num, den);
        return g.IsZero ? (0, 1) : (num / g, den / g);
    }

    /// <summary>FCPXML rational time: "n/ds", or "ns" for whole seconds.</summary>
    static string Rational((BigInteger Num, BigInteger Den) r) => r.Den.IsOne ? $"{r.Num}s" : $"{r.Num}/{r.Den}s";

    /// <summary>pathlib's as_uri of the absolute path: file:///C:/dir/a%20b.mp4 (Windows) or file:///dir/a%20b.mp4.</summary>
    static string FileUri(string path)
    {
        string full = Path.GetFullPath(path).Replace('\\', '/');
        static string Quote(string p) => string.Join('/', p.Split('/').Select(Uri.EscapeDataString));
        return OperatingSystem.IsWindows() && full.Length > 1 && full[1] == ':' ? "file:///" + full[..2] + Quote(full[2..]) : "file://" + Quote(full);
    }

    /// <summary>A JSON string as Python's json.dumps writes it (ensure_ascii).</summary>
    static string Json(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (char c in s)
        {
            sb.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                '\b' => "\\b",
                '\f' => "\\f",
                _ when c < 0x20 || c > 0x7e => $"\\u{(int)c:x4}",
                _ => c.ToString(),
            });
        }

        return sb.Append('"').ToString();
    }

    /// <summary>An element tree printed as Python's minidom toprettyxml(indent="  ") prints it.</summary>
    sealed class Xml(string name, params (string Key, string Value)[] attributes)
    {
        readonly List<Xml> _children = [];

        public string? Text { get; set; }

        public Xml Add(string child, params (string Key, string Value)[] attrs)
        {
            var x = new Xml(child, attrs);
            _children.Add(x);
            return x;
        }

        public string Document()
        {
            var sb = new StringBuilder("<?xml version=\"1.0\" ?>\n");
            Write(sb, "");
            return sb.ToString();
        }

        void Write(StringBuilder sb, string indent)
        {
            sb.Append(indent).Append('<').Append(name);
            foreach (var (k, v) in attributes)
                sb.Append(' ').Append(k).Append("=\"").Append(Escape(v, attribute: true)).Append('"');
            if (Text is not null)
            {
                sb.Append('>').Append(Escape(Text, attribute: false)).Append("</").Append(name).Append(">\n");
            }
            else if (_children.Count == 0)
            {
                sb.Append("/>\n");
            }
            else
            {
                sb.Append(">\n");
                foreach (var c in _children)
                    c.Write(sb, indent + "  ");
                sb.Append(indent).Append("</").Append(name).Append(">\n");
            }
        }

        static string Escape(string s, bool attribute)
        {
            s = s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
            return attribute ? s.Replace("\"", "&quot;") : s;
        }
    }
}
