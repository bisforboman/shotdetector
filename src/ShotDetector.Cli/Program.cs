using System.Globalization;
using System.Reflection;
using ShotDetector;

const string Usage = """
    Usage: shotdetect -i <video> [options]
           shotdetect qc -i <file> [options]   delivery checks (loudness ...): shotdetect qc --help
           shotdetect diff <old> <new> [options]   what changed between two cuts: shotdetect diff --help

      -i, --input <file|url|->           Video file, a URL (http, rtsp, ...), or - for standard input

      -d, --detector <name>              adaptive, content, threshold, hist or hash (default: adaptive). Repeat
                                         to combine detectors, as scenedetect does: -t, -m and --filter-mode
                                         after a -d apply to that detector (-d content -t 30 -d threshold -t 8)
      --filter-mode <merge|suppress>     content: how min-scene-len is enforced (default merge)
      --drop-short-scenes                Detect without min-scene-len, then drop shots shorter than it
      --merge-last-scene                 Merge the last shot into the previous one if shorter than min-scene-len
      --downscale <n>                    Downscale frames by n (scenedetect -d); default (or 0) automatic, 1 = none
      -t, --threshold <n>                content: content_val threshold (default 27)
                                         adaptive: adaptive ratio threshold (default 3)
                                         threshold: mean pixel level of a fade (default 12)
                                         hist: drop in histogram correlation (default 0.20; 0.05 with --compat 0.7.1)
                                         hash: fraction of hash bits that differ (default 0.35; 0.395 with --compat 0.7.1)
      -m, --min-scene-len <time>         Minimum shot length: frames (15), seconds (0.6s, 0.6) or HH:MM:SS.mmm (default 0.6s)
      -c, --min-content-val <n>          adaptive: minimum content_val for a cut (default 15)
          --frame-window <n>             adaptive: frames on each side to average (default 2)
      -w, --weights <h> <s> <l> <e>      content/adaptive: weights of hue, saturation, luma and edge
                                         differences in content_val (default 1 1 1 0)
      -k, --kernel-size <n>              content/adaptive: odd size >= 3 to widen edges by
                                         (default: from the resolution)
      -l, --luma-only                    Only use the V (brightness) channel (overrides --weights)
      -b, --bins <n>                     hist: number of luma histogram bins (default 128; 256 with --compat 0.7.1)
          --hash-size <n>                hash: hash is n x n bits (default 8; 16 with --compat 0.7.1)
          --hash-lowpass <n>             hash: shrink frames to size*n pixels per side first (default 2)
      -f, --fade-bias <-1..1>            threshold: cut position between fade-out (-1) and fade-in (+1)
          --min-out-length <time>        threshold: ignore fade-outs shorter than this (default 0.1s; none with --compat 0.7.1)
          --compat <0.7.4|0.7.3|0.7.2|0.7.1>  Which PySceneDetect release to reproduce (default 0.7.4; 0.7.2 and
                                         0.7.1 are obsolete)
          --frame-rate <fps>             Override the detected frame rate (scenedetect -f); also the
                                         rate of an image sequence such as frames/%04d.png (default 25)
          --ffmpeg-dir <dir>             Folder containing ffmpeg and ffprobe (default: found on PATH)
          --decoder <auto|inprocess|process>  auto (default): FFmpeg 8's shared libraries in this process
                                         when they load (faster, less memory), else the ffmpeg executable
                                         (an http(s) URL they can't open is an error, not handed to it);
                                         inprocess: the libraries or an error; process: the executable
      -s, --start <time>                 Start here: HH:MM:SS[.mmm], seconds (12.5s) or 1-based frame (300)
      -e, --end <time>                   Stop here (exclusive); same formats, frames 0-based
          --duration <time>              Analyse this much from the start (not with --end)
          --frame-skip <n>               Analyse every (n+1)th frame (not with --stats)
          --deinterlace [auto|on|off]    Deinterlace (ffmpeg's yadif) before analysis: on (no value),
                                         or auto: when the stream is flagged interlaced
          --crop <x0> <y0> <x1> <y1>     Only analyse this part of the frame (inclusive pixel corners)
          --threads <n>                  Decoder threads (0 = FFmpeg's choice; default: the CPUs, at most 16, as
                                         OpenCV; twice that for h264/HEVC up to 1080p). ~7 MB each at 1080p
          --sequential                   Score the file in one pass instead of in chunks (parallel, with the
                                         same result, is the default for long local files from 4 CPUs on and
                                         for frames up to 3840x2160)
          --parallel                     Score a long local file in chunks from 4 CPUs on, at any frame size,
                                         and say why when it can't
          --ffmpeg-resize                Downscale with ffmpeg bilinear instead of an exact port of
                                         cv2.resize (faster, but cuts can differ from PySceneDetect)
          --csv <file>                   Write shot list as CSV
          --skip-cuts                    Leave the "Timecode List:" row out of the CSV (list-scenes -s)
      -q, --quiet                        Don't print the shot list (list-scenes -q)
          --json <file>                  Write shot list as JSON
          --stats <file>                 Write per-frame metrics as CSV (like scenedetect -s)
          --save-images <dir>            Save JPEG thumbnails per shot (like scenedetect save-images)
          --num-images <n>               Thumbnails per shot (default 3)
          --image-interval <duration>    One thumbnail per <duration> of each shot instead (save-images -i, 0.7.3):
                                         floor(length / duration) + 1 per shot; seconds (2s), HH:MM:SS or frames
          --min-images <n>, --max-images <n>   Fewest and most per shot with --image-interval (max 0: no limit)
          --frame-margin <n>             Frames to keep away from each end of a shot (default 1)
          --image-width <px>, --image-height <px>, --image-scale <factor>, --image-format <jpg|png|webp>
          --image-quality <0-100>        JPEG/WebP quality (default 95 JPEG, 100 WebP; JPEG approximately)
          --image-compression <0-9>      PNG compression (default 3)
          --save-html <file>             Write the shot list as an HTML page with thumbnails (scenedetect
                                         save-html); images go to --save-images <dir>, or next to the page
          --html-no-images               Leave the thumbnails out of the HTML page
          --contact-sheet <file>         A contact sheet, .png or .pdf: a row per shot, its number, timecode and
                                         length, then save-images' frames (--num-images, --frame-margin) at
                                         --contact-sheet-width <px> (default 320). Not in scenedetect
          --html-image-width <px>, --html-image-height <px>   Size attributes of the HTML thumbnails
          --save-edl <file>              CMX 3600 EDL (scenedetect save-edl); --edl-title <t>, --edl-reel <r>,
                                         --edl-start-timecode <HH:MM:SS:FF>
          --save-fcp <file>              Final Cut Pro XML (save-fcp); --fcp-format <fcpx|fcp7> (default fcpx)
          --save-otio <file>             OpenTimelineIO timeline (save-otio); --otio-name <n>, --otio-no-audio
          --save-keyframes <file>        Aegisub keyframes file, a line per cut (save-keyframes)
          --save-shotchanges <file>      Subtitle Edit's shot changes: each cut's time in seconds, a line per cut
                                         (SE: Video > Generate/import shot changes > Import). Not in scenedetect
          --save-chapters <file>         A chapter per shot in FFmpeg's metadata format (save-chapters), for ffmpeg
                                         -i <video> -i <file> -map_chapters 1 -codec copy <out>; --chapter-title <t>
                                         (default "Scene $SCENE_NUMBER"; $VIDEO_NAME works too)
          --save-youtube-chapters <file> YouTube chapters for the description ("0:00 Chapter 1"), shots merged into
                                         chapters of --chapter-min-length <s> or more (default 10). Not in scenedetect
          --save-qp <file>               x264 QP file with a keyframe at each cut (save-qp); --qp-disable-shift
          --split-video <dir>            Cut the video into one mp4 per shot (like scenedetect split-video)
          --image-filename <template>    save-images name, no extension (default $VIDEO_NAME-Scene-$SCENE_NUMBER-$IMAGE_NUMBER)
          --split-filename <template>    split-video name (default $VIDEO_NAME-Scene-$SCENE_NUMBER)
      -o, --output <dir>                 Folder for outputs given as relative paths; $VIDEO_NAME works in every output path
          --config <file>                scenedetect's config file (scenedetect.cfg): its values are the defaults; keys
                                         ShotDetector doesn't have are listed on stderr
          --load-scenes <csv>            Take the shots from a scene list CSV instead of detecting (scenedetect load-scenes)
          --load-scenes-column <name>    Its column with each shot's start (default "Start Frame")
          --split-copy                   Copy streams instead of re-encoding (fast; cuts on keyframes)
          --split-high-quality           CRF 17, preset slow (instead of 22, veryfast)
          --split-crf <n>, --split-preset <name>, --split-args "<ffmpeg args>"
          --split-expand                 Stretch the first/last clip to the video's start/end (with -s/-e)
          --probe                        Only describe the input (container, video, every stream), then stop
          --probe-json                   The same as JSON on standard output
          --waveform <file.dat>          Only write the audio's waveform peaks as BBC audiowaveform's .dat (for
                                         peaks.js and other viewers), then stop; video or audio-only input
          --waveform-zoom <n>            Samples per point (audiowaveform --zoom; default 256)
          --waveform-pixels-per-second <n>  Points per second instead
          --waveform-bits <8|16>         Resolution of the .dat (default 16)
          --waveform-split-channels      One waveform per channel (default: the channels averaged)
          --audio-filter <graph>         Only run an ffmpeg -af filter graph over the audio, then stop: analysis
                                         filters' results (silencedetect, ebur128=metadata=1, astats=metadata=1)
                                         go to standard output with their times
          --audio-out <file>             Write the (filtered) audio, encoded by the extension (.mp3, .m4a, .wav, ...)
          --loudness                     Only measure the audio's loudness (EBU R128 / BS.1770, FFmpeg's ebur128):
                                         integrated loudness, loudness range, true and sample peak; then stop,
                                         exit code 3 when integrated loudness or true peak is out of range
          --loudness-json                The same as JSON on standard output
          --loudness-target <LUFS>       Integrated loudness target (default -23, EBU R128)
          --loudness-tolerance <LU>      How far from the target still passes (default 0.5)
          --true-peak-max <dBTP>         Highest true peak that passes (default -1)
          --loudness-preset <name>       The limits of a qc preset: ebu-r128 (default), atsc-a85, streaming-14,
                                         streaming-16 (--loudness is qc's loudness check alone)
          --find-tone                    Only list reference tone (1 kHz line-up tone) in the audio, then stop;
                                         video or audio-only input. Not in scenedetect
          --trim-tone                    Leave reference tone at the start and end out of detection
                                         (not with -s/-e/--duration); the tone found goes to stderr
          --tone-min-duration <seconds>  Shortest tone that counts (default 5)
          --tone-search <seconds>        Search only the first seconds of audio (default: all of it)
          --version                      Print shotdetect's version, then stop
    """;

