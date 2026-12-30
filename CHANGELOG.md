# Changelog

Versions are git tags (`vX.Y.Z`); each one publishes the NuGet packages and a GitHub release. From 1.0,
semantic versioning (README, "Versions"); before it, minor versions could change the public API.
What's merged but not released yet is in changes/shotdetector/ (one file per pull request).
From 2.1.0 on, FrameReader has its own versions and src/FrameReader/CHANGELOG.md; until then its changes are here,
marked "FrameReader:".

## 3.32.0 – 2026-12-30

scenedetect 0.7.4's save-chapters, the one output of it that was missing, and FFmpeg decoder options for
callers who accept inexact decoding. Default results are unchanged.

### New

- `--save-chapters <file>` and `Timeline.Chapters`: scenedetect 0.7.4's `save-chapters`, a chapter per shot in FFmpeg's
  metadata format, byte-identical, to add to the video without re-encoding (`ffmpeg -i video.mp4 -i chapters.txt
  -map_chapters 1 -codec copy out.mp4`). `--chapter-title`, or the config file's `[save-chapters] title`, sets the titles
  (issue #795).
- `DetectionOptions.CodecOptions`: FFmpeg decoder options passed to the video's decoder, in-process and with the
  executable, for callers who accept inexact decoding (`skip_loop_filter` = `all`, `lowres`, `skip_frame`). Results can
  then differ from PySceneDetect's, which `DetectionResult.Warnings` says; a name the decoder doesn't have is an
  `ArgumentException` (issue #810).
- `DecodeThreads` and the README say what a decoder thread costs in memory, and that in a container without a CPU limit
  the default follows the node's CPUs, not the container's request (issue #811). The default is unchanged.

## 3.31.0 – 2026-12-26

The default compatibility mode moves from scenedetect 0.7.2 to 0.7.4: cuts change only with a crop, some exports
change (below), save-images picks each shot's last image a frame earlier, and interlaced video that isn't deinterlaced
is converted as OpenCV 5.1 does, which can move a cut. Also `shotdetect diff`, which compares two cuts of a programme,
save-images by interval, and FFmpeg 8.1.4, which fixes four high-severity CVEs in the tool and the binaries.

### New

- A security policy ([SECURITY.md](https://github.com/bisforboman/shotdetector/blob/main/SECURITY.md)): which versions
  get fixes, how to report a vulnerability privately, and how fast fixes ship (high and critical within 30 days).
  What protects the packages and how to check it: docs/security.md.
- Every package (`ShotDetector`, `ShotDetector.FastYuv`, `ShotDetector.Cli`) carries an SPDX SBOM
  (`_manifest/spdx_2.2/manifest.spdx.json`), also attached to the GitHub release with a signed attestation
  (`gh attestation verify <nupkg> --repo bisforboman/shotdetector --predicate-type https://spdx.dev/Document/v2.2`).
- save-images by interval, scenedetect 0.7.3's `save-images -i/--interval` (its #280): `--image-interval <duration>`
  gives each shot floor(length / duration) + 1 images instead of `--num-images`, at least `--min-images` and at most
  `--max-images` (0: no limit), with scenedetect's file names and frames; `--save-html` and `--contact-sheet` take each
  shot's own. In the library: `ImageOptions.Interval`/`IntervalDuration`, `MinImages`, `MaxImages`; in a config file,
  `[save-images]`'s `interval`, `min-images` and `max-images`.
- scenedetect 0.7.3 (issue #768), which the default mode, 0.7.4, builds on, and a compatibility mode of its own
  (`PySceneDetectVersion.V0_7_3`, `--compat 0.7.3`). Detection is 0.7.2's; the outputs move as scenedetect's did:
  - A run that reads to the end ends its last shot a frame after the last frame's own time (scenedetect #561): on
    variable frame rate video, or where frames start late, the end moves.
  - The scene list CSV's first row is "Timecode List:" also without cuts (0.7.2 left it blank).
  - `--save-edl` (`Timeline.Edl`) counts frames at the nominal rate at 23.976, 29.97 and 59.94 fps (24, 30 or 60 a
    timecode second, as non-drop-frame timecode does), so its timecodes no longer drift 3.6 s an hour;
    `--edl-start-timecode` is read the same way (#593).
  - `--save-otio` (`Timeline.Otio`): each clip's available range is the video's length instead of 1980 frames (#580).
  - `$VIDEO_NAME` of a URL is its path's last segment, without the query or fragment (#197).
- `Shots.Csv(shots, compatibility, ...)`: the scene list CSV as a given scenedetect release writes it;
  `Shots.Csv(shots, ...)` writes the newest's (0.7.3's and 0.7.4's are the same).
- CLI: `--downscale 0` is the automatic factor, as scenedetect 0.7.3's `-d 0`.
- scenedetect 0.7.4 (issue #795), now the default compatibility mode (`PySceneDetectVersion.V0_7_4`, `--compat
  0.7.4`); 0.7.3 stays selectable (`V0_7_3`, `--compat 0.7.3`). Following a new scenedetect release changes default
  results, as README's "Versions" describes (CI checks both modes). Without a crop, detection of progressive
  video is 0.7.3's:
  - With `Crop` (`--crop`), the automatic downscale factor comes from the crop's own size; earlier releases took a
    pixel more each way. The analysed size can change by a pixel, and scores and cuts with it.
  - Interlaced video that isn't deinterlaced (`Deinterlace` off, the default) is converted field by field, as
    opencv-python 5.1.0.95 does: on 4:2:0 (most H.264 and MPEG-2) per-frame stats change, and now and then a cut, and equal
    scenedetect's. The older modes convert whole frames, as before. 4:2:0 of a height that divides by 2 but not by 4 (486
    lines) is still converted whole (README, docs/decisions/2026-12-25-interlaced-field-by-field.md).
  - save-images picks a shot's last image `FrameMargin` frames before its last frame, so with the default margin a
    frame earlier than before, and no image past the shot's last frame (`Export.SaveImages`, contact sheets and the
    HTML page's thumbnails).
  - `Weights` that are negative, not finite or all zero are refused (`ArgumentException`).
  - The config file's `[detect-threshold] fade-bias` is a percentage (-100 to 100), as scenedetect documents it; 0.7.3
    gave the detector the number undivided. `--fade-bias` and `DetectionOptions.FadeBias` stay -1 to 1.
- `PySceneDetectVersion.V0_7_2` and `V0_7_1` are `[Obsolete]`: they still work, but CI no longer checks them against
  those releases, and the next major version removes them (docs/decisions/2026-10-31-retiring-scenedetect-modes.md).
- `shotdetect diff <old> <new>`: what changed between two cuts of the same programme, shot by shot (issue #771). Each
  shot of the old cut is unchanged, moved, trimmed (with the frames trimmed at its head and tail) or removed in the new
  one, and each shot of the new cut not in the old one is added, with frames and timecodes in both cuts: a table on
  standard output, `--json <file>` (or `-`) in the new cut's order, exit code 3 when anything changed. Shots are matched
  by a perceptual hash of each frame's middle, so re-encoding, scaling, a new grade or a logo near an edge don't count
  as changes; a cut the detector sees in only one of the cuts gives a row for a run of shots (`lastShot`), and a
  row's frames in the new cut can start or end inside a shot (a cut found elsewhere, old shots joined across a move).
  ShotDetector's own, not in scenedetect (README, docs/decisions/2026-11-09-shotdetect-diff.md); `tools/recut.py`
  measures it on re-cuts with known edits.
- `IYuvInterlacedConverter`, which FastYuv's `SwscaleYuv420` implements: field by field conversion for
  `Yuv420Converter`. With another converter that lacks it, an interlaced file is converted by FFmpeg, and frames from the
  caller flagged `YuvFrame.Interlaced` are refused in the 0.7.4 mode unless they are deinterlaced.
- `ShotDetection.ToneStart(YuvVideo, DetectionOptions?)`: the frame a frame-source run with `TrimReferenceTone` starts
  at, after the leading tone in `YuvVideo.ReferenceTone`, with no frame read. A run stopped before it has no frames of
  its own, which `Merge` refuses as `Detect` does, so a host that stops runs (a Stop button, workers that stop) can
  hold the stop until that frame. Before this, hosts had to estimate it.

### Faster

- `Detect(Stream)`, `DetectAsync(Stream)` and `DetectStreamAsync(Stream)` read an mp4 with its headers last (no
  faststart) in place when the stream can seek (a `FileStream`, a `MemoryStream`, a seekable blob stream) and FFmpeg's
  libraries decode it: no temporary copy of the video, and the first shots come without waiting for one, with the same
  results. A stream that can't seek, and the ffmpeg executable, still need the copy (#799).

### Fixed

- FFmpeg 8.1.4 (FrameReader 2.29.0) in the tool, the binaries and FrameReader's Native packages, which fixes four
  high-severity vulnerabilities in decoding untrusted media: CVE-2026-125241 (FLIC), CVE-2026-125239 (HEVC with hardware
  decoding, on Windows), CVE-2026-107696 (RTSP redirects) and CVE-2026-135709 (Ogg, memory exhaustion). dav1d is 1.5.5 and
  OpenSSL 3.5.10 with it. An app that references a FrameReader.Native package itself should move it to 2.29.0.
- `shotdetect qc`: in a file whose video starts after its audio (a Matroska file with an offset, a fragmented MP4 with
  B-frames), the colour bars and the worst broadcast-range frame were timed from the video's first frame, while the
  tone, black and freeze spans count from the file's start, so the bars and the tone could miss each other. Black and
  freeze were also judged against a head and tail that much too early, so a span mid-programme could be listed as tail
  and pass. Every time now counts from the file's start, and the head and tail are the video's own.
- `Export.SaveImages` (`--save-images`, `--save-html`'s thumbnails, `--contact-sheet`) through the ffmpeg executable
  failed when more than about 100 frames were wanted (34 shots at the default 3 images): ffmpeg couldn't parse the
  frame selection. It is now a balanced expression of any length.
- The config file's `[save-images]` `quality` and `compression` were applied but reported as unsupported.
- `SplitOptions.Args` (`--split-args`): spaces at the ends or doubled no longer give ffmpeg an empty argument, which
  failed the split; blank means no encoding arguments, as in scenedetect 0.7.4.
- save-images' `$TIMECODE` in a file name template is the nearest frame's, as scenedetect's, in every compatibility
  mode; it was the picked time's own, up to half a frame off. The frames and the other variables were right.
- save-images through the ffmpeg executable could fail ("Invalid pts") on variable frame rate video when it picked
  neighbouring frames (a short `--image-interval`, or `--frame-margin 0`).
- `DetectionOptions.StartTime` (`-s`) lands where scenedetect's does on a video whose first frame is past FFmpeg's
  probe (one that starts about 5 s or more after the audio): FFmpeg then gives the video the file's start, and
  OpenCV's seek counts frames from the first frame while its frame times count from that start. ShotDetector started
  that much earlier. `TrimReferenceTone` moves its start with the seek.

## 3.30.0 – 2026-11-05

Frame-source ranges take the reference-tone trim, now on the video's timeline, and black and freeze spans are timed
as ffmpeg prints them.

### New

- Frame-source ranges take `DetectionOptions.TrimReferenceTone` with the caller's tone (`YuvVideo.ReferenceTone`):
  `ScoreRange`, `ScoreRangeAsync`, `Merge`, `FirstRangeToScoreAgain` and `RangeFrames` with the earlier ranges. The merge
  equals `Detect` with the same tone for any split (shots, cuts, scene list, the trimmed range's stats, black and freeze
  spans, `DetectionResult.ReferenceTone`), and a stopped run's merge equals `Detect` on frames that end there. Ranges
  scored without the option, or with another tone, don't merge with it (their fingerprints differ).

### Faster

- Sequential runs give frame-threaded decoders (h264, HEVC, VP9, ProRes) up to 1920 x 1080 twice the CPUs as decoder
  threads (at most 16), as chunked runs already did: OpenCV's count left the cores waiting on frames in flight. Clean
  video decodes the same; set `DetectionOptions.DecodeThreads` (`--threads`) for another count.

### Fixed

- The warning that the ffmpeg executable fetches an HLS playlist's https segments, keys and variants without checking
  their certificates is now given only for an ffmpeg older than FFmpeg 9. FFmpeg 9 checks every https connection by
  default, so the warning was wrong there.
- MOV/MP4 files with a clean aperture (a `clap` box, as iPhones write) decoded through the ffmpeg executable were
  cropped to it (FFmpeg 7.1 and newer crop by default), so stats differed from scenedetect, which reads the whole frame
  as in-process decoding already did. The executable is now told `-apply_cropping codec` for detection and save-images.
- `DetectionResult.BlackSpans` and `FreezeSpans` time their spans from the file's start, as `ffmpeg -vf blackdetect`
  and `freezedetect` print them (ffmpeg subtracts the input's start time, the earliest stream's), not from the video
  stream's: in a file whose audio starts before the video (a fragmented MP4 with B-frames and no edit list, video two
  frames late) every time was that much early. Through the executable, in-process and for ranges; frames from the
  caller take the file's start from the new `YuvVideo.FileStartPts` (FrameReader: `-decoder.StartOffset`), without it
  the video stream's as before. `shotdetect qc`'s black and freeze spans move with them.
- `DetectionOptions.TrimReferenceTone` (`--trim-tone`) starts and ends on the video's timeline: the tone is timed from
  the file's start, as FrameReader reads the audio, so in a file whose audio starts before its video (a fragmented MP4
  with B-frames, a Matroska file with an offset) the trim started that much after the tone's end, a frame or more cut.
  Frames from the caller: the tone counts from `YuvVideo.FileStartPts` when it is set, as before without it.

## 3.29.0 – 2026-11-03

A frame-source run that stops early ends where the file path does, and freeze spans through ffmpeg older than 8.

### Fixed

- `DetectionOptions.FreezeDetect` through an ffmpeg executable older than FFmpeg 8 (6.1, for one) gave an empty
  `FreezeSpans`, without an error: those versions log freezedetect's lines as `[freezedetect @`, which weren't read
  (issue #708).
- Frames from the caller (`Detect(YuvVideo, frames)`) that stop before the video ends: the last shot ended at the
  frames read over the average rate (4.740 s for 75 frames of a 1250/79 fps variable-rate video), not where
  `Detect(path)` stopped at the same frame by its end time ends it (the last frame's time plus a frame at the average
  rate, 3.5832 s); at a constant rate off its time base's grid (29.97 fps in 1/1000, 24 fps) they differed in the last
  digits. Frames ending before `YuvVideo.FrameTimestamps`' last entry now end there, as scenedetect ends a stopped run;
  give the timestamps to stop a run early (without them a stop looks like the video's end). Runs read to the last
  entry are unchanged.

## 3.28.0 – 2026-11-03

Edited cut lists at a run's own frame times, black and freeze spans for ranges, and the same deinterlaced picture on every run above 8 bits.

### New

- Ranges take `DetectionOptions.BlackDetect` and `FreezeDetect`: `ScoreRange`/`ScoreRangeAsync` keep each frame's
  blackdetect judgement and freezedetect comparison in `RangeScores`, and `Merge` gives `BlackSpans` and `FreezeSpans`
  equal to `Detect`'s on the whole video, however it is split. A range that starts inside a still picture is scored
  again given the ranges before it: `ShotDetection.FirstRangeToScoreAgain(video, ranges, options)` names it, and the new
  `ShotDetection.RangeFrames(video, earlier, options, firstFrame, endFrame)` gives its frames, from the still's first
  frame. A resumed run's range uses the same overload. `RangeScores.ToBytes` writes format version 2 with either
  option, and version 1, as before, without them; both are read.
- `ShotDetection.LoadScenes(DetectionResult, cutFrames, options)`: an edited cut list at a detection's own frame times
  and length, for exporting after correcting cuts. The cuts are frames (0-based, as decoded; a run's own are
  `DetectionResult.CutFrames`, a position's frame `DetectionResult.FrameOf`); each cut is where the run had that frame,
  and the last shot ends where the run's did. Unlike scenedetect's load-scenes (`LoadScenes` of a scene list, which
  stays scenedetect's), fixing one cut on a variable frame rate, after an edit list that ends early or on fragmented MP4
  moves no other, and a run's own cuts given back give exactly its shots, scene list and exports. MinSceneLength,
  DropShortScenes and MergeLastScene apply; the time range is the run's. Nothing is decoded.

### Fixed

- Deinterlacing 9 to 16-bit video (10-bit AVC-Intra, ProRes) without ShotDetector.FastYuv gives the same stats and
  cuts on every run, through the ffmpeg executable and in-process: yadif runs on one thread there
  (`-vf yadif=threads=1`), as FFmpeg 8.1's x86 yadif varies from run to run with several. The frames equal FFmpeg's C
  code and FastYuv's `Yadif`. For scenedetect's lossless copy of such a file, use `ffmpeg -vf yadif=threads=1`.

## 3.27.0 – 2026-11-02

The hash detector gives the same bits on WebAssembly and Alpine as on x64, and shotdetect qc --html writes the report as one page.

### New

- `shotdetect qc --html <file>`: the report as one self-contained page, the checks table and a timeline of black,
  freeze, bars and tone spans (judged ones in red), each frame's broadcast-range share against its limit, and the
  audio's waveform (issue #636).

### Fixed

- Hash detector (`detect-hash`): the same bits on WebAssembly and on Alpine (musl) as on x64 Linux. On near-flat
  frames (dark or faded ones) the DCT is rounding noise around its median, and `Math.Cos`, whose last bit differs on
  browser-wasm and with musl, decided some bits: the stats' `hash_dist` differed by 2/64 on a few frames of a film.
  The default sizes' cosine tables are now built in, so x64 Linux results are unchanged.

## 3.26.0 – 2026-11-01

Black and freeze spans on the detection pass, shotdetect qc (loudness presets, broadcast range, bars and tone, black, freeze), and RangeScores.EndFrame.

### New

- Black spans on the detection pass, as ffmpeg's blackdetect gives them, without a second decode:
  `DetectionOptions.BlackDetect = new BlackDetectOptions()` (blackdetect's `d`, `pic_th` and `pix_th` as `MinDuration`,
  `PictureThreshold` and `PixelThreshold`, its defaults) gives `DetectionResult.BlackSpans`. Each `BlackSpan` has its
  first frame, black_end's frame and blackdetect's black_start and black_end in seconds, and prints as its log line.
  Equal to `ffmpeg -vf blackdetect`'s on the executable and in-process paths, in parallel chunks, on a Stream and on
  frames from the caller (`YuvVideo`); the frames as detection reads them (whole, every frame, deinterlaced when
  deinterlacing, within the time range). Not for ranges yet (docs/decisions/2026-11-01-black-spans.md).
- Still pictures on the detection pass, as ffmpeg's freezedetect gives them: `DetectionOptions.FreezeDetect = new
  FreezeDetectOptions()` (freezedetect's `n` and `d` as `Noise` and `MinDuration`, its defaults) gives
  `DetectionResult.FreezeSpans`. Each `FreezeSpan` has the still's first frame and freeze_start, and the first frame that
  differs, freeze_end and freeze_duration (null for a still running to the end, as freezedetect prints no freeze_end).
  Equal to `ffmpeg -vf freezedetect`'s on the executable and in-process paths, on a Stream and on frames from the caller;
  with it the video is read in one pass (docs/decisions/2026-11-01-freeze-spans.md).
- `shotdetect qc -i <file>`: a file's delivery checks in one report (a table on standard output, `--json`), exit code 3
  when any check is out of range: loudness, with presets (`--preset ebu-r128`, the default, `atsc-a85`,
  `streaming-14`, `streaming-16`), broadcast range, bars and tone, black and freeze, below (issue #636).
  `--loudness` stays as its loudness check alone and takes the presets with `--loudness-preset`.
- `shotdetect qc` checks broadcast range (signalstats' BRNG in every frame but colour bars at most `--brng-max`
  percent, 1 by default, with the worst frame and the file's YMIN and YMAX, equal to ffmpeg's signalstats) and reports
  colour bars and line-up tone, failing a file without both in its first minute with `--require-bars-tone`
  (issue #636).
- `shotdetect qc` checks black: ffmpeg's blackdetect spans of `--black-min` seconds (2) from the detection pass, a span
  failing only mid-programme, more than `--edge` seconds (10) from the start and the end (issue #636).
- `shotdetect qc` checks freeze: ffmpeg's freezedetect still pictures of `--freeze-min` seconds (2) from the detection
  pass, failing only mid-programme and not inside black spans or colour bars (issue #636).
- Ranges: `RangeScores.EndFrame` is one past the last frame whose scores are final: `FirstFrame + FrameCount`, or one
  less when the range was deinterlaced, whose last frame isn't final. The next range, or a run resumed from a stopped
  one, starts at `EndFrame - 1` at the latest, so a host no longer works that out from `RangeFrames`' margins. Merge's
  and ScoreRange's refusals of a range that starts too late now name the frame to start at
  (docs/decisions/2026-11-01-range-scores-end-frame.md).

## 3.25.0 – 2026-11-01

Contact sheets, and frames from the caller with reference-tone trimming, deinterlaced ranges, LoadScenes and odd heights.

### New

- `shotdetect --contact-sheet <file.png|file.pdf>`: a contact sheet, a row per shot with its number, start timecode and
  length, then the frames `--save-images` picks, `--contact-sheet-width` pixels wide (320 by default); the PDF has A4
  pages for long films (issue #649).
- Ranges: `ScoreRange`, `ScoreRangeAsync` and `Merge` take deinterlacing (`Deinterlace` On, or Auto on an interlaced
  field order, with FastYuv's `Yadif`). Before, they refused it. A range is given one more frame on each side for yadif:
  from `firstFrame - 2` to two frames past its end. The merge, and a run resumed from earlier ranges' scores, give the
  sequential deinterlaced result byte for byte, shots told as they come too (issue #628,
  docs/decisions/2026-10-31-deinterlaced-ranges.md).
- Ranges: `ShotDetection.RangeFrames(video, options, firstFrame, endFrame)` gives the frames to give `ScoreRange` for
  a range, one frame on each side or two when deinterlacing, so a host no longer encodes those margins
  (docs/decisions/2026-10-31-range-frames.md).
- `ShotDetection.LoadScenes(YuvVideo, TextReader, column, options)`: load-scenes for frames from the caller, with the
  video's properties from `YuvVideo` and the scene list as text (a `StringReader` over a list edited in a browser), so
  a frame-source host can export again from an edited cut list. It gives `LoadScenes(path)`'s shots, cuts, positions
  and exports byte for byte, and needs no converter (issue #647, docs/decisions/2026-10-31-load-scenes-frame-source.md).
- FastYuv converts 8-bit yuv420p and yuv422p (and yuvj) video of an odd decoded height too, at even widths: swscale
  scales those (its unscaled converter needs an even height), and FastYuv now reproduces that path as x86 runs it
  (`IYuvOddHeightConverter`, which `SwscaleYuv420` implements). So the file path with FastYuv gives x86's results for
  them on ARM too, and frame sources (`Detect(YuvVideo, ...)`) take odd heights, with the chroma sited by
  `YuvVideo.ChromaLocation`, where they were refused ("height must be even"). yuv444p, gray and odd sizes in both
  directions stay refused on frame sources (issue #630, docs/decisions/2026-10-31-frame-source-odd-heights.md).
- Frame sources: `TrimReferenceTone` on `Detect(YuvVideo, ...)` and `DetectAsync`, with the tone the host found in the
  audio it decoded given as `YuvVideo.ReferenceTone` (FrameReader's `ReferenceToneFinder` finds it without FFmpeg): the
  file path's trim and result, byte for byte, and the segments back in `DetectionResult.ReferenceTone`. Without them
  it is refused as before, and ranges (`ScoreRange`, `Merge`) refuse it, as they refuse a time range (issue #629,
  docs/decisions/2026-10-31-frame-source-tone.md).

## 3.24.0 – 2026-10-31

Loudness checks, YouTube chapters and Subtitle Edit shot changes, and frame sources in more formats.

### New

- Frame sources: `YuvFrame.ColorSpace` and `FullRange` give a frame's own colour tags (null, the default, means the
  video's). Each frame is converted with its own, as `Detect(path)` in-process and OpenCV convert them, so a spliced
  stream whose colour matrix or range changes midway gives the file's stats byte for byte. Before, every frame was
  converted with `YuvVideo`'s tags. A frame whose colours FastYuv doesn't take is refused with `InvalidInput`
  (issue #626).
- Frame sources: 10-bit 4:2:0 (`yuv420p10le`: HEVC Main 10, 10-bit H.264) and 8-bit 4:2:2 (`yuv422p`, `yuvj422p`)
  frames, through FastYuv's converters, with the same results as `Detect(path)`, deinterlaced too. Before, these
  formats were refused. 10-bit samples come in the same `YuvFrame` byte planes (16-bit little-endian, strides in
  bytes). Their chroma is interpolated from `YuvVideo.ChromaLocation`, or from a frame's own
  `YuvFrame.ChromaLocation`, as the file path follows each frame's siting (issue #627,
  docs/decisions/2026-10-31-frame-source-formats.md).
- Frame sources: `YuvFrame.Width` and `Height` say a frame's size (0, the default: the video's). A frame of another size
  than `YuvVideo`'s (a stream whose resolution changes midway) is refused with `ShotDetectionException`
  (`InvalidInput`) by `Detect`, `DetectAsync` and `ScoreRange`, where it used to be read at the video's size and give
  other results without a word (`Detect(path)` scales it to the stream's size, which the frame source can't yet;
  issue #625, docs/decisions/2026-10-31-frame-source-size-change.md).
- `shotdetect --loudness`: integrated loudness, loudness range, true and sample peak (EBU R128 / ITU-R BS.1770, FFmpeg's
  own `ebur128`), judged against `--loudness-target` (-23 LUFS), `--loudness-tolerance` (0.5 LU) and `--true-peak-max`
  (-1 dBTP), exit code 3 when out of range; `--loudness-json` for pipelines (issue #636).
- `shotdetect --save-shotchanges <file>` and `Timeline.ShotChanges`: the cuts for Subtitle Edit, each cut's time in
  seconds a line, the format of SE's `.shotchanges` files, which its Import shot changes reads as seconds (issue #633).
- `shotdetect --save-youtube-chapters <file>` and `Timeline.YouTubeChapters`: chapters for a YouTube video's
  description, a line each (`0:00 Chapter 1`), meeting YouTube's rules (first at 0:00, at least three, each at least
  10 s): shots merge until a chapter has run `--chapter-min-length` seconds (10 by default), each cut's time rounded up
  to the second (issue #648). `Timeline.ChapterStarts` gives the same chapter points with any minimum length, for
  other players' chapters.

### Fixed

- The ffmpeg executable before FFmpeg 7.1 (Ubuntu 24.04's 6.1, for one) failed on every video whose stream names its
  chroma location ("Error applying option 'in_chroma_loc' to filter 'scale'"), though the docs said any version works.
  8-bit 4:2:0 video now reads with it, with the same results; other formats (10-bit, 4:2:2, ...) stop with a
  message asking for FFmpeg 7.1 or newer (`ShotDetectionError.FfmpegNotFound`). FFmpeg 7.1 and newer are unchanged.

## 3.23.0 – 2026-10-31

Frames from the caller as a file's: display rotation, variable frame rate and deinterlacing.

### New

- Frames from the caller (`ShotDetection.Detect(YuvVideo, IEnumerable<YuvFrame>, ...)`, `DetectAsync`) can be
  deinterlaced: `Deinterlace = On` or `Auto` with `Yadif` (ShotDetector.FastYuv's) gives a file's deinterlaced result.
  `YuvVideo.FieldOrder` is the stream's field order (ffprobe's `field_order`), which `Auto` goes by and
  `DetectedVideo.FieldOrder` reports; `YuvFrame.Interlaced` and `YuvFrame.TopFieldFirst` are each frame's flags
  (ffprobe's `interlaced_frame` and `top_field_first`), which set yadif's parity. Without `Yadif` it is an
  `ArgumentException` when it would deinterlace; `Auto` on a progressive or unknown field order runs as before. Ranges
  (`ScoreRange`, `Merge`) refuse deinterlacing (issue #614).
- Frames from the caller (`ShotDetection.Detect(YuvVideo, IEnumerable<YuvFrame>, ...)`, `DetectAsync`, `ScoreRange`,
  `Merge`) take a display rotation: `YuvVideo.Rotation` (degrees counterclockwise, any quarter turn, as
  `DetectedVideo.Rotation` reports a file's). The frames stay as decoded and are turned upright after converting, as a
  rotated file's, so a phone's MP4 gives `Detect(path)`'s result, size and `Rotation` (issue #608).
- Frames from the caller at a variable frame rate: with every frame's timestamp given up front (`YuvVideo.FrameTimestamps`,
  a file's packets' pts in presentation order), `ShotDetection.Detect(YuvVideo, IEnumerable<YuvFrame>, ...)`,
  `DetectAsync`, `ScoreRange` and `Merge` take frames at any rate, as `Detect(path)` takes a variable-rate file, in
  place of the constant-rate check: each frame must be at its entry (a range's too, which identifies its frames),
  `StartTime` finds its frame from them as the file path does, and a frame the decoder dropped is taken as a file's run
  takes it. Without them, the constant rate is still required (issue #609).

## 3.22.0 – 2026-10-30

Frame-source detection without FFmpeg's code, and live shots from ranges.

### New

- `ShotDetection.ScoreRange` and `ScoreRangeAsync` from frame 0 tell `DetectionOptions.OnShot` each shot as `Detect` would, as its cut is confirmed: the shots `Merge` gives for that range alone, the last ending where its frames stop. New overloads taking the earlier ranges' `RangeScores` continue a stopped run and tell the rest of the whole video's shots as they are known, without telling the confirmed ones again; they check the earlier ranges and the frames they share as `Merge` does. A range given `OnShot` used to tell nothing: with the same options in `Merge` too, its shots are now told twice, so leave `OnShot` out of one (issue #598).

### Fixed

- Frame-source detection (`Detect` and `DetectAsync` on `YuvFrame`s, `ScoreRange`, `ScoreRangeAsync`, `Merge`) no longer reaches FFmpeg's code, so a trimmed app on it alone, such as a browser WebAssembly page, ships without FFmpeg.AutoGen and the FFmpeg paths' code: benchmarks/wasm's AOT bundle is 28% smaller (10.4 MB, from 14.4), 23% gzipped. CI checks it (issue #597).

## 3.21.0 – 2026-10-30

MPEG-PS through the executable without waiting for the timestamp pass; the threshold defaults documented right.

### Faster

- MPEG-PS (VOB, .mpg: packets without timestamps) through the ffmpeg executable: the decoding pass for each frame's
  timestamp now runs alongside detection instead of before it, so where a core is free a detection no longer waits for
  it (the same CPU time). Results are unchanged: each frame takes its label from the pass's timestamps as they arrive,
  as in-process frames have since 3.19.0.

### Fixed

- `DetectionOptions.Threshold`'s documentation and the CLI's `--threshold` help gave scenedetect 0.7.1's histogram and
  hash defaults (0.05, 0.395); the defaults used, for 0.7.2, are 0.20 and 0.35, as they now say, with 0.7.1's alongside
  (issue #591).

## 3.20.1 – 2026-10-29

A stream whose timestamps start over gives the same shots through both decoders.

### Fixed

- A Stream whose timestamps start over (two MPEG-TS encodes joined), read through the ffmpeg executable, now gives the
  shots in-process decoding and scenedetect give (OpenCV reading the same bytes from a pipe): the executable runs streamed
  input with `-copyts`, so ffmpeg no longer makes such timestamps continue (cuts 50, 100, 125, 175 where scenedetect
  finds 50, 75, 100).

## 3.20.0 – 2026-10-28

save-images without the ffmpeg executable, and exact labels on damaged and joined files.

### New

- `--save-images` (`Export.SaveImages`, and `--save-html`'s thumbnails) encodes in-process when the video was decoded
  there, through FrameReader's `ImageEncoder`: no ffmpeg executable needed, and byte for byte the files the ffmpeg
  executable of the same FFmpeg build writes (the executable writes them otherwise, as before).

### Fixed

- Damaged files, in-process: a frame whose pts goes back after damage is labelled by its own pts, as OpenCV does,
  instead of the best-effort timestamp (the packets' dts from there on), which repeated a frame's time and moved every
  later frame number and cut a frame late until the next gap. Through the ffmpeg executable it can't be (ffmpeg gives
  each frame the best effort); README's damaged-video section says so.
- `--save-images --image-format webp` with more than one image failed with a FileNotFoundException: ffmpeg picked
  `libwebp_anim` for .webp (its default where built), which wrote one animation of every frame to the first file. The
  executable path now names `libwebp`, so each image is its own still WebP.
- `DetectionOptions.OnShot` and `DetectStreamAsync` on a file whose timestamps start over (two encodes joined): they told
  shots as cuts arrived, and the later encode's cuts, sorted into the result, split shots already told, so a listener's
  list differed from `DetectionResult.Shots`. Such a file shows it before the first frame (its packets), so its shots are
  now all told at the end, exactly the result's; MPEG-PS decoded in-process too, as its timestamps arrive with the frames.
  A Stream decoded in-process still can't know it ahead (OnShot's documentation says so).

## 3.19.0 – 2026-10-28

MPEG-PS files skip a decoding pass, and mp4/mov files are read once.

### Faster

- In-process, an MP4/MOV file's probe no longer reads the whole file for the packets' timestamps before detection
  (FrameReader's packet scan reads only the sample tables): one read of the file instead of two, which matters on slow
  network shares. Results are unchanged.
- MPEG-PS files (`.mpg`, `.vob`: packets without a pts) decoded in-process no longer take a whole decoding pass for the
  frames' timestamps before detection: each frame's timestamp comes with the frame. Results are unchanged. Meanwhile
  `DetectionProgress.ExpectedFrames` counts against the stream's frame count, else its duration × frame rate, instead of
  the decoded frames. A start time, deinterlacing and the ffmpeg executable still take the pass first.

## 3.18.0 – 2026-10-27

The ffmpeg-executable path runs in chunks and follows colour tags that change midway.

### Faster

- Long files decoded by the ffmpeg executable (`--decoder process`, or wherever FFmpeg's libraries can't load) are now detected in chunks too, one ffmpeg process per chunk, under the same rules as in-process decoding: by default from 4 CPUs on, `--sequential` for one pass, `--parallel` says why it couldn't. Results stay byte for byte the sequential run's; a chunk that can't reproduce them makes the run read sequentially, as in-process.

### Fixed

- ShotDetector.FastYuv through the ffmpeg executable (`--decoder process --fast-yuv`, or a converter passed with the executable decoding): a video whose colour matrix, range or (10-bit) chroma siting changes midway is now converted with each frame's own tags, as OpenCV does and as in-process decoding already did, not the first frame's for the whole video, so its per-frame stats match scenedetect's after the change too.
- Decoding with the ffmpeg executable (`--decoder process`, or wherever FFmpeg's libraries can't load): a file whose chroma siting changes midway (10-bit and other formats whose conversion interpolates chroma, such as two encodes joined) is now converted with each frame's own siting, as OpenCV does, not the first frame's for the whole video: the file is read again from each change with the new siting. A stream can't be read again; it keeps the first frame's siting and the result now says so in its warnings.
- `ShotDetection.Probe` and `ProbeAsync`'s cancellation token now also stops reading the list of streams (`VideoInfo.Streams`, `HasAudio`) from a URL that stalls: that second read used to ignore it, in-process and through ffprobe.

## 3.17.0 – 2026-10-27

Faster executable path, stats CSV to a writer row by row, and cancellation that stops at once.

### New

- `Stats.WriteCsv(TextWriter, position)` writes the stats CSV to a writer row by row, the same text as `Stats.Csv`, without holding the whole file (issue #519).

### Faster

- The ffmpeg-executable path (`--decoder process`, and the library without FFmpeg's shared libraries): on HD video whose frames are sampled for the resize, ffmpeg now decodes the two pixel maps once and repeats them, instead of re-reading and re-decoding them for every frame. Results are unchanged.

### Fixed

- Cancelling a detection of a file whose packets lack timestamps (MPEG-PS) now stops it at once: in-process, it used to decode the whole file first to read each frame's time (issue #523).

## 3.16.1 – 2026-10-25

Stats take much less memory per frame.

### Faster

- Collecting stats (`CollectStats`, `--stats`) keeps much less memory per frame, and writing the stats CSV allocates less and takes less time; the stats and their CSV are the same as before.

## 3.16.0 – 2026-10-25

Detection split into ranges for several workers, merged to the exact result; faster FastYuv conversion with SIMD on x64, ARM64 and WebAssembly.

### New

- `ShotDetection.ScoreRange` (and `ScoreRangeAsync`) and `ShotDetection.Merge`: score a long video's frames in ranges, each on its own runtime (browser Web Workers, no shared memory), carry each range's `RangeScores` between them as bytes (`ToBytes`, `FromBytes`), and merge them into exactly the result `Detect` gives for the whole video; ranges that don't fit together, or whose overlap frames differ from the next range's, are refused.

### Faster

- ShotDetector.FastYuv: 10-bit (yuv420p10le) video converts to BGR faster on every platform, with SIMD (`Vector128`: x64, ARM64 and WebAssembly) for the pixels, the vertical chroma filter and, where the samples read are next to each other, the horizontal one. The bytes are the same as before.
- ShotDetector.FastYuv: 8-bit yuv420p and yuv422p rows convert to BGR faster, with SIMD where the columns read are close together (`Vector128`: x64, ARM64 and WebAssembly) and without range checks elsewhere. The bytes are the same as before.

## 3.15.0 – 2026-10-24

Shots as they're found and cancellable detection on frames from another decoder; in-process FastYuv follows each frame's colour tags.

### New

- `ShotDetection.DetectAsync(YuvVideo, IAsyncEnumerable<YuvFrame>, ...)`: detection on frames from an asynchronous source, run on the caller's own awaits (no other thread), so a single-threaded host such as browser WebAssembly stays responsive and can cancel between frames; the result is the synchronous `Detect`'s for the same frames (issue #492).
- `DetectionOptions.OnShot` is told each shot as soon as it is known, on the thread that runs the detection, by every `Detect` overload (a file, a Stream, your own frames): with one detector while the video is still being read, with several at the end.

### Fixed

- A video's duration is exact to the tick: it was cut to the tick below (4.56 s was 4.5599999 s), so `shotdetect probe` printed 00:00:04.559.
- ShotDetector.FastYuv, decoding in-process: a video whose colour matrix, range or (10-bit) chroma siting changes midway is now converted with each frame's own tags, as OpenCV does, not the first frame's for the whole video, so its per-frame stats match scenedetect's after the change too.

## 3.14.0 – 2026-10-24

Shot detection on frames from another decoder, without FFmpeg

### New

- `ShotDetection.Detect(YuvVideo, IEnumerable<YuvFrame>, options)`: shot detection on frames another decoder decoded,
  without FFmpeg (nothing on this path loads FFmpeg's libraries or starts ffmpeg, so it can run in the browser with a
  managed decoder). It takes 8-bit 4:2:0 planes with their strides and pts, and the video's properties as FFmpeg reports
  them, and gives the file's result byte for byte with the same converter, which is required: `Yuv420Converter = new
  SwscaleYuv420()` from ShotDetector.FastYuv. Constant frame rate (checked), one size, no rotation; the time range,
  crop, downscale, frame skip and stats apply, deinterlacing and `FfmpegResize` don't.

### Faster

- Detection no longer decodes the video's first frame an extra time, before it starts, where nothing uses that frame's
  chroma location and colour tags: in-process without FastYuv, which converts each frame with its own tags. They are
  read only when the ffmpeg executable path (10-bit and other formats whose conversion interpolates the chroma) or
  FastYuv's converter first needs them. That was about 0.14 s per detection on 4K 10-bit video, and for an http(s) URL
  decoded in-process a second connection that waited for the first frame. Same results.

## 3.13.1 – 2026-10-23

With the ffmpeg executable, deinterlaced reads from a start time match a full read.

### Fixed

- With `--decoder process` and deinterlacing (`--deinterlace`), a time range's first frame now matches a full read's: a seek that landed on the wanted frame itself (a keyframe in an MPEG-TS) left the deinterlacer without the frame before it, so that frame had other pixels. Such a seek now reads again from further back, as in-process.

## 3.13.0 – 2026-10-22

Parallel detection of joined MPEG-TS no longer falls back, and HD video read sequentially converts on a second thread.

### Faster

- Sequential in-process detection of HD video (at least 1280 x 720's pixels; a file read without chunks, a stream or a URL) converts the decoded frames on a second thread, apart from decoding: 1.1-1.2x as fast in the measured cases (1080i and 1080p, 4 CPUs), with the same results and the same CPU time, for a little more memory. Parallel runs and smaller video are unchanged.

### Fixed

- Parallel detection no longer falls back to reading sequentially at a join of concatenated MPEG-TS copies (`ffmpeg -f concat -c copy`) where the next copy's first frame follows the last one by less than half a frame: the chunk's seek landed on that frame and took it for the wanted one.
- Deinterlacing in-process (`--deinterlace`), a seek that landed on the wanted frame itself (a keyframe in an MPEG-TS) left the deinterlacer without the frame before it: a time range's first frame had other pixels than in a full read, and a parallel run fell back to reading sequentially. Such a seek now reads again from further back.

## 3.12.0 – 2026-10-21

FastYuv's row deinterlacing with its converter up to 1.5x faster, and more decoder threads for parallel h264 and HEVC.

### New

- `IYuvChromaRows`: a YUV converter can say which chroma rows converting a row reads; decoding in-process, ShotDetector
  then takes only the rows it converts from the decoder. ShotDetector.FastYuv's converters implement it.

### Faster

- Deinterlacing with FastYuv's `Yadif` together with FastYuv's converter (`Yadif = new Yadif()` and
  `Yuv420Converter = new SwscaleYuv420()`, in-process) now deinterlaces and copies only the rows the conversion reads
  (about 3 in 10 at 1080), not whole frames. That pairing was slower than FFmpeg's own yadif and than `Yadif` with the
  default converter; on 150 s of 1080i25 MPEG-2 (4 vCPUs) it now takes 17.2 s instead of 24.1 s for 4:2:2 MXF and 11.8 s
  instead of 16.0 s for 4:2:0 MPEG-TS, a third less CPU time, and 1.35-1.54x as fast in parallel mode. Results are
  unchanged, byte for byte.
- FastYuv in-process copies only the rows it converts for progressive video too (10-bit h264: 1.04-1.09x).
- Parallel detection gives h264, HEVC and other frame-threaded decoders twice the CPUs' decoder threads (at most 16),
  shared among the chunks, for frames up to 1920 x 1080: each chunk's decoder now has up to the CPUs' count. On 4 vCPUs,
  150 s of 1080p h264 took 15.1 s instead of 16.8 s (8-bit) and 19.5 s instead of 23.8 s (10-bit), in the same CPU time
  and about 30 MB more memory. A sequential run, larger frames and `DecodeThreads` you set are unchanged.

## 3.11.0 – 2026-10-20

The CLI prints warnings as they happen, has --version, and comes as a Linux ARM64 binary.

### New

- `shotdetect --version` prints the version.
- `shotdetect` as a Native AOT binary for `linux-arm64` (Graviton, Raspberry Pi 5) on each GitHub release, beside
  linux-x64, linux-musl-x64, win-x64 and osx-arm64. The README's Install section now says how to download, unpack
  and run the binaries on each system, and what still needs the ffmpeg executable.
- `shotdetect` prints each warning on stderr as soon as it is known (why `--parallel` reads sequentially, an HLS
  playlist read by the ffmpeg executable) instead of after detection, and still once.

## 3.10.1 – 2026-10-20

Fixes from the review of 3.10.0: file names with a %, and Auto no longer hands an http(s) URL the libraries refused to the executable.

### Fixed

- A video file with a `%` in its name that isn't an image sequence's number (a URL-encoded name such as
  `My%20Video.mp4`) failed with `--frame-rate` / `FrameRate` in 3.10.0 ("No demuxer or protocol option "framerate""),
  and always failed through the ffmpeg executable ("Option framerate not found"). Only a pattern FFmpeg reads as an
  image sequence (`frames/%04d.png`: one `%d`, with optional digits; `%%` is a percent sign) is now read as one.
- `Decoder = Auto` (the default) no longer hands an http or https URL that FFmpeg's libraries failed to open to the
  ffmpeg executable: it now refuses it, with the libraries' error and why. The executable fetches the https segments,
  keys and variants an HLS playlist names without checking their certificates, so a playlist whose segments the
  libraries refused (a certificate nobody vouches for) was decoded anyway. `--decoder process`
  (`Decoder = VideoDecoder.FfmpegProcess`) still uses the executable, with its warning. This also applies to DASH over
  http(s) with the FrameReader.Native libraries, which have no DASH demuxer: use `--decoder process` for it. Files and
  other URLs fall back to the executable as before.
- The warning for an http or https HLS playlist decoded by the ffmpeg executable now says it fetches "any https
  segments, keys and variants" without checking their certificates (it is given without reading the playlist).

## 3.10.0 – 2026-10-19

Colour tags from the decoded frame, warnings as they happen, and parallel chunks that don't probe again.

### New

- `DetectionOptions.Warnings`: an `IProgress<string>` told each warning as soon as it is known (an http or https HLS playlist
  read by the ffmpeg executable, why `Mode = Parallel` read sequentially, a fallback from chunks), so
  `DetectStreamAsync`, which has no result, gets them too. Detect still returns them in `DetectionResult.Warnings`.

### Faster

- Parallel detection probes the file once: each chunk's reader takes the first reader's stream properties and packet
  timestamps instead of reading them again. Most noticeable on MPEG-TS, where reading every packet's timestamp is slow:
  a 4-minute, 280 MB clip went from 6.7 s to 5.8 s in 2 chunks on 4 CPUs (and from 21 s to 17 s of CPU time in 4).

### Fixed

- The warning that the ffmpeg executable fetches an HLS playlist's https segments without checking their certificates
  now covers playlists opened over http too, whose https segments, keys and variants went unchecked without a word.
- With ShotDetector.FastYuv and the ffmpeg executable, a video whose colour matrix or range changes midway (two streams
  joined, a spliced broadcast) could give other cuts than PySceneDetect: ffmpeg converted the frames after the change
  before FastYuv read them. They now reach FastYuv as decoded, and the cuts are exact. Stats after such a change can
  still differ slightly, because FastYuv converts every frame with the first frame's colours.
- Videos whose container says something else than the video stream about where the chroma samples sit or about the
  colours (for example an mkv whose header says "left" or BT.709 while its h264 stream says "top left" or BT.601):
  the ffmpeg executable path (10-bit video) and ShotDetector.FastYuv (both decoders) converted with the container's
  values and gave other stats than PySceneDetect, which converts with the stream's. They now take the first frame's,
  as the in-process default path already did.

## 3.9.0 – 2026-10-19

FastYuv's 10-bit conversion a frame at a time, and parallel detection with less memory.

### New

- `IYuv420P10FrameConverter`: a 10-bit converter that converts all of a frame's pixels the resize reads in one call
  (`FrameToBgr`), beside `IYuv420P10Converter`; the pipelines use it when the converter `ForVideo` returns implements
  it. ShotDetector.FastYuv's 10-bit converters do.

### Faster

- ShotDetector.FastYuv on 10-bit 4:2:0 video: each chroma row is filtered horizontally once per frame (it was filtered
  again for every row that reads it), the vertical filter runs four chroma samples at a time, and saturation no longer
  branches. On 4 shared x64 vCPUs, 30 s of 854x480 10-bit h264 took 3.9 s instead of 5.8 s through the ffmpeg
  executable and 3.8 s instead of 5.1 s in-process (the default path: 3.5 s and 3.5 s); 1080p 10.3 s instead of 12.3 s
  in-process (default 12.1 s). The same results, byte for byte.
- Parallel detection uses less memory: the chunks share a sequential run's 8 frame buffers (4 each in 2 chunks, 2 in 3
  or 4) instead of keeping 8 each, at the same speed. Peak memory in 2 / 4 chunks, measured on 4 CPUs: 1080p 187 to
  175 / 259 to 218 MB; with ShotDetector.FastYuv, 1080p 202 to 178 / 292 to 221 MB and 2160p 553 to 458 / 868 to 583
  MB.

## 3.8.0 – 2026-10-18

FastYuv for 10-bit video, parallel detection by default from 4 CPUs, and why a parallel run fell back.

### New

- ShotDetector.FastYuv converts 10-bit 4:2:0 video (yuv420p10le, e.g. h264 High 10) too, with x86's exact bytes:
  `SwscaleYuv420` implements the new `IYuv420P10Converter`, a port of the path x86's swscale takes for it (the
  bicubic chroma filters as initFilter sets them up, the MMXEXT vertical scaler and output, the C output for the
  last two rows), with the chroma sited where the stream says. So on ARM, ShotDetector with FastYuv gives x64's
  results for 10-bit as it does for 8-bit. Even widths, any height, turned or not; odd widths keep the default path.
- On x64, FastYuv isn't needed for exactness on 10-bit: it gives the same bytes as the default path and is slower on
  small video (854x480: about 2.5-3.5x the time; 1080p about even), since each chroma row is filtered again for
  every row that reads it. A converter you set is used as set (docs/decisions/2026-10-18-fastyuv-10bit-x64.md); a
  faster 10-bit pass is on the backlog.
- `DetectedVideo.ChunkFallback`: why scoring in chunks fell back to a sequential read (a chunk's frame at another
  position, overlap scores that differ, ...), also a `DetectionResult.Warnings` entry that the CLI prints. Before, a
  fallback was silent and looked like a run that never chunked.
- `Mode = DetectionMode.Parallel` (CLI `--parallel`, `--chunks`) warns when it reads the file sequentially all the
  same, and why: fewer than 4 CPUs, shorter than two minutes, a time range, frame skip, the ffmpeg executable, a
  stream, MPEG-PS without timestamps.

### Faster

- Parallel detection is now the default from 4 CPUs on (was 8), still for frames up to 3840x2160: on GitHub's 4-CPU
  x64 and ARM runners 2 chunks were 1.07x to 1.8x faster on every film and clip measured, 1080p included, for 10 to
  54 MB more memory and, on 2-core SMT machines, up to 8% more CPU time (17% at low resolution with stats). On 4 to 7
  CPUs that is 2 or 3 chunks. `Mode = DetectionMode.Sequential` (CLI `--sequential`) opts out.

### Fixed

- Parallel detection: decoder threads that don't divide evenly among the chunks are no longer lost (`--threads 5` in 2
  chunks decoded with 2 + 2, now 3 + 2), and `DecodeThreads = 0` (FFmpeg's choice) shares out the default count
  instead of giving each chunk 1 thread.

## 3.7.0 – 2026-10-18

Parallel detection by default on 8+ CPUs, FastYuv for 4:2:2, ARM decodes MPEG-1/2, MJPEG and MPEG-4 as x86, and library warnings.

### New

- **Parallel detection is now the default** for `Detect`/`DetectAsync` and `shotdetect` on machines with 8 CPUs or
  more. A local file of two minutes or more, decoded in-process (no time range, frame skip or MPEG-PS), with frames up
  to 3840x2160, is scored in up to 4 chunks at once (half the CPUs), with exactly the sequential result. More cores are
  busy at once, for about the same total CPU time. Memory grows by one decoder and its frame buffers per chunk. If a
  chunk can't reproduce the file, it is read sequentially instead, and progress starts over. Services that run several
  detections at once can set `Mode = DetectionMode.Sequential` (CLI `--sequential`). `DetectStreamAsync` stays
  sequential.
- `DetectionOptions.Mode` (`DetectionMode`): `Auto`, the default, as above; `Sequential` never chunks; `Parallel`
  chunks from 4 CPUs on and at any frame size, `DetectStreamAsync` too (its shots then all come at the end). Chunks
  never outnumber the decoder threads you set (`DecodeThreads`, `--threads`).
- `shotdetect --sequential` scores the file in one pass; `--parallel` is `Mode = DetectionMode.Parallel`.
- `DetectionOptions.Parallel` is obsolete (use `Mode = DetectionMode.Parallel`). It still works, but it raises warning
  CS0618, which breaks builds that treat warnings as errors.
- ShotDetector.FastYuv converts 4:2:2 (yuv422p, yuvj422p) too, through the new `IYuv422Converter` interface, which
  `SwscaleYuv420` implements: 8-bit 4:2:2 video takes the fast path, and on ARM gives x86's results as 4:2:0 does.
- `DetectionResult.Warnings`: what the caller should know about how the video was read; `shotdetect` prints them on
  stderr. So far one: an https HLS playlist decoded by the ffmpeg executable, whose segment downloads don't check
  certificates (in-process decoding checks them).

### Fixed

- ARM: MPEG-1/2 and MJPEG video decode as on x86 (FFmpeg's C IDCT; ARM's own rounds differently), through the
  ffmpeg executable too, so with ShotDetector.FastYuv their results equal x86's. Unchanged on x86.
- ARM: MPEG-4 Part 2 video not from Xvid (FFmpeg's encoder, DivX, ...) now decodes as on x86 (FFmpeg's C IDCT), through
  both decoders. Xvid video already did: FFmpeg decodes it with the Xvid IDCT on every platform, and which streams are
  Xvid follows FFmpeg's own rule (the encoder's signature, else the FourCC). Unchanged on x86.
- FastYuv on rotated video converts the frames before turning them, as OpenCV does: turned 4:2:2 takes the fast path,
  and turned 4:2:0 with an odd width or height gives the default path's results (turned 4:2:0 whose width is odd, an
  odd height once turned, used to differ).
- FastYuv: video whose pixel format changes part-way (4:2:0 frames in a 4:2:2 stream, or the reverse) gives the default
  path's results, through both decoders: those frames are converted from their own format, as OpenCV does. Before,
  they were converted as the stream's format, so their colours were wrong. (A stream read through the ffmpeg
  executable still converts them as the stream's format: it can't be read again.)
- In-process decoding from a start time inside a part of the video at another size (a resolution change) failed with
  "Specified argument was out of the range of valid values": the frames are now scaled to the stream's size, as the
  ffmpeg executable path does.

## 3.6.0 – 2026-10-17

Faster edge detection on ARM.

### Faster

- Edge detection on ARM (Linux arm64, Apple Silicon): the non-maximum suppression works on 4 pixels at a time with
  128-bit vectors where it used to run one by one; the edge detector takes 0.72-0.88x the time on film frames on
  GitHub's ARM runners, the edges the same byte for byte.

## 3.5.0 – 2026-10-17

Faster --stats runs (edge detection), and hardening: a protocol whitelist for Stream input, a frame pipe only the user can open.

### Faster

- `--stats` runs (and edge weights in the content and adaptive detectors) take 0.68-0.74x the time of 3.4.0 on an
  8-core desktop: edge detection's non-maximum suppression works on 8 pixels at a time, the hysteresis needs no
  border checks, and the edge map is written 16 bytes at a time. The edge maps and stats are the same, byte for byte.

### Fixed

- A `Stream` input (and the CLI's `-i -`) reads with FFmpeg's protocol whitelist set to `pipe`, as a file reads only as
  a file, so nothing in the piped data can open another protocol.
- Windows: the named pipe the ffmpeg executable writes frames to accepts only the current user's connections, so
  another local user can't connect to it first and break the run.

## 3.4.0 – 2026-10-16

Faster in-process detection: the resize with SSE2 on the scoring thread, and edge detection about 3.8x faster.

### Faster

- Edge detection (`--stats`, and edge weights in the content and adaptive detectors) is about 3.8x faster: Sobel and
  the dilation work on 8 and 16 pixels at a time with the same integer arithmetic. `--stats` runs took 0.51-0.60x the
  wall time on an 8-core desktop; the edge maps and stats are the same, byte for byte.
- In-process detection on x64 is faster where decoding isn't the limit: on an 8-core desktop, wall time 0.74x
  (Elephants Dream 426x240), 0.64x (Big Buck Bunny 640x360), 0.86x (Tears of Steel 1280x534), 0.97x (Elephants Dream
  1080p VP9, decode-bound). The resize's horizontal pass uses SSE2, a pixel's three channels at once with the same
  integer arithmetic, and the resize runs on the thread that scores frames, which used to wait for the decoding thread
  most of the time. The results are the same, byte for byte.

## 3.3.0 – 2026-10-16

https in-process on Linux and macOS, HLS segments checked, fixes from a security review (two crashes on crafted files among them) and a faster resize.

### New

- https URLs decode in-process on Linux and macOS too, with FrameReader.Native's https (OpenSSL on Linux, the
  system's TLS on macOS); before, they went through the ffmpeg executable there.

### Faster

- The resize to scenedetect's size resizes each source row once, as OpenCV does: about 15% less resize time per
  frame for videos up to twice the processed height (426x240, for one), and about 40% when upscaling.

### Fixed

- In-process, the https segments an HLS playlist names are checked too (FFmpeg didn't pass the check on to them); the
  ffmpeg executable still doesn't.
- A rotated video whose frames got larger mid-stream (a larger encode joined on) read past a buffer in-process and
  could crash the process; every frame is now turned at the first frame's size, as through the ffmpeg executable.
- ffprobe's timestamp pass (MPEG-PS without packet timestamps, through the executable) read without the input's
  protocol whitelist, timeout, certificate check and frame size cap, so a crafted playlist could reach other
  protocols or addresses there; it reads as the other passes do now.
- ffmpeg and ffprobe are started by full path, next to the app or from PATH: by bare name, Windows and .NET on Unix
  also looked in the current folder, so an `ffmpeg` someone put there could run.
- A video claiming frames larger than 8192 x 8192 fails at the probe, before buffers are sized from it (the FastYuv
  path allocated them first).
- A spilled stream (an mp4 without faststart read from a `Stream`) goes in a temp folder of its own, readable only by
  the user on Linux and macOS; it was readable by every local user.
- ffprobe takes the input with `-i`, so a file named like one of its options (`-report`) is read as a file.

## 3.2.0 – 2026-10-16

Parallel detection of long files (opt-in), URLs decoded in-process, inputs that read only what they need, a frame size cap and an MPEG-TS start-time fix.

### New

- Parallel detection of long files: `DetectionOptions.Parallel` (CLI `--parallel`) scores chunks of a local file on
  several cores at once, with exactly the sequential result: the same cuts, scene list, stats and timecodes. Half the
  CPUs, at most 4 chunks, from 4 CPUs on and for files of two minutes or more. Measured on films: 1.5-2.3x faster on
  16 threads, 1.1-1.6x on 4-CPU runners, with the same CPU time. Anything a chunk can't reproduce (a seek that lands
  late, dropped frames, a size change) reads the file sequentially instead; `DetectedVideo.Chunks` says which
  ran. In-process decoding of files only; streams, URLs, a time range, frame skip and MPEG-PS read sequentially.
- URLs decode in-process when FFmpeg's libraries have the URL's protocol (`Auto`, or `InProcess`): with
  FrameReader.Native, http everywhere and https on Windows. Faster, and no ffmpeg executable needed for them; other URLs
  use the executable as before. The results are the same either way.
- URL inputs read only their own family of protocols, with the executable and in-process alike (http(s) URLs: http,
  https, tcp, tls, crypto; rtsp: rtsp, rtp, udp, tcp, tls): a second layer over FFmpeg's own checks, which already keep
  a remote playlist from reaching local files.

### Fixed

- An input path reads as a file only (FFmpeg's `protocol_whitelist=file,crypto`, with the executable and in-process): an
  FFmpeg pseudo-protocol string passed as a path, such as `concat:a.mp4|b.mp4` or `subfile:...`, is refused rather than
  interpreted. Network URLs (`scheme://host`) are unaffected.
- A start time (`StartTime`, `-s`) in an MPEG-TS file lost frames: the seek, which in a file without an index can
  land after the wanted frame (at the next keyframe, up to a GOP late, or past the last one: no frames at all), now
  starts over from further back when it does, on both decoders. The results match scenedetect's again.
- A video whose frames are larger than 8192 x 8192 pixels fails to decode (`InvalidInput`/`DecodeFailed`), with the
  executable and in-process, so a crafted file can't exhaust memory. No real video comes near it.
- An http(s) URL that stops sending fails after 30 s instead of waiting forever (FFmpeg's `rw_timeout`, with the
  executable and in-process), and cancellation stops an in-process read that waits on the network.
- An https URL's server certificate is checked, in-process and with the ffmpeg executable (`-tls_verify 1`): FFmpeg
  8 doesn't by default, so a self-signed or forged one was accepted. The segments an HLS playlist names are still
  opened without the check (FFmpeg doesn't pass the option on).

## 3.1.0 – 2026-10-15

save-images quality and compression, the crop as corners, and the time options as TimeSpans.

### New

- `DetectedVideo.Crop`: the analysed region as `DetectionOptions.Crop` takes it, inclusive top-left and bottom-right
  corners (the option's corners ordered and clamped to the frame), beside `CropRegion`'s X, Y, width and height.
- save-images' quality and compression, as scenedetect's `--quality` and `--compression`: `ImageOptions.Quality` (JPEG,
  WebP; 0-100) and `ImageOptions.Compression` (PNG; 0-9), and the CLI's `--image-quality` and `--image-compression`
  (and `quality`, `compression` under `[save-images]` in a config file). PNG's and WebP's mean what OpenCV's do;
  JPEG's is mapped onto ffmpeg's `-q:v`. The defaults are unchanged.
- The time options as `TimeSpan`s, beside scenedetect's strings: `DetectionOptions.Start`, `End`, `Duration`,
  `MinSceneDuration` and `MinOutDuration` (for `StartTime`, `EndTime`, `RangeDuration`, `MinSceneLength`,
  `MinOutLength`), and `DetectorSettings.MinSceneDuration`/`MinOutDuration`. Set one form of each option; both is an
  `ArgumentException`.

## 3.0.0 – 2026-10-14

ShotDetectionException under FrameReader's MediaException (issue #239), dependencies bounded below the next major, and no more ShotDetector.Native aliases.

### Breaking changes

- The `ShotDetector.Native` and `ShotDetector.Native.<rid>` packages aren't published any more: reference
  `FrameReader.Native` or `FrameReader.Native.<rid>` (the same libraries; the 2.x aliases stay on nuget.org).
- ShotDetector depends on FrameReader `[2.3.0, 3.0.0)` and FFmpeg.AutoGen `[8.1.0, 9.0.0)`, FastYuv on ShotDetector up
  to its next major: a later major of either can't replace the version a package was built against.

### New

- `ShotDetectionException` derives from FrameReader's `MediaException` (still an `InvalidOperationException`), as
  `FrameReaderException` does: one `catch (MediaException)` for both packages (issue #239).

## 2.2.1 – 2026-10-14

The ShotDetector.Native aliases and the CLI's Alpine binary take FrameReader.Native 2.2.1's fixed musl libraries.

### Fixed

- `ShotDetector.Native.<rid>` and `ShotDetector.Native` depend on FrameReader.Native 2.2.1 or newer, whose Alpine
  (linux-musl-x64) libraries load without `LD_LIBRARY_PATH` (issue #278); the shotdetect CLI's Alpine binary bundles
  them, so it decodes in-process there again instead of falling back to the ffmpeg executable.

## 2.2.0 – 2026-10-14

ShotDetector.Native now forwards to FrameReader.Native, and ShotDetector depends on FrameReader 2.2.0.

### New

- `ShotDetector.Native.<rid>` and `ShotDetector.Native` now only depend on `FrameReader.Native.<rid>` and
  `FrameReader.Native` (the same libraries), so existing references keep working; new projects reference
  FrameReader.Native.

## 2.1.0 – 2026-10-13

FrameReader: TestMedia, Video.Transcode, Remux.CanCopy, MissingFilters, progress and async overloads for the whole-file jobs, a ShotDetector.Native meta-package; ShotDetector: ProgressStep; a frame-count fix for deinterlaced frame-rate reading (issues #236-#244).

### New

- FrameReader: `FFmpegLibraries.MissingFilters(filterGraph)`, the filters a graph of your own uses that the libraries
  lack, in `Missing`'s format (`"filter equalizer"`), so a startup check concatenates the two lists instead of keeping
  a hand list; `"filter graph"` when the graph doesn't parse. The graph is only parsed, nothing is created
  (issue #236).
- `ShotDetector.Native`: a meta-package depending on every platform's `ShotDetector.Native.<rid>` at its version, so
  one reference covers Windows, Linux (x64, ARM64, musl) and macOS; a publish for one runtime still copies only its
  libraries (issue #244).
- `DetectionOptions.ProgressStep` (e.g. `0.1`): progress is reported only when the fraction done crosses a step, besides
  the first report and the last, so a service log gets one line per 10 % without a throttle of its own (issue #238).
- FrameReader: `Remux.CanCopy(input, output, options)`, whether `Remux.Copy` can stream-copy the selected streams into
  that container (DASH included) and why not, per stream: FFmpeg's own answer from the muxer, nothing written, instead
  of a list of rules that drifts from FFmpeg (issue #241).
- FrameReader: `TestMedia.Write(path, options)` writes synthetic test media in-process from FFmpeg's own sources
  (test patterns, colour bars, tones) and encoders: video sources concatenated in order (cuts at known frames),
  progressive or interlaced, an audio source, mpeg2video/mpeg4/aac/PCM. Tests of media code no longer need the
  ffmpeg executable to make their clips (issue #237).
- ShotDetector.Native: the source filters (testsrc2, smptebars, mandelbrot, color, sine, anullsrc), concat, setfield,
  setsar, setparams, trim and atrim; the mpeg2video, mpeg4, pcm_s24le, pcm_s32le and pcm_f32le encoders; the avi muxer.
- FrameReader: `Video.Transcode(input, output, options)` (and `TranscodeAsync`), a whole file re-encoded in one call
  as `ffmpeg -i IN [-vf yadif] -c:v E -pix_fmt yuv420p -g G -force_key_frames ... OUT`: deinterlaced when the stream
  is flagged interlaced, frames upright, the first audio stream re-encoded and interleaved, keyframes every
  `KeyframeEvery`. With whatever video encoder your libraries have (`libx264`, `libopenh264`) (issue #240).
- FrameReader: progress for the whole-file jobs, through `AudioConvertOptions`, `RemuxOptions`, `WaveformOptions`
  and `ReferenceToneOptions`'s new `Progress`: one `MediaProgress` (position, duration, fraction) for all, about 10
  times a second and once at the end (issue #242).
- FrameReader: async overloads `Audio.ConvertAsync`, `Remux.CopyAsync`, `WaveformData.ReadAsync`,
  `ReferenceTone.FindAsync` and `MediaProbe.ProbeJsonAsync`, off the calling thread and cancellable (issue #243).

### Fixed

- FrameReader: `VideoFrameReader` with both deinterlacing and `FrameRate` gave one frame more at the end than ffmpeg's
  `-vf yadif,fps=R`: yadif's frames carry their duration in its doubled time base, which the fps filter read as twice
  as long. It now gets the duration in the stream's time base, and the frames equal ffmpeg's, byte for byte.

## 2.0.0 – 2026-10-13

ShotDetector and FrameReader share their types: one StreamInfo, StreamType and FieldOrder (issue #194), IRowDeinterlacer and ToneSegment; DetectionResult.Video is a DetectedVideo; names that meant two things renamed. Detection results are unchanged; the breaking changes below say what to change.

### Breaking changes

- `DetectionResult.Video` is a `DetectedVideo`: the video as the detection read it, immutable, with no hidden
  probing. `VideoReader` is internal. Renamed on the way: `Width`/`Height` (the analysed size) are
  `ProcessedWidth`/`ProcessedHeight`, and `SourceWidth`/`SourceHeight` are `Width`/`Height`, so `Width` always means
  the video's own; `Fps` is `FrameRate`; `Deinterlaces`, `DecodesInProcess` and `Streaming` are `Deinterlaced`,
  `DecodedInProcess` and `Streamed`. `Info`, `Streams`, `HasAudio` and `Pipeline` are gone: `ShotDetection.Probe` (or
  FrameReader's `MediaProbe.Probe`) gives the streams.
- `FramePipeline` is internal, and `DetectionProgress.Pipeline` is gone: how frames reach the detectors is internal
  plumbing (the `shotdetector.pipeline` ActivitySource tag still records it). `DetectionProgress.DecodesInProcess` stays.
- `IYadif` is gone: `DetectionOptions.Yadif` takes FrameReader's `IRowDeinterlacer`, which ShotDetector.FastYuv's
  `Yadif` implements (so a FrameReader `FrameDecoder` takes it too). `Yadif = new Yadif()` reads as before.
- `ReferenceToneSegment` is gone: `FindReferenceTone` and `DetectionResult.ReferenceTone` give FrameReader's
  `ToneSegment` (the same fields). `ReferenceToneMinDuration` and `ReferenceToneSearchDuration` are
  `DetectionOptions.ReferenceTone`, FrameReader's `ReferenceToneOptions` (the same defaults, with `Frequency` and
  `MaxGap` too): `ReferenceTone = new() { SearchDuration = TimeSpan.FromMinutes(3) }`.
- Renamed where one name meant two things: `VideoInfo.FrameCount` and `DetectedVideo.FrameCount` (OpenCV's
  CAP_PROP_FRAME_COUNT) are `OpenCvFrameCount`, apart from FrameReader's container count; `DetectionOptions.Duration`
  (a scenedetect time, "30s" or frames) is `RangeDuration`, apart from `VideoInfo.Duration`; and
  `ShotDetectionError.FfmpegLibrariesNotFound` is `LibrariesNotFound`, as FrameReader's. The CLI's options and output
  are unchanged.
- ShotDetector's `StreamInfo`, `StreamType` and `FieldOrder` are gone: `VideoInfo` and `VideoReader` use
  FrameReader's types of the same names, so code using both packages is no longer ambiguous (CS0104, issue #194).
  `StreamInfo.Duration` is FrameReader's exact value (`DurationPts` in `TimeBase`), no longer rounded to ffprobe's
  six decimals.

### New

- FrameReader: `StreamInfo` has a public constructor, for filling one from another source.

## 1.13.1 – 2026-10-13

Audio.Convert and AudioFilter downmix AC-3, E-AC-3 and DTS with the stream's own levels, as ffmpeg (issue #211).

### Fixed

- FrameReader: `Audio.Convert` and `AudioFilter` downmix AC-3, E-AC-3 and DTS with the stream's own centre,
  surround and LFE levels, as the ffmpeg command line does: 5.1 AC-3 to MP3 was louder than ffmpeg's and is now the
  same, byte for byte (issue #211).

## 1.13.0 – 2026-10-13

FastYuv exact on resolution changes through the ffmpeg executable too, in-process decoding about 16% lighter on SD video, Fps converting to and from FrameReader's Rational.

### New

- `Fps` converts implicitly to and from FrameReader's `Rational`, so a rate from `MediaProbe` works where
  ShotDetector takes an `Fps`, and the other way round.

### Faster

- In-process decoding resizes straight from the converted rows instead of copying the pixels it reads first:
  about 16% less CPU on SD video and 5% on 1080p (content detector, pinned to 2 CPUs). Results are unchanged.

### Fixed

- ShotDetector.FastYuv on video that changes resolution mid-stream through the ffmpeg executable (in-process was
  fixed in 1.12.0): once a frame of another size turns up, the file is read again on the exact pipeline, so the
  results equal the core path's and scenedetect's. Only such files are slower.

## 1.12.0 – 2026-10-13

FrameReader: ffmpeg's audio conversion and ffprobe's JSON in one call, DASH names per content type, a check for what FFmpeg builds lack; FastYuv exact on resolution changes in-process (issues #191-#195).

### New

- ShotDetector's `StreamInfo`, `StreamType` and `FieldOrder` are `[Obsolete]`: ShotDetector 2.0 uses FrameReader's
  types of the same names instead, since both packages defining them makes code using both ambiguous (CS0104,
  issue #194). Until then, `FrameReader.MediaProbe.Probe(path)` gives FrameReader's, or alias them
  (`using StreamInfo = FrameReader.StreamInfo;`).
- FrameReader: `Audio.Convert(input, output, options)`, the file `ffmpeg -i IN -vn [-af G] [-c:a E] [-b:a B] OUT`
  writes, byte for byte: the decoder's own samples through the filter graph to the encoder, converted to its nearest
  format, rate and channel layout as the command line does (a downmix of integer samples normalized, of float ones
  not), with the input's metadata and chapters (issue #192).
- FrameReader: DASH segment names with `$ContentType$` (`video`, `audio`, `text`) and folders, for Shaka Packager's
  `video/` and `audio/` layout: `Remux.Copy` creates the folders and puts the content type into the files' names and
  the MPD's templates, which FFmpeg's dash muxer can't (issue #191). The files are otherwise ffmpeg's, byte for byte.
- FrameReader: `FFmpegLibraries.Missing(Capability...)` lists what loaded FFmpeg libraries lack for FrameReader's
  features (`"filter yadif"`, `"encoder libmp3lame"`, `"muxer dash"`), empty when they have everything: a startup
  check that needn't track what each feature uses (issue #195).
- FrameReader: `MediaProbe.ProbeJson(path)`, ffprobe's `-print_format json -show_format -show_streams` (ported from
  ffprobe 8.1): the same keys and values, value types included, with every field ffprobe prints (profile, level,
  aspect ratios, colour, field order, disposition, tags, side data, decoder options, ...) and unknown values left out
  as ffprobe's JSON does (issue #193).

### Fixed

- `AudioWriter` converts to the encoder's channel layouts too, as ffmpeg does: 5.1 into MP3 is downmixed to stereo
  instead of failing.
- ShotDetector.FastYuv on video that changes resolution mid-stream (two encodes joined), decoding in-process: the
  new size's frames are now converted as OpenCV converts them (scaled to the first size in the one conversion to
  BGR), so the results equal the core path's and scenedetect's. Only those frames are slower.

## 1.11.0 – 2026-10-12

Widevine pssh data from the caller: EncryptionOptions.WidevinePsshData (issue #185).

### New

- FrameReader: `EncryptionOptions.WidevinePsshData`, the Widevine pssh data as a DRM provider supplies it (with its
  provider, content ID and so on), written into the pssh box unchanged, the box
  `pssh-box.py --widevine-system-id --pssh-data` gives (issue #185). Null: built from the key ID as before.

## 1.10.0 – 2026-10-12

Follows scenedetect 0.7.2 by default (its new detect-hist and detect-hash defaults, frame-count minimum lengths,
detect-threshold's min-out-length; issue #177), with 0.7.1 still selectable; save-keyframes.

### New

- scenedetect 0.7.2 (issue #177), now the default compatibility mode (`PySceneDetectVersion.V0_7_2`); 0.7.1 stays
  selectable (`V0_7_1`, `--compat 0.7.1`). Following a new scenedetect release changes default results, as README's
  "Versions" describes. Each mode gives its release's cuts, scene lists and stats (CI checks both):
  - detect-hist defaults to threshold 0.20 and 128 bins, detect-hash to 0.35 and size 8 (0.7.1: 0.05/256 and
    0.395/16). `DetectionOptions.Bins` and `HashSize` default to 0 now, meaning the release's default.
  - A minimum length given in frames (as the CLI passes it) is compared as a frame count in the content detector's
    flash filter, so an exact gap of that many frames counts (scenedetect #577).
  - The adaptive detector measures the minimum length from the frame it cuts at (scenedetect #408).
  - detect-threshold ignores fade-outs shorter than `MinOutLength` (new; CLI `--min-out-length`), 0.1 s by default
    as in scenedetect's CLI.
- `Timeline.Keyframes` and CLI `--save-keyframes <file>`: scenedetect 0.7.2's save-keyframes (Aegisub's keyframe
  format v1).

## 1.9.0 – 2026-10-12

CENC encryption and Widevine signalling for DASH and .mp4 output (RemuxOptions.Encryption; issue #171).

### New

- FrameReader: `RemuxOptions.Encryption`, Common Encryption (CENC, AES-CTR) of .mp4 and DASH output with a key ID
  and key, the files ffmpeg's `-encryption_scheme cenc-aes-ctr` gives. `Widevine = true` adds, for DASH, Widevine's
  `pssh` box to the init segments (`pssh-box.py`'s) and `ContentProtection` to the MPD, as Shaka Packager writes them
  (issue #171).

## 1.8.0 – 2026-10-12

DASH output: Remux takes muxer options, and the dash muxer writes fMP4 segments and a static MPD as ffmpeg does
(issue #171); stats values from 1e16 up are written as Python writes them.

### New

- FrameReader: `RemuxOptions.MuxerOptions`, FFmpeg muxer options as ffmpeg's output options (e.g.
  `movflags=+faststart`). With `Container = "dash"`: MPEG-DASH output, fMP4 segments and a static MPD, the files
  `ffmpeg -c copy -f dash` writes with the same options (issue #171). ShotDetector.Native has the dash muxer now.

### Fixed

- `Remux.Copy` to an .mpd on Windows wrote the segments into the working directory when the path used `\`
  (FFmpeg's dash muxer looks for `/`); they now go next to the manifest.
- Stats files: values from 1e16 to 1e21 are written like Python's `repr` (`1e+16`, not `10000000000000000.0`).

## 1.7.0 – 2026-10-11

Joined encodes (timestamps starting over, a resolution change) now give scenedetect's results, with its stats
where a time repeats; damaged files decode with OpenCV's thread count, so concealed frames match; the
ShotDetector.Native.Gpl packages are gone.

### Breaking changes (packages only: no API changes)

- `ShotDetector.Native.Gpl.<rid>` (our FFmpeg build with x264, GPL) is no longer built or published; earlier versions
  stay on nuget.org. FrameReader's `VideoWriter` is unchanged and still encodes H.264 byte for byte as
  `ffmpeg -c:v libx264`, but needs FFmpeg 8 libraries with libx264 of your own, such as a "gpl" shared build, loaded
  with `FFmpegLibraries.Load(folder)`. `ShotDetector.Native.<rid>` (LGPL) is unchanged.

### New

- FrameReader: `BgrConverter.KeepFirstSize`, to scale frames of another size to the first one's.

### Fixed

- Damaged video: the default decoder threads are OpenCV's (the CPUs, at most 16) on both paths, since error
  concealment depends on the count; truncated files now give scenedetect's stats exactly (they differed a
  little), and a corrupt TS as closely as scenedetect's own runs agree with each other. `DecodeThreads` / `--threads` still override it.
- Two encodes joined (timestamps that start over, a resolution change): ShotDetector now gives scenedetect's results
  (it found 2 cuts where scenedetect finds 7 on the test file, and in-process decoding failed). Frames are labelled by
  their time as scenedetect labels them, so cuts that come out of order are sorted and a later frame's stats replace
  an earlier one's at the same time, metric by metric; frames of a new size are scaled to the stream's size in the one
  conversion, as OpenCV does. Damaged files are now compared with scenedetect in CI.
- Stats where a timestamp repeats (two encodes joined, duplicated timestamps): the threshold detector keeps the
  average already stored at that time, for its stats and its cuts, as scenedetect's does when writing stats.
- FrameReader's `SpectralStats` places each window where ffmpeg's `aspectralstats` does when the stream's timestamps
  have a gap (Ogg Vorbis's first pages can): it counted samples from the start, so times after the gap were early
  (10 ms on a Commons recording). The real-world audio check now covers Vorbis too.

## 1.6.0 – 2026-10-11

Rotated and 10-bit video now give scenedetect's results exactly (OpenCV's chroma siting and its turn of the
converted image, both found by probing OpenCV on Linux); the CLI does #81's audio job (`--audio-filter`,
`--audio-out`) and writes waveforms; DASH input is tested.

### New

- CLI `--audio-filter "<graph>"` and `--audio-out <file>`: an ffmpeg `-af` graph over the audio, with analysis
  filters' results (silencedetect, ebur128, astats) printed with their times, and the filtered audio written
  (encoded by the extension). E.g. line-up tone notched out and the result as MP3, the same audio ffmpeg gives:
  `shotdetect -i in.mxf --audio-filter "equalizer=f=1000:t=q:w=8:g=-40:enable='between(t,0,60)'" --audio-out out.mp3`.
- CLI `--waveform <file.dat>`: the audio's waveform peaks as BBC audiowaveform's .dat (for peaks.js and other
  viewers), with `--waveform-zoom`, `--waveform-pixels-per-second`, `--waveform-bits` and
  `--waveform-split-channels` (audiowaveform's `-z`, `--pixels-per-second`, `-b`, `--split-channels`); byte for byte
  audiowaveform's for PCM input (CI compares them).
- FrameReader: `FrameDecoderOptions.Autorotate` (default true): false gives the frames as coded, as `-noautorotate`.

### Faster

- Rotated 4:2:2 and rotated, deinterlaced video decode in-process (they needed the ffmpeg executable).

### Fixed

- Rotated video turns as OpenCV turns it: the converted BGR image, by the display matrix's angle (flips aside), not
  ffmpeg's autorotate, which turns the planes before converting. Rotated 10-bit video and 4:2:2 at 90 or 270 degrees
  now give scenedetect's results (they differed on both decoding paths); checked against OpenCV on Linux for 8- and
  10-bit 4:2:0 and 4:2:2 at 90 and 180 degrees.
- 10-bit video now gives scenedetect's results exactly on Linux (it was ±1, and up to ±100 on sharp colour edges, in
  red and green). Converting it to BGR interpolates chroma from where the stream says the samples sit (left for
  h264), which OpenCV's converter takes from the frame and ffmpeg's command line drops; both decoding paths now use
  it. FrameReader's `VideoStreamInfo.ChromaLocation` reports it.

## 1.5.0 – 2026-10-11

FrameReader is stable and a ShotDetector dependency; what issue #81 needs to move its tone job in-process (a
limited tone search, checks for a system FFmpeg's encoders and filters); audio from a Stream as ffmpeg reads a
pipe; and `--probe` in the CLI.

### New

- **FrameReader is stable** (1.5.0): under semantic versioning with package validation, like ShotDetector, and
  ShotDetector depends on the `FrameReader` package instead of carrying its own copy of FrameReader.dll, so its XML
  documentation (IntelliSense) comes with it (issue #81).
- CLI `--probe` and `--probe-json`: describe the input (container, duration, the video's codec, size, frame rate,
  pixel format, field order, rotation; every stream's codec, size or sample rate and layout, language, title, bit
  rate, flags) as text or JSON, then stop. The library's `ShotDetection.Probe` with `VideoInfo.Streams`, in the CLI.
- `ReferenceToneOptions.SearchDuration`, `DetectionOptions.ReferenceToneSearchDuration` and the CLI's `--tone-search`:
  search only the first minutes for reference tone, then stop decoding (issue #81).
- `FFmpegLibraries.HasEncoder`, `HasFilter` and `HasMuxer`: check a system FFmpeg build at startup; FrameReader's
  README lists what each reader and writer needs from one (issue #81).

### Fixed

- FrameReader, audio from a `Stream` (read as ffmpeg reads `-i -`): MP3 kept the encoder's end padding (a few hundred
  samples more than ffmpeg gives; the input reported no size, which the mp3 demuxer took for a concatenated file),
  and `AudioReader.Seek` on a Stream threw instead of decoding on and trimming as ffmpeg's `-ss` does on a pipe.

## 1.4.1 – 2026-10-10

VideoWriter with ShotDetector.Native.Gpl's libraries (issue #127). APIs unchanged.

### Fixed

- `VideoWriter` with ShotDetector.Native.Gpl's libraries: every writer failed with "Filter not found" (issue #127). The
  build lacked the `format`, `null` and `scale` filters its graph to the encoder's pixel format uses; CI now writes
  with that package's own libraries, and the tests' x264 check no longer took that failure for a missing libx264.

## 1.4.0 – 2026-10-10

FrameReader's first package (`FrameReader` 1.4.0-preview), its API reviewed before it, and AudioReader's seek matching
ffmpeg on Matroska/WebM. ShotDetector's own API is unchanged.

### Breaking changes (FrameReader only; it isn't under semantic versioning yet, ShotDetector's API is unchanged)

FrameReader's API before its own package (docs/frame-reader-api-review.md):
- The libraries load in one place: `FFmpegLibraries.Load(folder)`. `LibraryDirectory` is gone from every options
  record (the libraries load once per process, so only the first folder ever counted).
- Names: `FrameReaderOptions` is `VideoFrameReaderOptions`; the pixel layout is `FrameFormat` (`VideoFrameReaderOptions`,
  `VideoFrame`), the muxer `Container` (`AudioWriterOptions`, `VideoWriterOptions`, `RemuxOptions`).
- Time: `FrameDecoder.TimeBase` and `VideoFrameReader.TimeBase` are `Rational`; `MediaInfo.Duration` is a `TimeSpan?`
  (was `DurationMicroseconds`); `StreamInfo` and `VideoStreamInfo` add `Duration`.
- Errors: `FrameReaderError.WriteFailed` for the writers and `Remux`; unknown encoder options are an
  `ArgumentException`; `FFmpegLibraries.ErrorMessage` is internal.
- `AudioChunk.Length` is `SampleCount`; `WaveformData.Save` takes `WaveformBits`.

### New

- A `CancellationToken` on `Remux.Copy`, `WaveformData.Read` and `VideoFrameReader.ReadAt`.
- **FrameReader as its own NuGet package** (`FrameReader`, MIT), a preview: released with ShotDetector, its version is
  ShotDetector's with `-preview` until its API is declared stable. ShotDetector's package keeps its own copy of
  FrameReader.dll until then (no prerelease dependency for ShotDetector's users).

### Fixed

- FrameReader's `AudioReader.Seek` on Matroska/WebM with video (Opus there): its millisecond timestamps put frames up to
  a millisecond off a sample, so after a seek the samples started up to 1 ms away from ffmpeg's `-ss` (24 samples on
  Elephants Dream's webm). Timestamps now follow ffmpeg's decoder (`audio_ts_process`), and the seek takes ffmpeg's
  margin for files with B-frames. Found by the new real-world audio check (realworld.yml), which covers AAC, MP3 and Opus.

## 1.3.0 – 2026-10-10

Audio and H.264 writing and stream copy in FrameReader, the reference tone, and the GPL native packages with x264
(the same as 1.3.0-preview.1).

### New

- Reference tone (1 kHz line-up tone, "bars and tone"): `ShotDetection.FindReferenceTone(path)` finds its runs in a
  video's or an audio-only file's audio, and `DetectionOptions.TrimReferenceTone` leaves a leading and a trailing run
  out of detection (`DetectionResult.ReferenceTone` lists them); CLI `--find-tone`, `--trim-tone`,
  `--tone-min-duration`. Interrupted line-up (EBU, GLITS) is one run; beeps and music don't count. Opt-in: nothing
  changes with it off. In FrameReader: `ReferenceTone.Find(audioReader)`.
- FrameReader (inside the ShotDetector package; its API isn't under semantic versioning yet):
  - `AudioWriter`: float32 samples to MP3 (LAME), AAC or WAV, the file ffmpeg writes from the same samples.
  - `Remux.Copy`: streams copied into another container without re-encoding (`ffmpeg -map ... -c copy`), e.g. the
    video alone into an .mp4 and the audio into an .m4a.
- ShotDetector.Native and the CLI's FFmpeg libraries add the AAC, MP3 (LAME 3.100, LGPL, linked in) and 16-bit PCM
  encoders and common muxers (mp4, m4a, mkv, mka, webm, adts, mp3, wav, flac, ogg, opus, mpegts, srt, webvtt, ass),
  about 0.5 MB per platform.
- H.264 encoding, opt-in (issue #81):
  - FrameReader `VideoWriter`: frames (BGR, RGB, gray or yuv420p) in, H.264 in .mp4/.mkv/.mov out, with an optional
    AAC track; pixel format, CRF or bit rate, preset, GOP, keyframes forced every N seconds (IDR), x264 params. The
    file `ffmpeg -c:v libx264` writes from the same frames with the same FFmpeg build.
  - `ShotDetector.Native.Gpl.<rid>`: ShotDetector.Native's libraries with x264, used instead of ShotDetector.Native.
    **GPL-2.0-or-later**: an app that ships with it falls under the GPL. H.264 is covered by Via LA's AVC patents
    either way (docs/encoding-package.md).

## 1.2.0 – 2026-10-09

Waveform peaks and audio filter graphs in FrameReader (issue #81's last items), and the native libraries' filters for
them. ShotDetector's own API is unchanged.

### New

- FrameReader (inside the ShotDetector package; its API isn't under semantic versioning yet):
  - `WaveformData`: BBC audiowaveform's min/max peaks from an `AudioReader` (samples per point or points per second,
    channels mixed or split) and its binary .dat (`Save`, 8 or 16 bits), byte for byte audiowaveform's for PCM input.
  - `AudioFilter`: an ffmpeg audio filter graph over an `AudioReader`, the samples `ffmpeg -af GRAPH -f f32le` gives,
    with ffmpeg's `enable=` time windows and analysis filters' results in `Metadata`.
- ShotDetector.Native and the CLI's FFmpeg libraries carry the audio filters for it: volume, equalizer, bass, treble,
  highpass, lowpass, bandpass, bandreject, afade, pan, acompressor, alimiter, dynaudnorm, agate, ebur128, loudnorm,
  silencedetect, astats (and aformat, aresample).

## 1.1.0 – 2026-10-09

Every stream of a file or URL in `VideoInfo.Streams`, newer zlib and dav1d in the native libraries, and a
file left open after a failed in-process decode closed.

### New

- `VideoInfo.Streams` (`ShotDetection.Probe`, `DetectionResult.Video.Info`): every stream of the file (video, audio,
  subtitle, data, attachment) with its index, type, codec, codec tag (hvc1/hev1...), language and title tags,
  default and forced flags, bit rate, duration, and for audio the sample rate, channels, channel layout and sample
  format: the values ffprobe's `-show_streams` gives, read in-process or from ffprobe for URLs (issue #81).
  `HasAudio` now comes from it. `FrameRate` stays the average frame rate, as OpenCV reports it, and `Container` is
  ffprobe's full format name. For a URL both are looked up when first read (one more request); for a `Stream` input
  they stay null.

### Fixed

- ShotDetector.Native and the CLI's FFmpeg libraries link zlib 1.3.2 and dav1d 1.5.4 (were 1.3.1 and 1.5.1): their
  security and decoder fixes (issues #91, #92).
- In-process decoding kept the file open when it failed after opening it (no video stream, no decoder for the codec,
  an unsupported rotation), until the process ended: a file without video couldn't be deleted after the error.

## 1.0.0 – 2026-10-08

The first stable release: identical results to scenedetect 0.7.1, the public API frozen under semantic versioning,
and CI failing any breaking change to it. Compared with 0.10.0, a few types change shape so that adding to them later
isn't a breaking change, and the decoding internals stop being public (docs/decisions.md).

### Breaking changes

- `VideoInfo`, `DetectionResult` and `DetectionProgress` are no longer positional: the same properties (init-only),
  without the public constructors and `Deconstruct`, so new properties after 1.0 are additions. They come from
  `ShotDetection` (`with` expressions still work).
- `VideoReader` is the read-only view of a video in a result (`DetectionResult.Video`): its constructors and
  `Frames()` are internal. `Position()`, `Info` and the properties stay.
- `Stats` is read-only for callers: `Set` and the constructor are internal.

### New

- Breaking changes to the libraries' API fail the pack (the SDK's package validation), against the last stable
  release from 1.0 on (`ApiBaselineVersion` in Directory.Build.props).

## 0.10.0 – 2026-10-08

In-process for nearly everything, and faster: rotated video, image sequences, AV1 and streams now decode with
FFmpeg's libraries (only URLs and the exports still need the ffmpeg executable), deinterlacing computes only the rows
it uses, and with all CPUs in-process detection is faster than scenedetect on every benchmark film, on x64 and ARM.

### New

- `DetectionOptions.Yadif` (`IYadif`), with `Yadif` in ShotDetector.FastYuv (LGPL, a port of FFmpeg's yadif):
  in-process deinterlacing computes only the rows the resize reads, in parallel, instead of FFmpeg's yadif on whole
  frames. Identical results for 8-bit video. For 9 to 16 bits it follows FFmpeg's C code, since FFmpeg 8.1's x86
  SIMD yadif gives a different result on every run there.
- More in-process, with identical per-frame stats to the executable: rotated and flipped video (the display matrix
  applied as ffmpeg's autorotate does), image sequences (`%04d.png`, with `FrameRate`), and AV1. Our FFmpeg build
  (ShotDetector.Native, the CLI) now links in zlib (PNG) and dav1d (AV1, BSD-2-Clause). Codecs the loaded libraries
  can't decode are checked up front and go to the executable, also with other FFmpeg builds.
- Streamed mp4s without "faststart" (headers last, as most mp4s are) work: `Detect(Stream)`, `DetectStreamAsync`
  and CLI `-i -` copy them to a temporary file, deleted afterwards, and read that as a file, with the same results
  as the file's path. Other streams still stream (issue #7).

### Faster

- Streams (`Detect(Stream)`, `DetectStreamAsync`, CLI `-i -`) decode in-process when FFmpeg's libraries load, read
  through a custom AVIOContext, with the executable's results (frame times from the stream's start). A piped 480p
  film takes 1.3 s, as its file path does, instead of 1.6-2.0 s through ffmpeg (issue #7: 3.8 s vs 1.4 s on 2 CPUs).
  A Stream can't be read twice, so one the libraries fail on no longer falls back to the executable.
- In-process decoding and conversion run on their own thread, overlapped with the resize and scoring, as the
  executable path overlaps ffmpeg with them. With all CPUs, small films were slower than scenedetect and now aren't:
  Big Buck Bunny 360p 5.5 s instead of 8.4 s on a 4-CPU ARM runner (scenedetect 7.9 s), 6.4 s instead of 8.1 s on
  x64 (7.4 s); Elephants Dream 240p 5.5 s instead of 8.2 s on ARM (6.7 s).
- Deinterlacing with FastYuv's `Yadif`: an 80 s 1080i25 MPEG-2 4:2:2 MXF takes 7.5 s instead of 11.6 s with 2 CPUs,
  and 5.0 s instead of 5.5 s with all of them (using a third less CPU time); 5.1 s and 4.0 s without deinterlacing.

## 0.9.0 – 2026-10-08

Broadcast and ARM: deinterlacing in-process, which decoder ran and a startup check, more in the probe (issue #42),
NEON on ARM, and the scenedetect 0.6.4 mode removed. CI now checks interlaced 1080i XDCAM HD, AVC-Intra and ProRes.
Note for interlaced video: scenedetect's current OpenCV can't read it (one black frame throughout), so compare with
deinterlacing on (README, "Where this differs").

### Breaking changes

- `VideoDecoder.InProcess` without loadable FFmpeg libraries throws with `Reason = ShotDetectionError.FfmpegLibrariesNotFound`
  (new), no longer `FfmpegNotFound`, which now means the executable only (issue #42).
- `VideoInfo` has two more positional members, `Container` and `HasAudio` (issue #42).
- The scenedetect 0.6.4 compatibility mode is gone: `PySceneDetectVersion.V0_6_4` and CLI `--compat 0.6.4`. 0.7.1
  stays the default and only mode (`PySceneDetectVersion` remains, for the next scenedetect release); use
  ShotDetector 0.8 to reproduce 0.6.4.

### New

- Deinterlacing in-process: our FFmpeg build (ShotDetector.Native, the CLI) adds libavfilter with only yadif, and
  the in-process decoder runs it as ffmpeg's `-vf yadif` does, so deinterlaced detection no longer needs the ffmpeg
  executable. Identical results (tested against the executable, from the start and after a seek, and against a
  lossless yadif copy). Not faster: on an 80 s 1080i25 MPEG-2 4:2:2 MXF with 2 CPUs, 13.3 s in-process vs 13.4 s
  with the executable, yadif itself being most of the cost (issue #42).
- Which decoder a run uses: `DetectionProgress.DecodesInProcess` and `.Pipeline`, in every report from a first one
  sent before any frame, so `DetectStreamAsync` callers see it too (issue #42).
- `ShotDetection.CanDecodeInProcess(ffmpegDirectory)`: whether FFmpeg's libraries load, for a worker's startup check.
- `VideoInfo.Container` (FFmpeg's demuxer name) and `HasAudio` (null for streamed input), so a probe can replace a
  separate ffprobe call (issue #42).

### Faster

- ARM (Apple Silicon, Graviton, Ampere): the HSV conversion has a NEON path and the resize's vertical pass and the
  frame differences fall back to 128-bit vectors, where they ran scalar. On a 2-CPU Neoverse-N2, in-process
  decoding is now faster than scenedetect on all four benchmark films (Big Buck Bunny 0.95x, was 1.16x) with less
  CPU. CI runs the whole test suite on ARM, and the benchmark covers ARM too.

### Fixed

- In-process decoding with a start time on MPEG program streams (packets without timestamps) began up to a GOP late:
  libavformat's seek lands after the wanted frame there. Such files now decode from the start and drop the frames
  before it, as the executable's results (since 0.7.0).

## 0.8.0 – 2026-10-07

Automatic deinterlacing and a public probe (issue #35). Results are unchanged unless you turn deinterlacing on.

### Breaking changes

- `DetectionOptions.Deinterlace` is a `DeinterlaceMode` (`Off`, `On`, `Auto`) instead of a `bool`: `Deinterlace = true`
  becomes `Deinterlace = DeinterlaceMode.On`. The default is still off.

### New

- `DeinterlaceMode.Auto` (CLI `--deinterlace auto`): deinterlace when the video stream is flagged interlaced (its
  field order), so a worker no longer needs ffprobe to decide (issue #35).
- `ShotDetection.Probe` / `ProbeAsync`: a video's properties from its headers (size, frame rate, frame count,
  duration, codec, pixel format, field order, rotation) as a `VideoInfo`, in milliseconds, in-process when FFmpeg's
  libraries load. `VideoReader` has `FieldOrder`, `Codec`, `Duration`, `Deinterlaces` and `Info` too (issue #35).

## 0.7.0 – 2026-10-07

ShotDetector now decodes in-process by default and needs no ffmpeg installed for video files: the CLI bundles
FFmpeg's libraries, and the new `ShotDetector.Native.<rid>` packages carry them for library users. On 2 CPUs it is
faster than scenedetect on every benchmark film, with less CPU and memory (README "Performance"). Results are
unchanged.

### Changed

- In-process decoding is the default when FFmpeg 8's shared libraries load (`VideoDecoder.Auto`, the new default;
  CLI `--decoder auto`), else the ffmpeg executable as before. Same results either way. `--decoder process` keeps
  the executable. FFmpeg's libraries load once per process: a later `FfmpegDirectory` no longer errors, the first
  copy is used.

### New

- `ShotDetector.Native.<rid>` packages (LGPL) for win-x64, linux-x64, linux-arm64, linux-musl-x64 and osx-arm64:
  FFmpeg 8.1.3's libraries built by us for decoding only (7-10 MB per platform). The shotdetect tool and binaries
  bundle them. Byte-identical stats to the FFmpeg 8.1 executable on H.264, HEVC and VP9.
- Probing in-process: with the libraries available, a video file's properties and packet timestamps (and MPEG-PS
  frame timestamps) are read with them instead of ffprobe, identical by test. With ShotDetector.Native or the CLI,
  detecting shots in a file needs no ffmpeg at all (streams, URLs, image sequences, rotated video, deinterlacing,
  AV1 and the image/clip exports still use the executable).
- The libraries are looked for next to the app first (`runtimes/<rid>/native/`, then the app's folder), then in
  the system's usual places. In `Auto`, a codec they can't decode (AV1: no software decoder in our build) is
  decoded by the ffmpeg executable instead. FFmpeg's log is quiet in-process. The CLI summary says how it decoded.
- Benchmark (`benchmark.yml`, `tools/bench.py`): the default and executable modes, CPU time and the whole process
  tree's memory, on four films including Sintel at 1080p; the README's performance tables come from it.

## 0.6.1 – 2026-10-07

Speed only: every result is unchanged (byte-identical stats on Sintel, Big Buck Bunny and Tears of Steel).
In-process decoding (`--decoder inprocess`, FFmpeg 8.1's libraries) is now faster than scenedetect on most
films; the default ffmpeg-executable path is up to 41% faster on small video.

### Faster

- In-process decoding, on Linux with 2 CPUs (wall time against scenedetect 0.7.1): Sintel 1080p 4.6 s vs
  5.1 s, Tears of Steel 32.1 s vs 33.2 s, Big Buck Bunny within 4% (was 1.7x), at the same or less CPU (issue #12):
  - it converts only the row slices the resize reads, set up from the frame's colour tags (tested exact for
    BT.709, full range, 4:2:2, 4:4:4, 10-bit and odd heights);
  - the exact resize (every pipeline) has no bounds checks in the horizontal pass and a 256-bit vertical pass;
    stage timing showed it cost more than decoding at 640x360;
  - HSV conversion runs 8 pixels at a time (AVX2; tested on all 2^24 colours).
- Default path (ffmpeg executable), small video: ffmpeg sends whole frames when the resize reads at least a
  quarter of the pixels, instead of filtering them (remap): on Linux with 2 CPUs, 37% faster on 640x360 and 41% on
  426x240, with less memory; 1080p keeps the filter.

## 0.6.0 – 2026-10-07

Every result is still identical to scenedetect's; in-process decoding and deinterlacing are tested equal to the
ffmpeg executable and to a lossless yadif copy.

### Changed

- ffmpeg, ffprobe and input failures throw `ShotDetectionException` (with a `Reason`: FfmpegNotFound,
  InvalidInput, DecodeFailed, ExportFailed) instead of a plain `InvalidOperationException`. It derives from
  `InvalidOperationException`, so `catch` blocks still work; only exact type checks (such as xunit's
  `Assert.Throws<InvalidOperationException>`) see the difference. A file without a video stream now says so
  (issue #17).
- Default decoder threads: one fewer than the CPUs available (1 in a 2-CPU container, where it used the same wall
  time as more for ~9% less CPU), still at most 4, or 8 on the yuv420p path.

### New

- In-process decoding, opt-in: `DetectionOptions.Decoder = VideoDecoder.InProcess` / `--decoder inprocess`
  decodes with FFmpeg 8.1's shared libraries (FFmpeg.AutoGen bindings, MIT) instead of the ffmpeg executable.
  Same frames and results. On Linux with 2 CPUs: 1.2-1.5x faster than the ffmpeg executable for 9-33% less
  CPU; it decodes with all the CPUs, as OpenCV does (`--threads 1` uses the least CPU) (issue #12). Streams, URLs, image
  sequences, rotated video and deinterlacing still use the executable.
- `Deinterlace` / `--deinterlace`: ffmpeg's yadif before analysis, for interlaced sources; results equal
  scenedetect's on a lossless `-vf yadif` copy, seeking included (issue #16).
- Tracing: `ShotDetection.ActivitySourceName`, one span per detection with the video's size, frame rate,
  pipeline, decoder, frames and shots (issue #19).
- Packages: SourceLink, symbol packages (.snupkg), deterministic CI builds; release packages and binaries carry
  GitHub build attestations (`gh attestation verify <file> --repo bisforboman/shotdetector`, issue #18).

### Faster

- Scoring: frames as small as scenedetect's (at most 256 wide) no longer split across threads, which cost 3-4x
  their CPU; the resize reads the sampled rows directly; difference sums use 256-bit vectors. Same results.
  On Linux with 2 CPUs: 17% faster, 9% less CPU than 0.5.0 (issue #12).

### Fixed

- Correction to 0.5.0: "on 2 CPUs it now uses less CPU than scenedetect" holds on the Windows machine it was
  measured on (ffmpeg 7.1), not on Linux: there, with 2 CPUs, ShotDetector uses ~1.5x scenedetect's CPU and
  ~1.6x its wall time (issue #12). The README has both measurements.

## 0.5.0 – 2026-10-06

Every new output and option below is byte-identical to scenedetect 0.7.1's (checked in CI).

### Breaking changes

- API review toward 1.0: the detector classes, `IDetector`, `ContentScorer` and `EdgeDetector` are internal
  (use `ShotDetection` with `DetectorKind`); `VideoReader.FrameAt`, `SeekFrame`, `PositionAfterDecoding` and
  `FrameCountHint` are internal; `FrameTime`'s raw fields and `FrameTime.Pts` are internal and `ToString()` is
  the timecode; `SaveImages`/`SplitVideo` return `IReadOnlyList<string>`.
- `SplitVideo` takes `SplitOptions` before the `CancellationToken` (pass the token by name).
- `DecodeThreads` is nullable; the default (null) is 8 decoder threads on the yuv420p fast path (~13% faster
  on HD, ~70 MB more at 1080p) and 4 elsewhere.
- The shot list CSV starts with scenedetect's `Timecode List:` row (an empty row when there are no cuts), as
  scenedetect's does; `Shots.Csv(shots, includeCutList: false)` / CLI `--skip-cuts` leaves it out.
- `DetectionResult` has a new `Cuts` parameter (scenedetect's cut list, which keeps the cuts of dropped or merged
  shots).

### New

- Timeline exports: `Timeline.Edl`, `Fcpx`, `Fcp7`, `Otio` and `Qp` / CLI `--save-edl`, `--save-fcp`,
  `--save-otio`, `--save-qp` (scenedetect's save-edl, save-fcp, save-otio, save-qp).
- `Shots.Html` / CLI `--save-html`: scenedetect's save-html (export-html) page, with thumbnails.
- Several detectors in one run (`DetectionOptions.Detectors` with per-detector `DetectorSettings`; CLI repeated
  `-d`, with `-t`/`-m`/`--filter-mode` per detector), `DropShortScenes`, `MergeLastScene`, `FilterMode`
  (suppress), `Downscale`.
- `ShotDetection.LoadScenes` / CLI `--load-scenes`: shots from a scene list CSV, as scenedetect's load-scenes.
- CLI `--config <file>`: scenedetect's config file (scenedetect.cfg) as defaults; unknown keys are listed.
  `DetectionOptions.AddLastScene` (threshold detector; on by default, as in scenedetect).
- File name templates: `ImageOptions.FileName`, `SplitOptions.FileName` (CLI `--image-filename`,
  `--split-filename`); CLI `-o/--output` and `$VIDEO_NAME` in output paths.
- `SplitOptions` (CLI `--split-copy`, `--split-high-quality`, `--split-crf`, `--split-preset`, `--split-args`,
  `--split-expand`): scenedetect's split-video options.
- `DetectionOptions.FrameRate` / CLI `--frame-rate`: scenedetect's `-f/--frame-rate`, including the rate of
  image sequences (`frames/%04d.png`).
- `MinSceneLength` takes every scenedetect format: frames, `0.6s`, `0.6` and `HH:MM:SS.mmm`.
- `ShotDetection.DetectAsync`; CLI `-q/--quiet`.

### Faster

- The MIT core pipes only the pixels the exact resize reads (ffmpeg's remap filter after its own BGR conversion;
  `FramePipeline.SampledBgr`): identical results, 0.44 MB instead of 6.2 MB per 1080p frame. On 2 CPUs it now uses
  less CPU than scenedetect (was 2.1x) and is on par in wall time; faster than scenedetect with more CPUs (#7).
  *Correction: measured on Windows with ffmpeg 7.1 only; on Linux with 2 CPUs it uses ~1.5x scenedetect's CPU
  (issue #12, see the README).*

### Fixed

- MPEG program streams (`.mpg`, MPEG-2) gave shifted cuts: packets without a pts were dropped from the frame
  timestamps. Per-frame timestamps now come from a decoding pass for such files, as OpenCV sees them.
- When the decoder drops frames (damaged video), later frames got the wrong times and frame numbers; each frame
  now takes its own time, as in scenedetect.
- A streamed input that doesn't start at 0 (e.g. a TS starting at 1.4 s) had every time shifted by its start.
- split-video now always drops subtitle streams (`-sn`), as scenedetect 0.7.1 does; only the 0.6.4 mode did.

### Repository

- Real-world (whole films, nightly) and mutation checks in CI; a weekly benchmark; `main` is protected, with
  17 required checks.

## 0.4.0 – 2026-10-06

- Streamed input: `Detect(Stream)`, `DetectStreamAsync(Stream)`, URLs, `DetectionOptions.Streaming`
  and `ProbeBytes`; the CLI reads standard input with `-i -`. `DetectionResult.VideoPath` is null for
  a `Stream`.
- Time range (`StartTime`, `EndTime`, `Duration`), `FrameSkip` and `Crop`, matching scenedetect's
  `time`, `--frame-skip` and `--crop`; `ImageOptions` for `SaveImages` (size, scale, format).
- API: test-only members are internal; `VideoReader.Pipeline` is the `FramePipeline` enum;
  `DetectionResult.MinSceneLength` is `MinSceneLengthFrames`; `SaveImages` takes `ImageOptions`.
- Package icon, changelog, Dependabot.

## 0.3.0 – 2026-10-05

- All five scenedetect detectors: `Histogram` (`detect-hist`, bit-exact) and `Hash` (`detect-hash`,
  exact except on flat frames where the hash is rounding noise) join adaptive, content and threshold.
- `ShotDetection.DetectStreamAsync`: shots as an `IAsyncEnumerable<Shot>` while the video decodes.
- `CancellationToken` on `Detect`, `SaveImages` and `SplitVideo`; cancelling kills ffmpeg.
- `DetectionOptions.Progress` (frames done / expected) and `FfmpegDirectory`; a clear error when
  ffmpeg is missing.
- PySceneDetect 0.6.4 compatibility mode (`Compatibility = PySceneDetectVersion.V0_6_4`).
- Fix: video with a rotation tag (portrait phone clips) was read with swapped dimensions.
- Runs on Alpine (musl); tested in CI.
- The `shotdetect` CLI ships as the `ShotDetector.Cli` dotnet tool and as Native AOT binaries for
  Linux, Alpine, Windows and macOS on the GitHub release.

## 0.2.0 – 2026-10-05

- Colour conversion follows the video's colour tags (BT.709, BT.2020, full range), as scenedetect
  does on Linux with FFmpeg 8; `ShotDetector.FastYuv` handles every matrix and range.
- Fix: scene list timecodes now match scenedetect digit for digit (OpenCV's millisecond positions,
  Python's rounding).

## 0.1.0 – 2026-10-05

First release: `ShotDetector` (MIT) with the adaptive, content and threshold detectors, identical
to scenedetect 0.7.1 on every clip in CI, and `ShotDetector.FastYuv` (LGPL-2.1-or-later), the
optional yuv420p fast path ported from FFmpeg's swscale.