bool skipCuts = false, quiet = false, htmlNoImages = false, findTone = false, probe = false, probeJson = false;
bool loudness = false, loudnessJson = false;
double? loudnessTarget = null, loudnessTolerance = null, truePeakMax = null;
var loudnessPreset = QcPreset.EbuR128;
string? waveformPath = null, audioFilter = null, audioOut = null;
var waveform = new FrameReader.WaveformOptions();
var waveformBits = FrameReader.WaveformBits.Sixteen;
int? htmlWidth = null, htmlHeight = null;
string? htmlPath = null;
string? edlPath = null, edlTitle = null, edlReel = "AX", edlStart = null, fcpPath = null, fcpFormat = "fcpx";
string? otioPath = null, otioName = null, qpPath = null, keyframesPath = null, shotChangesPath = null, chaptersPath = null, metadataPath = null;
string chapterTitle = "Scene $SCENE_NUMBER";
double chapterMinLength = 10;
string? contactSheetPath = null;
int contactSheetWidth = 320;
bool otioAudio = true, qpShift = true;
string? outputDir = null, loadScenes = null, loadColumn = "Start Frame";
string? input = null, csvPath = null, jsonPath = null, statsPath = null, imagesDir = null, splitDir = null;
var options = new DetectionOptions();
var detectorList = new List<DetectorSettings>();  // -d ... each with its own -t/-m/--filter-mode
var given = new HashSet<string>();                 // options given on the command line (they beat the config file)
Config? config = null;
var images = new ImageOptions();
int? minImages = null, maxImages = null;           // --min-images, --max-images: checked once the config file's are in
bool configNumAndInterval = false;                 // the config file sets both save-images num-images and interval
var split = new SplitOptions();

// shotdetect qc: the delivery checks, a command of its own (Qc.cs).
if (args.Length > 0 && args[0] == "qc")
    return Qc.Run(args[1..]);

// shotdetect diff: two cuts of a programme compared shot by shot, a command of its own (Diff.cs).
if (args.Length > 0 && args[0] == "diff")
    return Diff.Run(args[1..]);

try
{
    // scenedetect's config file first: its values are the defaults the command line overrides.
    int configAt = Array.IndexOf(args, "--config"); // -c is --min-content-val here, as detect-adaptive -c
    if (configAt >= 0)
    {
        if (configAt + 1 >= args.Length)
            throw new ArgumentException("--config needs a file");
        config = Config.Read(args[configAt + 1]);
        ApplyConfig(config);
    }

    for (int i = 0; i < args.Length; i++)
    {
        given.Add(args[i]);
        string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
        double NextDouble() => double.Parse(Next(), CultureInfo.InvariantCulture);
        int NextInt() => int.Parse(Next(), CultureInfo.InvariantCulture);
        switch (args[i])
        {
            case "-i" or "--input":
                input = Next();
                break;
            case "-d" or "--detector":
                detectorList.Add(new DetectorSettings(KindOf(Next())));
                break;
            case "-t" or "--threshold":
                if (detectorList.Count > 0)
                    detectorList[^1] = detectorList[^1] with { Threshold = NextDouble() };
                else
                    options = options with { Threshold = NextDouble() };
                break;
            case "--filter-mode":
                var mode = Next() switch
                {
                    "merge" => FlashFilterMode.Merge,
                    "suppress" => FlashFilterMode.Suppress,
                    var m => throw new ArgumentException($"Unknown filter mode '{m}' (merge or suppress)"),
                };
                if (detectorList.Count > 0)
                    detectorList[^1] = detectorList[^1] with { FilterMode = mode };
                else
                    options = options with { FilterMode = mode };
                break;
            case "--drop-short-scenes":
                options = options with { DropShortScenes = true };
                break;
            case "--merge-last-scene":
                options = options with { MergeLastScene = true };
                break;
            case "--downscale":
                options = options with { Downscale = NextInt() is var factor and not 0 ? factor : null }; // 0: automatic, as -d 0 (0.7.3)
                break;
            case "-m" or "--min-scene-len":
                if (detectorList.Count > 0)
                    detectorList[^1] = detectorList[^1] with { MinSceneLength = Next() };
                else
                    options = options with { MinSceneLength = Next() };
                break;
            case "-c" or "--min-content-val":
                options = options with { MinContentVal = NextDouble() };
                break;
            case "--frame-window":
                options = options with { FrameWindow = NextInt() };
                break;
            case "-w" or "--weights":
                options = options with { Weights = (NextDouble(), NextDouble(), NextDouble(), NextDouble()) };
                break;

            // -1 is scenedetect's spelling of "automatic".
            case "-k" or "--kernel-size":
                options = options with { KernelSize = NextInt() is var k and not -1 ? k : null };
                break;
            case "-b" or "--bins":
                options = options with { Bins = NextInt() };
                break;
            case "--hash-size":
                options = options with { HashSize = NextInt() };
                break;
            case "--hash-lowpass":
                options = options with { HashLowpass = NextInt() };
                break;
            case "-f" or "--fade-bias":
                options = options with { FadeBias = NextDouble() };
                break;
            case "--min-out-length":
                options = options with { MinOutLength = Next() };
                break;
            case "-l" or "--luma-only":
                options = options with { LumaOnly = true };
                break;
            case "--ffmpeg-resize":
                options = options with { FfmpegResize = true };
                break;
            case "--threads":
                options = options with { DecodeThreads = NextInt() };
                break;
            case "--sequential":
                options = options with { Mode = DetectionMode.Sequential };
                break;
            case "--parallel":
                options = options with { Mode = DetectionMode.Parallel };
                break;
            case "--chunks": // not in --help: CI forces a chunk count on short samples
                options = options with { Mode = DetectionMode.Parallel, Chunks = NextInt() };
                break;
            case "--convert-threads": // not in --help: CI and timings, converting apart from decoding in-process
                options = options with { ConvertThreads = NextInt() };
                break;
            case "--always-bt601": // not in --help: compares with OpenCV 5.0's Windows wheel, which converts with BT.601
                options = options with { AlwaysBt601 = true };
                break;
            case "--ffmpeg-dir":
                options = options with { FfmpegDirectory = Next() };
                break;
            case "--decoder":
                options = options with
                {
                    Decoder = Next() switch
                    {
                        "auto" => VideoDecoder.Auto,
                        "process" => VideoDecoder.FfmpegProcess,
                        "inprocess" => VideoDecoder.InProcess,
                        var d => throw new ArgumentException($"Unknown decoder '{d}' (auto, inprocess or process)"),
                    },
                };
                break;
            case "--frame-rate" or "--framerate":
                options = options with { FrameRate = NextDouble() };
                break;
            case "--compat":
                options = options with
                {
                    Compatibility = Next() switch
                    {
                        "0.7.4" => PySceneDetectVersion.V0_7_4,
                        "0.7.3" => PySceneDetectVersion.V0_7_3,
#pragma warning disable CS0618 // obsolete until the next major version removes them
                        "0.7.2" => PySceneDetectVersion.V0_7_2,
                        "0.7.1" => PySceneDetectVersion.V0_7_1,
#pragma warning restore CS0618
                        var v => throw new ArgumentException($"Unknown --compat version '{v}' (0.7.4, 0.7.3, 0.7.2 or 0.7.1; 0.6.4 was dropped in 0.9.0)"),
                    },
                };
                break;
#if FASTYUV
            // The FastYuv package as its README pairs it: the converter, and yadif on the rows read (in-process
            // deinterlacing only; unused otherwise).
            case "--fast-yuv":
                options = options with { Yuv420Converter = new ShotDetector.FastYuv.SwscaleYuv420(), Yadif = new ShotDetector.FastYuv.Yadif() };
                break;
#endif
            case "--csv":
                csvPath = Next();
                break;
            case "--skip-cuts":
                skipCuts = true;
                break;
            case "--save-html":
                htmlPath = Next();
                break;
            case "--save-edl":
                edlPath = Next();
                break;
            case "--edl-title":
                edlTitle = Next();
                break;
            case "--edl-reel":
                edlReel = Next();
                break;
            case "--edl-start-timecode":
                edlStart = Next();
                break;
            case "--save-fcp":
                fcpPath = Next();
                break;
            case "--fcp-format":
                fcpFormat = Next();
                if (fcpFormat is not ("fcpx" or "fcp7"))
                    throw new ArgumentException("--fcp-format must be fcpx or fcp7");
                break;
            case "--save-otio":
                otioPath = Next();
                break;
            case "--otio-name":
                otioName = Next();
                break;
            case "--otio-no-audio":
                otioAudio = false;
                break;
            case "--save-qp":
                qpPath = Next();
                break;
            case "--save-keyframes":
                keyframesPath = Next();
                break;
            case "--save-shotchanges":
                shotChangesPath = Next();
                break;
            case "--contact-sheet":
                contactSheetPath = Next();
                if (Path.GetExtension(contactSheetPath).ToLowerInvariant() is not (".png" or ".pdf"))
                    throw new ArgumentException("--contact-sheet is a .png or a .pdf file");
                break;
            case "--contact-sheet-width":
                contactSheetWidth = NextInt();
                break;
            case "--save-chapters":
                metadataPath = Next();
                break;
            case "--chapter-title":
                chapterTitle = Next();
                break;
            case "--save-youtube-chapters":
                chaptersPath = Next();
                break;
            case "--chapter-min-length":
                chapterMinLength = NextDouble();
                break;
            case "--qp-disable-shift":
                qpShift = false;
                break;
            case "--html-no-images":
                htmlNoImages = true;
                break;
            case "--html-image-width":
                htmlWidth = NextInt();
                break;
            case "--html-image-height":
                htmlHeight = NextInt();
                break;
            case "-q" or "--quiet":
                quiet = true;
                break;
            case "--json":
                jsonPath = Next();
                break;
            case "--stats":
                statsPath = Next();
                options = options with { CollectStats = true };
                break;
            case "--save-images":
                imagesDir = Next();
                break;
            case "--num-images":
                images = images with { NumImages = NextInt() };
                break;
            case "--image-interval":
                images = images with { Interval = Next() };
                break;
            case "--min-images":
                minImages = NextInt();
                break;
            case "--max-images":
                maxImages = NextInt();
                break;
            case "--frame-margin":
                images = images with { FrameMargin = NextInt() };
                break;
            case "--image-width":
                images = images with { Width = NextInt() };
                break;
            case "--image-height":
                images = images with { Height = NextInt() };
                break;
            case "--image-scale":
                images = images with { Scale = NextDouble() };
                break;
            case "--image-format":
                images = images with { Format = Next() };
                break;
            case "--image-quality":
                images = images with { Quality = NextInt() };
                break;
            case "--image-compression":
                images = images with { Compression = NextInt() };
                break;
            case "-s" or "--start":
                options = options with { StartTime = Next() };
                break;
            case "-e" or "--end":
                options = options with { EndTime = Next() };
                break;
            case "--duration":
                options = options with { RangeDuration = Next() };
                break;
            case "--frame-skip":
                options = options with { FrameSkip = NextInt() };
                break;
            case "--deinterlace":
                // An optional value: --deinterlace alone means on.
                options = options with
                {
                    Deinterlace = i + 1 < args.Length && args[i + 1] is "auto" or "on" or "off"
                        ? args[++i] switch { "auto" => DeinterlaceMode.Auto, "off" => DeinterlaceMode.Off, _ => DeinterlaceMode.On }
                        : DeinterlaceMode.On,
                };
                break;
            case "--crop":
                options = options with { Crop = (NextInt(), NextInt(), NextInt(), NextInt()) };
                break;
            case "--split-video":
                splitDir = Next();
                break;
            case "--image-filename":
                images = images with { FileName = Next() };
                break;
            case "--split-filename":
                split = split with { FileName = Next() };
                break;
            case "-o" or "--output":
                outputDir = Next();
                break;
            case "--load-scenes":
                loadScenes = Next();
                break;
            case "--load-scenes-column":
                loadColumn = Next();
                break;
            case "--split-copy":
                split = split with { Copy = true };
                break;
            case "--split-high-quality":
                split = split with { HighQuality = true };
                break;
            case "--split-crf":
                split = split with { RateFactor = NextInt() };
                break;
            case "--split-preset":
                split = split with { Preset = Next() };
                break;
            case "--split-args":
                split = split with { Args = Next() };
                break;
            case "--split-expand":
                split = split with { Expand = true };
                break;
            case "--loudness":
                loudness = true;
                break;
            case "--loudness-json":
                loudness = loudnessJson = true;
                break;
            case "--loudness-target":
                loudnessTarget = NextDouble();
                loudness = true;
                break;
            case "--loudness-tolerance":
                loudnessTolerance = NextDouble();
                loudness = true;
                break;
            case "--true-peak-max":
                truePeakMax = NextDouble();
                loudness = true;
                break;
            case "--loudness-preset":
                loudnessPreset = QcPreset.Named(Next());
                loudness = true;
                break;
            case "--find-tone":
                findTone = true;
                break;
            case "--probe":
                probe = true;
                break;
            case "--probe-json":
                probeJson = true;
                break;
            case "--waveform":
                waveformPath = Next();
                break;
            case "--waveform-zoom":
                waveform = waveform with { SamplesPerPixel = NextInt() };
                break;
            case "--waveform-pixels-per-second":
                waveform = waveform with { PixelsPerSecond = NextInt() };
                break;
            case "--waveform-bits":
                waveformBits = NextInt() switch
                {
                    8 => FrameReader.WaveformBits.Eight,
                    16 => FrameReader.WaveformBits.Sixteen,
                    _ => throw new ArgumentException("--waveform-bits is 8 or 16"),
                };
                break;
            case "--waveform-split-channels":
                waveform = waveform with { SplitChannels = true };
                break;
            case "--audio-filter":
                audioFilter = Next();
                break;
            case "--audio-out":
                audioOut = Next();
                break;
            case "--trim-tone":
                options = options with { TrimReferenceTone = true };
                break;
            case "--tone-min-duration":
                options = options with { ReferenceTone = options.ReferenceTone with { MinDuration = TimeSpan.FromSeconds(NextDouble()) } };
                break;
            case "--tone-search":
                options = options with { ReferenceTone = options.ReferenceTone with { SearchDuration = TimeSpan.FromSeconds(NextDouble()) } };
                break;
            case "--config":
                i++;
                break; // read above
            case "-h" or "--help":
                Console.WriteLine(Usage);
                return 0;
            case "--version":
                Console.WriteLine(CliVersion());
                return 0;
            default:
                throw new ArgumentException($"Unknown option {args[i]}");
        }
    }

    if (input is null)
        throw new ArgumentException("Missing -i <video>");

    // save-images' count, as scenedetect 0.7.3: --num-images or --image-interval, not both; either on the command line
    // beats the config file's (where only one may be set); --min-images and --max-images only with an interval.
    if (given.Contains("--num-images") && given.Contains("--image-interval"))
        throw new ArgumentException("Only one of --num-images or --image-interval can be set.");
    if (given.Contains("--num-images"))
        images = images with { Interval = null, MinImages = 1, MaxImages = null };
    else if (!given.Contains("--image-interval") && configNumAndInterval)
        throw new ArgumentException("Only one of num-images or interval can be set in the config file.");
    if (images.Interval is null && (minImages is not null || maxImages is not null))
        throw new ArgumentException("--min-images and --max-images can only be used with --image-interval.");
    if (minImages is { } fewest)
        images = images with { MinImages = fewest };
    if (maxImages is { } most)
        images = images with { MaxImages = most == 0 ? null : most };
    if (config is not null)
    {
        // The default detector, and each detector's own section for what the command line didn't set.
        if (detectorList.Count == 0 && config.Get("global", "default-detector") is { } dd)
            detectorList.Add(new DetectorSettings(KindOf(dd.Replace("detect-", ""))));
        for (int k = 0; k < detectorList.Count; k++)
            detectorList[k] = FromConfig(config, detectorList[k]);
        foreach (string key in config.Unsupported())
            Console.Error.WriteLine($"Config: {key} isn't supported by ShotDetector; ignored.");
    }

    // One -d keeps the single-detector shorthand (a -t given before it still applies); several are combined.
    if (detectorList.Count == 1)
        options = options with { Detectors = [detectorList[0] with { Threshold = detectorList[0].Threshold ?? options.Threshold }] };
    else if (detectorList.Count > 1)
        options = options with { Detectors = detectorList };
}
catch (Exception e) when (e is ArgumentException or FormatException)
{
    Console.Error.WriteLine($"{e.Message}\n\n{Usage}");
    return 2;
}

try
{
    if (probe || probeJson)
    {
        if (input == "-")
            throw new ArgumentException("--probe needs a file or URL");
        var info = ShotDetection.Probe(input, options);
        Console.WriteLine(probeJson ? ProbeJson(info) : string.Join(Environment.NewLine, ProbeLines(info)));
        return 0;
    }

    if (loudness)
    {
        if (input == "-")
            throw new ArgumentException("--loudness needs a file or URL");
        try
        {
            FrameReader.FFmpegLibraries.Load(options.FfmpegDirectory);
            using var audio = new FrameReader.AudioReader(input);
            var verdict = new LoudnessVerdict(FrameReader.Loudness.Measure(audio),
                loudnessTarget ?? loudnessPreset.Target,
                loudnessTolerance ?? loudnessPreset.Tolerance,
                truePeakMax ?? loudnessPreset.TruePeakMax);
            Console.WriteLine(loudnessJson ? verdict.Json() : string.Join(Environment.NewLine, verdict.Lines()));
            return verdict.Pass ? 0 : 3;
        }
        catch (FrameReader.FrameReaderException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    if (audioFilter is not null || audioOut is not null)
    {
        if (input == "-")
            throw new ArgumentException("--audio-filter and --audio-out need a file or URL");
        try
        {
            FrameReader.FFmpegLibraries.Load(options.FfmpegDirectory);
            using var audio = new FrameReader.AudioReader(input);
            using var filter = audioFilter is null ? null : new FrameReader.AudioFilter(audio, audioFilter);
            FrameReader.AudioWriter? writer = null;
            try
            {
                while (filter is not null ? filter.TryRead(out var chunk) : audio.TryRead(out chunk))
                {
                    if (filter is { Metadata.Count: > 0 })
                    {
                        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{chunk.Time.TotalSeconds:0.000}")
                            + string.Concat(filter.Metadata.Select(kv => $" {kv.Key}={kv.Value}")));
                    }

                    if (audioOut is null)
                        continue;
                    writer ??= new FrameReader.AudioWriter(audioOut, new FrameReader.AudioWriterOptions { SampleRate = chunk.SampleRate, Channels = chunk.Channels });
                    writer.Write(chunk.Samples);
                }
            }
            finally
            {
                writer?.Dispose(); // finishes the file
            }
        }
        catch (FrameReader.FrameReaderException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }

        return 0;
    }

    if (waveformPath is not null)
    {
        if (input == "-")
            throw new ArgumentException("--waveform needs a file or URL");
        try
        {
            // FrameReader's own reader (ShotDetector doesn't wrap it): the CLI's bundled libraries, or --ffmpeg-dir's.
            FrameReader.FFmpegLibraries.Load(options.FfmpegDirectory);
            using var audio = new FrameReader.AudioReader(input);
            var data = FrameReader.WaveformData.Read(audio, waveform);
            using (var file = File.Create(waveformPath))
                data.Save(file, waveformBits);
            if (!quiet)
            {
                Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{data.Length} points, {data.SamplesPerPixel} samples each at {data.SampleRate} Hz, {data.Channels} channel(s): {waveformPath}"));
            }
        }
        catch (FrameReader.FrameReaderException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }

        return 0;
    }

    if (findTone)
    {
        if (input == "-")
            throw new ArgumentException("--find-tone needs a file");
        foreach (var line in ToneLines(ShotDetection.FindReferenceTone(input, options)))
            Console.WriteLine(line);
        return 0;
    }

    // A live percentage on stderr, only when it's a terminal (not when output is redirected).
    if (!Console.IsErrorRedirected)
    {
        options = options with
        {
            Progress = new SyncProgress<DetectionProgress>(p => Console.Error.Write(
            p.Fraction is { } f ? $"\r{f:P0} ({p.FramesProcessed} frames)  " : $"\r{p.FramesProcessed} frames  ")),
        };
    }

    // Each warning on stderr as soon as it is known (the library reports them on the detection thread), not after
    // detection; a terminal's progress line is cleared first. One Write per warning, so it stays one piece.
    string clearProgress = "\r" + new string(' ', 40) + "\r";
    options = options with
    {
        Warnings = new SyncProgress<string>(w => Console.Error.Write(
            (Console.IsErrorRedirected ? "" : clearProgress) + "Warning: " + w + Environment.NewLine)),
    };

    var result = loadScenes is not null ? ShotDetection.LoadScenes(input, loadScenes, loadColumn!, options)
        : input == "-" ? ShotDetection.Detect(Console.OpenStandardInput(), options)
        : ShotDetection.Detect(input, options);
    if (!Console.IsErrorRedirected)
        Console.Error.Write(clearProgress);
    var video = result.Video;

    // Output paths: $VIDEO_NAME expanded, relative ones under -o.
    string videoName = input == "-" ? "stdin" : Timeline.FileNameOf(input, video.Compatibility);
    string? Out(string? path) => path is null
        ? null
        : Path.Combine(outputDir ?? "", path.Replace("$VIDEO_NAME", videoName).Replace("${VIDEO_NAME}", videoName));
    (csvPath, jsonPath, statsPath, imagesDir, htmlPath, splitDir) = (Out(csvPath), Out(jsonPath), Out(statsPath), Out(imagesDir), Out(htmlPath), Out(splitDir));
    (edlPath, fcpPath, otioPath, qpPath, keyframesPath, shotChangesPath, chaptersPath, metadataPath) = (Out(edlPath), Out(fcpPath), Out(otioPath), Out(qpPath), Out(keyframesPath), Out(shotChangesPath), Out(chaptersPath), Out(metadataPath));
    contactSheetPath = Out(contactSheetPath);
    foreach (var file in new[] { csvPath, jsonPath, statsPath, htmlPath, edlPath, fcpPath, otioPath, qpPath, keyframesPath, shotChangesPath, chaptersPath, metadataPath, contactSheetPath })
    {
        if (file is not null && Path.GetDirectoryName(Path.GetFullPath(file)) is { } dir)
            Directory.CreateDirectory(dir);
    }

    Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"{(input == "-" ? "stdin" : Path.GetFileName(input))}: {video.Width}x{video.Height} @ {video.FrameRate.Value:0.###} fps, "
        + $"{result.FrameCount} frames, processed at {video.ProcessedWidth}x{video.ProcessedHeight}, "
        + $"detector={string.Join('+', (options.Detectors?.Select(d => d.Kind) ?? [options.Detector]).Select(k => k.ToString().ToLowerInvariant()))}, "
        + $"min-scene-len={result.MinSceneLengthFrames} frames, decoded {(video.DecodedInProcess ? "in-process" : "by ffmpeg")}"
        + $"{(video.Chunks > 1 ? " in " + video.Chunks + " chunks" : "")}"));

    if (result.ReferenceTone is { } tone)
    {
        foreach (var line in ToneLines(tone))
            Console.Error.WriteLine(line);
    }

    if (!quiet)
        Console.WriteLine(Shots.Table(result.Shots));
    if (csvPath is not null)
        File.WriteAllText(csvPath, Shots.Csv(result.Shots, result.Video.Compatibility, includeCutList: !skipCuts, result.Cuts));
    if (jsonPath is not null)
        File.WriteAllText(jsonPath, Shots.Json(result.Shots));
    if (statsPath is not null)
        File.WriteAllText(statsPath, result.Stats!.Csv(video.Position));

    // save-html includes thumbnails by default; like scenedetect, it saves them (next to the page) if
    // save-images wasn't asked for.
    if (htmlPath is not null && !htmlNoImages)
        imagesDir ??= Path.GetDirectoryName(Path.GetFullPath(htmlPath));
    IReadOnlyList<string>? saved = null;
    if (imagesDir is not null)
    {
        saved = Export.SaveImages(result, imagesDir, images);
        Console.Error.WriteLine($"Saved {saved.Count} images to {imagesDir}");
    }

    if (contactSheetPath is not null)
    {
        ContactSheet.Write(result, contactSheetPath, images, contactSheetWidth);
        Console.Error.WriteLine($"Wrote {contactSheetPath}");
    }

    if (htmlPath is not null)
    {
        // Image links relative to the page, grouped per shot (SaveImages writes each shot's images in order).
        string pageDir = Path.GetDirectoryName(Path.GetFullPath(htmlPath))!;
        var perShot = htmlNoImages || saved is null
            ? null
            : Export.PerShot([.. saved.Select(f => Path.GetRelativePath(pageDir, f))], images.ImageCounts(result.Shots, result.Video.Reader.Fps));
        File.WriteAllText(htmlPath, Shots.Html(result.Shots, perShot, htmlWidth, htmlHeight, result.Cuts));
        Console.Error.WriteLine($"Wrote {htmlPath}");
    }

    if (edlPath is not null)
        File.WriteAllText(edlPath, Timeline.Edl(result, edlTitle, edlReel!, edlStart));
    if (fcpPath is not null && result.Shots.Count > 0)
        File.WriteAllText(fcpPath, fcpFormat == "fcp7" ? Timeline.Fcp7(result) : Timeline.Fcpx(result));
    if (otioPath is not null)
        File.WriteAllText(otioPath, Timeline.Otio(result, otioName, otioAudio));
    if (qpPath is not null)
        File.WriteAllText(qpPath, Timeline.Qp(result, qpShift));
    if (keyframesPath is not null)
        File.WriteAllText(keyframesPath, Timeline.Keyframes(result));
    if (shotChangesPath is not null)
        File.WriteAllText(shotChangesPath, Timeline.ShotChanges(result));
    if (metadataPath is not null)
        File.WriteAllText(metadataPath, Timeline.Chapters(result, chapterTitle));
    if (chaptersPath is not null)
        File.WriteAllText(chaptersPath, Timeline.YouTubeChapters(result, chapterMinLength));
    if (splitDir is not null)
        Console.Error.WriteLine($"Wrote {Export.SplitVideo(result, splitDir, split).Count} clips to {splitDir}");
    return 0;
}
catch (ArgumentException e)
{
    Console.Error.WriteLine($"{e.Message}\n\n{Usage}");
    return 2;
}
catch (InvalidOperationException e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

static IEnumerable<string> ToneLines(IReadOnlyList<FrameReader.ToneSegment> tone) => tone.Count == 0
    ? ["No reference tone"]
    : tone.Select(t => string.Create(CultureInfo.InvariantCulture,
        $"Reference tone: {t.Start:hh\\:mm\\:ss\\.fff} - {t.End:hh\\:mm\\:ss\\.fff} ({(t.End - t.Start).TotalSeconds:0.00} s) at {t.Level:0.0} dBFS"));

static IEnumerable<string> ProbeLines(VideoInfo v)
{
    var c = CultureInfo.InvariantCulture;
    yield return $"Container  {v.Container}";
    if (v.Duration is { } d)
        yield return string.Create(c, $"Duration   {d:hh\\:mm\\:ss\\.fff}");
    string frames = v.OpenCvFrameCount is { } n ? $", {n} frames" : "", rotated = v.Rotation != 0 ? $", rotated {v.Rotation}" : "";
    yield return string.Create(c, $"Video      {v.Codec} {v.Width}x{v.Height}, {v.FrameRate.Value:0.###} fps ({v.FrameRate.Num}/{v.FrameRate.Den}), {v.PixelFormat}, {v.FieldOrder.ToString().ToLowerInvariant()}{frames}{rotated}");
    if (v.Streams is not { } streams)
        yield break;
    yield return "Streams";
    foreach (var s in streams)
    {
        var parts = new List<string> { $"#{s.Index}", s.Type.ToString().ToLowerInvariant(), s.Codec };
        if (s.Width is { } w && s.Height is { } h)
            parts.Add($"{w}x{h}");
        if (s.SampleRate is { } r)
            parts.Add(string.Create(c, $"{r} Hz"));
        if ((s.ChannelLayout ?? (s.Channels is { } ch ? $"{ch} channels" : null)) is { } layout)
            parts.Add(layout);
        if (s.Language is { } lang)
            parts.Add(lang);
        if (s.Title is { } title)
            parts.Add($"\"{title}\"");
        if (s.BitRate is { } b)
            parts.Add(string.Create(c, $"{b / 1000.0:0} kb/s"));
        if (s.Duration is { } sd)
            parts.Add(string.Create(c, $"{sd:hh\\:mm\\:ss\\.fff}"));
        if (s.IsDefault)
            parts.Add("default");
        if (s.IsForced)
            parts.Add("forced");
        yield return "  " + string.Join(" ", parts);
    }
}

// By hand with Utf8JsonWriter: no reflection, so the Native AOT binaries need nothing generated.
static string ProbeJson(VideoInfo v)
{
    var buffer = new System.IO.MemoryStream();
    using (var j = new System.Text.Json.Utf8JsonWriter(buffer, new() { Indented = true }))
    {
        static void Time(System.Text.Json.Utf8JsonWriter j, string name, TimeSpan? t)
        {
            if (t is { } x)
                j.WriteNumber(name, Math.Round(x.TotalSeconds, 6));
            else
                j.WriteNull(name);
        }

        static void Int(System.Text.Json.Utf8JsonWriter j, string name, long? n)
        {
            if (n is { } x)
                j.WriteNumber(name, x);
            else
                j.WriteNull(name);
        }

        j.WriteStartObject();
        j.WriteString("container", v.Container);
        Time(j, "duration", v.Duration);
        j.WriteStartObject("video");
        j.WriteString("codec", v.Codec);
        j.WriteNumber("width", v.Width);
        j.WriteNumber("height", v.Height);
        j.WriteString("frameRate", $"{v.FrameRate.Num}/{v.FrameRate.Den}");
        Int(j, "frameCount", v.OpenCvFrameCount);
        j.WriteString("pixelFormat", v.PixelFormat);
        j.WriteString("fieldOrder", char.ToLowerInvariant(v.FieldOrder.ToString()[0]) + v.FieldOrder.ToString()[1..]); // progressive, topFirst, ...
        j.WriteNumber("rotation", v.Rotation);
        j.WriteEndObject();
        if (v.HasAudio is { } a)
            j.WriteBoolean("hasAudio", a);
        else
            j.WriteNull("hasAudio");
        j.WriteStartArray("streams");
        foreach (var s in v.Streams ?? [])
        {
            j.WriteStartObject();
            j.WriteNumber("index", s.Index);
            j.WriteString("type", s.Type.ToString().ToLowerInvariant());
            j.WriteString("codec", s.Codec);
            j.WriteString("codecTag", s.CodecTag);
            j.WriteString("language", s.Language);
            j.WriteString("title", s.Title);
            j.WriteBoolean("default", s.IsDefault);
            j.WriteBoolean("forced", s.IsForced);
            Int(j, "bitRate", s.BitRate);
            Time(j, "duration", s.Duration);
            Int(j, "width", s.Width);
            Int(j, "height", s.Height);
            Int(j, "sampleRate", s.SampleRate);
            Int(j, "channels", s.Channels);
            j.WriteString("channelLayout", s.ChannelLayout);
            j.WriteString("sampleFormat", s.SampleFormat);
            j.WriteEndObject();
        }

        j.WriteEndArray();
        j.WriteEndObject();
    }

    return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
}

// The release's version (release.yml's -p:ShotDetectorVersion), without the "+commit" the SDK appends.
static string CliVersion() => typeof(Config).Assembly
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
    ?.InformationalVersion.Split('+')[0] ?? "";

static DetectorKind KindOf(string name) => name switch
{
    "adaptive" => DetectorKind.Adaptive,
    "content" => DetectorKind.Content,
    "threshold" => DetectorKind.Threshold,
    "hist" => DetectorKind.Histogram,
    "hash" => DetectorKind.Hash,
    var d => throw new ArgumentException($"Unknown detector '{d}'"),
};

/// <summary>[detect-*] values for what neither the command line nor the detector's own options set.</summary>
DetectorSettings FromConfig(Config c, DetectorSettings d)
{
    string section = "detect-" + d.Kind switch { DetectorKind.Histogram => "hist", var k => k.ToString().ToLowerInvariant() };
    bool Free(params string[] flags) => !flags.Any(given.Contains);
    return d with
    {
        Threshold = d.Threshold ?? (Free("-t", "--threshold") ? c.Double(section, "threshold") : null),
        MinSceneLength = d.MinSceneLength ?? c.Time(section, "min-scene-len"),
        FilterMode = d.FilterMode ?? (Free("--filter-mode") && c.Get(section, "filter-mode") is { } fm
            ? (fm.Trim().ToLowerInvariant() == "suppress" ? FlashFilterMode.Suppress : FlashFilterMode.Merge)
            : null),
        Weights = Free("-w", "--weights") ? c.Weights(section, "weights") : null,
        LumaOnly = Free("-l", "--luma-only") ? c.Bool(section, "luma-only") : null,
        KernelSize = Free("-k", "--kernel-size") && c.Int(section, "kernel-size") is { } ks && ks > 0 ? ks : null,
        MinContentVal = Free("-c", "--min-content-val") ? c.Double(section, "min-content-val") : null,
        FrameWindow = Free("--frame-window") ? c.Int(section, "frame-window") : null,
        Bins = Free("-b", "--bins") ? c.Int(section, "bins") : null,
        HashSize = Free("--hash-size") ? c.Int(section, "size") : null,
        HashLowpass = Free("--hash-lowpass") ? c.Int(section, "lowpass") : null,

        // The file's fade-bias is a percentage (-100 to 100); before 0.7.4 scenedetect gave it to the detector undivided.
        FadeBias = Free("-f", "--fade-bias") && c.Double(section, "fade-bias") is { } fb
            ? options.Compatibility >= PySceneDetectVersion.V0_7_4 ? fb / 100 : fb
            : null,
        MinOutLength = Free("--min-out-length") ? c.Get(section, "min-out-length") : null,
        AddLastScene = c.Bool(section, "add-last-scene"),
    };
}

/// <summary>[global] and the output sections as defaults (the command line is parsed afterwards).</summary>
void ApplyConfig(Config c)
{
    options = options with
    {
        MinSceneLength = c.Get("global", "min-scene-len") ?? options.MinSceneLength,
        DropShortScenes = c.Bool("global", "drop-short-scenes") ?? options.DropShortScenes,
        MergeLastScene = c.Bool("global", "merge-last-scene") ?? options.MergeLastScene,
        FrameSkip = c.Int("global", "frame-skip") ?? options.FrameSkip,
        Downscale = c.Int("global", "downscale") is { } ds && ds > 0 ? ds : options.Downscale,
        Crop = c.Get("global", "crop") is { } cr && cr.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries) is { Length: 4 } p
            ? (int.Parse(p[0], CultureInfo.InvariantCulture), int.Parse(p[1], CultureInfo.InvariantCulture),
               int.Parse(p[2], CultureInfo.InvariantCulture), int.Parse(p[3], CultureInfo.InvariantCulture))
            : options.Crop,
    };
    outputDir = c.Get("global", "output") ?? outputDir;
    if (c.Get("global", "backend") is { } backend && backend != "opencv")
        Console.Error.WriteLine($"Config: backend {backend}: ShotDetector reproduces the opencv backend.");
    loadColumn = c.Get("load-scenes", "start-col-name") ?? loadColumn;
    skipCuts = c.Bool("list-scenes", "skip-cuts") ?? skipCuts;
    quiet = c.Bool("list-scenes", "quiet") ?? quiet;
    images = images with
    {
        NumImages = c.Int("save-images", "num-images") ?? images.NumImages,
        FrameMargin = c.Int("save-images", "frame-margin") ?? images.FrameMargin,
        Width = c.Int("save-images", "width") is { } w && w > 0 ? w : images.Width,
        Height = c.Int("save-images", "height") is { } h && h > 0 ? h : images.Height,
        Scale = c.Double("save-images", "scale") is { } sc && sc != 1.0 ? sc : images.Scale,
        Format = c.Get("save-images", "format") is { } f ? (f == "jpeg" ? "jpg" : f) : images.Format,
        FileName = c.Get("save-images", "filename") ?? images.FileName,
        Quality = c.Int("save-images", "quality") ?? images.Quality,
        Compression = c.Int("save-images", "compression") ?? images.Compression,
    };

    // An interval (0, the default, is none) brings its min-images and max-images (0: no limit); without one they're ignored.
    configNumAndInterval = c.Time("save-images", "interval") is not null && c.Get("save-images", "num-images") is not null;
    if (c.Time("save-images", "interval") is { } interval)
    {
        images = images with
        {
            Interval = interval,
            MinImages = c.Int("save-images", "min-images") ?? 1,
            MaxImages = c.Int("save-images", "max-images") is { } m && m != 0 ? m : null,
        };
    }

    split = split with
    {
        Copy = c.Bool("split-video", "copy") ?? split.Copy,
        HighQuality = c.Bool("split-video", "high-quality") ?? split.HighQuality,
        RateFactor = c.Int("split-video", "rate-factor") ?? split.RateFactor,
        Preset = c.Get("split-video", "preset") ?? split.Preset,
        Args = c.Get("split-video", "args") ?? split.Args,
        FileName = c.Get("split-video", "filename") ?? split.FileName,
    };
    htmlNoImages = c.Bool("save-html", "no-images") ?? htmlNoImages;
    htmlWidth = c.Int("save-html", "image-width") is { } hw && hw > 0 ? hw : htmlWidth;
    htmlHeight = c.Int("save-html", "image-height") is { } hh && hh > 0 ? hh : htmlHeight;
    edlTitle = c.Get("save-edl", "title") ?? edlTitle;
    edlReel = c.Get("save-edl", "reel") ?? edlReel;
    edlStart = c.Get("save-edl", "start-timecode") ?? edlStart;
    fcpFormat = c.Get("save-fcp", "format") is { } ff ? ff.ToLowerInvariant().Replace("fcpformat.", "") : fcpFormat;
    otioName = c.Get("save-otio", "name") ?? otioName;
    otioAudio = c.Bool("save-otio", "audio") ?? otioAudio;
    chapterTitle = c.Get("save-chapters", "title") ?? chapterTitle;
    qpShift = !(c.Bool("save-qp", "disable-shift") ?? !qpShift);
}

/// <summary>Reports on the calling thread (Progress&lt;T&gt; would post to the thread pool, out of order).</summary>
sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
