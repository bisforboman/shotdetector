# Backlog

What ShotDetector does next, in priority order. Three sections: **Next** (open work, the first row first),
**Waiting** (rows that wait on the owner or an outside event) and **Maybe** (ideas not committed to). Update a
status when work starts or lands; add an item when a divergence or a gap turns up, with why it matters, in Next or
Maybe by its status. A row moves to [backlog-done.md](backlog-done.md) when it is Done, Dropped or Won't do.
Design questions go to [decisions/](decisions/).

Status: **Open**, **In progress**, **Maybe**; finished rows (in backlog-done.md): **Released** (on nuget.org),
**Done** (on `main`, in the next release), **Dropped**, **Won't do**.

## Next

- CI's OpenCV pin does nothing: pin `opencv-python` (the package scenedetect requires) instead of, or beside, `opencv-python-headless` in ci.yml, realworld.yml, benchmark.yml and parity-os.yml, and print `cv2.__version__` and its libavcodec in the jobs
  - Why: scenedetect requires `opencv-python`, so `pip install scenedetect==... opencv-python-headless==5.0.0.93` also installs the newest `opencv-python`, after the headless one, and `import cv2` is that (found 2026-12-24: the nightly's log installs 5.1.0.95, whose cv2 bundles libavcodec 63.1.102). CI's reference moves on its own whenever OpenCV releases; it also means the comparisons have been green against OpenCV 5.1.0.95 and FFmpeg 9, which the next row asks
  - Status: Open

- `--save-chapters <file>` and `Timeline.Chapters`: scenedetect 0.7.4's `save-chapters`, the shots as chapters in FFmetadata (`ffmpeg -i video -i chapters.txt -map_chapters 1 -codec copy out.mp4`), byte-identical, with its title template and the config file's `[save-chapters]`
  - Why: the one output of scenedetect 0.7.4, now the default mode, that ShotDetector lacks (#795); its `--stdin` is `-i -` here. compare-timeline.py checks the other exports' bytes the same way
  - Status: Open

- Parity with opencv-python-headless 5.1.0.95 (FFmpeg 9 inside): `tools/compare.py` on the samples and the real-world films with it and scenedetect 0.7.3, then move the `opencv-python-headless==` pins (ci.yml, realworld.yml, benchmark.yml, parity-os.yml) once results match
  - Why: scenedetect's frames come from OpenCV's FFmpeg, and 5.1.0.95's Linux wheel bundles libavcodec 63.1.102 where CI pins 5.0.0.93 (libavcodec 62.28.101), so users on the newest wheel may already get results that differ from ours (#786, from the weekly upstream check). This says whether they do, and is the first step before moving our own libraries to FFmpeg 9
  - Status: Open

- The Windows OpenCV wheel's FFmpeg in 5.1.0.95: if it is FFmpeg 8 or later (it was 7.1), compare.py's `--always-bt601` on win32 goes
  - Why: the Windows wheel decoded BT.709 as BT.601 because of its FFmpeg 7.1 (docs/decisions/2026-10-11-the-windows-opencv-wheel-s-bt-709-difference.md); a newer FFmpeg there makes the flag wrong, and parity-os.yml's Windows comparison with it. #786's last checkbox
  - Status: Open

- Move to FFmpeg 9's libraries (FFmpeg.AutoGen 9, Native packages on 9.0.x) when opencv-python's Linux wheels bundle FFmpeg 9
  - Why: scenedetect's frames come from OpenCV's FFmpeg; moving earlier risks bytes OpenCV doesn't give, and drops system FFmpeg 8 in-process
  - Status: Open (2026-11-23: the trigger fired, opencv-python-headless 5.1.0.95's Linux wheel bundles libavcodec 63.1.102, #786; after the parity row above, and once that shows what OpenCV 5.1's frames are)

- An informational CI run of the tests and parity on net11
  - Why: Most time is in FFmpeg's native code, so .NET 11 promises little speed here (its raised hardware baseline: ReadyToRun at x86-64-v3; faster Native AOT interface dispatch); the risk is a JIT that changes results (the AVX-512 + tiered-JIT VideoWriter flake shows it can). Stay on net10.0 (LTS); run the tests and the parity comparison on net11, informational, then compare the weekly benchmark, and retarget only for a measured gain with identical results (the owner, 2026-10-22)
  - Status: Open (2026-11-24: .NET 11.0.0 is on nuget.org)

- Fix every divergence the real-world check finds
  - Why: The promise is identical results
  - Status: Open (2026-10-27: on x86 none known: a video whose colour tags change midway is exact on every path since docs/decisions/2026-10-27-per-frame-tags-executable.md (the samples sintel_matrix_change.mkv and sintel_10bit_siting_change.mkv, required in CI), except a stream whose chroma siting changes midway through the executable's default path, which can't be read again and warns; on ARM the default results differ by FFmpeg's conversion rounding, documented in docs/decisions/2026-10-17-arm-results.md, while ShotDetector.FastYuv gives x86's results on 8-bit 4:2:0 and 4:2:2 and 10-bit 4:2:0 of even width, and MPEG-1/2, MJPEG and MPEG-4 Part 2 decode as on x86)

- `shotdetect diff`: the offset of a shot that fades in from black or out to black
  - Why: on the Sintel trailer with `tools/recut.py`, seeds 5 and 7, a moved shot that fades in and out reads 3 or 4 frames off (trims of −3 and 3 where it has none). Its dark first and last frames are flat in one cut and not in the other (the grade, re-encoding), and such a pair correlates 0, which outweighs the rest of the offset's score; every offset then fits within a little more than `OffsetTolerance`. Near-flat pictures could count less, or alike in both cuts; docs/decisions/2026-11-17-shotdetect-diff-parts.md
  - Status: Open

- Read seekable Streams in place instead of copying headers-last MP4s to a temporary file (#799)
  - Why: `Detect(Stream)` and `DetectStreamAsync(Stream)` copy an MP4 without faststart to disk even from a `FileStream`, a `MemoryStream` or a seekable blob stream, so it costs the whole video's disk space and no shot comes until the copy is done. FrameReader already opens a seekable Stream as a file, but `DecodedInput.Open` never looks at `CanSeek`. In-process only (the executable reads a pipe), and results must stay the path's; #799 lists what to settle. URLs don't need it: FFmpeg reads them with range requests
  - Status: Open

## Waiting

- Optional: the owner times the sequential conversion thread on the 16-thread Ryzen
  - Why: docs/decisions/2026-10-22-decode-split.md made the conversion thread the default for sequential HD from 4-vCPU measurements, "unless [the desktop check] shows a slowdown"; the 2026-10-17 conversion-worker trial there was 1.04-1.07x slower. The commands are in that PR's body. Work on the owner's computer is theirs to start
  - Status: Waiting (on the owner)

- The owner files the FFmpeg yadif report (docs/ffmpeg-yadif-16bit-report.md)
  - Why: FFmpeg 8.1's x86 yadif at 9-16 bits races between slice threads, so every run gives another picture; ShotDetector and FrameReader now run it on one thread there (docs/decisions/2026-11-02-deterministic-yadif-at-9-16-bits.md), which a fix upstream would make unneeded. A public post from the owner's account: theirs to file, never a session's
  - Status: Waiting (on the owner)

- Explore a clean-room MIT replacement for FastYuv's converter. The first slice is the 8-bit converter: a functional specification, plus a conformance oracle whose expected bytes come from FFmpeg's x86 output, never from FastYuv
  - Why: FastYuv is the only way to get x86's results on ARM and to run without FFmpeg, and it is LGPL because it ports FFmpeg's code. An MIT converter with the same bytes would let the MIT package do this itself (docs/ideas/fastyuv-optional.md; docs/decisions/2026-11-01-fastyuv-clean-room.md). Later slices: 10-bit 4:2:0, then yadif
  - Status: Waiting (parked by the owner, 2026-11-01; the suggestions for picking it up again are in the decision record's "Parked" section)

## Maybe

- `shotdetect diff`'s outputs beyond the report: a change EDL, and SRT/WebVTT retimed to the new cut (cues in unchanged or moved shots shifted, in trimmed or removed shots flagged), then a public API
  - Why: issue #771's later slices, which stay open there: sound editors re-conform to new cuts, subtitlers retime by hand. Unchecked: which change-EDL form editors' tools take, and whether Subtitle Edit or another tool already retimes to a new cut (#633). The public API waits for these, so its shape settles first (docs/decisions/2026-11-09-shotdetect-diff.md)
  - Status: Maybe

- Frames from the caller in 4:1:1 and 4:4:0 (yuvj411p, yuvj440p): `YuvVideo`/`YuvFrame` and FastYuv converting them as swscale does
  - Why: ManagedCodecs 0.6.0 decodes 4:1:1 MJPEG (DV-era capture cards) and 4:4:0, and shotdetector-web refuses both because ShotDetector's frame source takes only yuv420p/yuvj420p, yuv422p/yuvj422p and yuv420p10le (asked 2026-11-02). Rare formats: the owner put it in Maybe. Samples: shotdetector-web's tools/make-samples.sh makes 320x240 MJPEG AVIs that FFmpeg reads as yuvj411p and yuvj440p, from 4:2:0 and 4:2:2 JPEGs with rewritten SOF sampling factors
  - Status: Maybe

- Frame sources: scale a frame of another size to the video's, as the file path does (port swscale's scaled 8-bit yuv420p to BGR path, x86's, to FastYuv)
  - Why: since #625 a stream whose resolution changes midway is refused through the frame source (`YuvFrame.Width`/`Height`), where Detect(path) scales such frames (bicubic, as OpenCV) and gives a result; FastYuv already has the bicubic filter set-up and the MMXEXT vertical scaler and output from its 10-bit port. Worth it once a frame-source caller meets resolution changes (adaptive streams, splices)
  - Status: Maybe (the owner chose refusing first, docs/decisions/2026-10-31-frame-source-size-change.md)

- Frame sources: timestamps that start over (two encodes joined)
  - Why: Detect(path) takes such a stream (frames labelled by their packets, shots told at the end: TimestampResetTests), but the frame source refuses it: YuvVideo.FrameTimestamps must rise, and without them the frames must come at the constant rate from frame 0's pts. Found checking #627 on the samples sintel_matrix_change.mkv and sintel_10bit_siting_change.mkv (docs/frame-source-parity.md). A caller can leave TimeBase null, at the cost of times that can differ from the file's
  - Status: Maybe (until a frame-source caller meets one)

- MPEG-PS chunking: long DVD/VOB rips on several cores
  - Why: Files whose packets lack timestamps (MPEG-PS) never run in chunks (`NotChunkable`: "packets without timestamps"), because chunk bounds need every frame's time up front, the pass #546 removed in-process. Long rips can't use more than one decoder. Measure the pass's cost against what chunking gains (1.3-1.5x on 4 CPUs elsewhere) before deciding whether to bring the pass back for long files
  - Status: Maybe

- mkv/ts: the packet scan alongside decoding on the sequential path
  - Why: A frame's label is final once the scan's latest dts is past its time, so the scan can run beside decoding: max(read, decode) instead of the sum where reading is slow and the file fits the page cache; nearly nothing on local disks. Where dts ever goes backwards (joined or corrupt files), wait for the whole scan; chunked runs keep it first. An additive incremental FrameReader API (`ProbeOptions.OnPacket`). Choice 3 of docs/decisions/2026-10-27-pre-scan.md
  - Status: Maybe (the owner, 2026-10-27: parked). The rule isn't exact on joined files: once the second half's timestamps reach the sorted list, frames already labelled get other packets' labels (and, on a 25+30 fps join, other times); the dts-goes-backwards guard only covers frames decided after that. Simulated on joined TS files: 96 of 225 and 97 of 250 frames labelled differently, 0 on a clean file. An exact version would hold labels as provisional and restart on a mismatch (shots and warnings held until the scan ends, so streaming on mkv/ts emits nothing until then); docs/decisions/2026-10-27-pre-scan.md. A FrameReader start (`ProbeOptions.OnPacket`, `PacketTiming`) was built but not pushed; Matroska's first packets have no dts

- Option B: a FrameReader deferred take so FastYuv's row yadif converts off the decode thread
  - Why: The conversion thread (C, on by default for sequential HD since 2026-10-22) can't serve row-wise yadif: taking a frame deinterlaces every row, so those runs still decode, deinterlace and convert on one thread. A deferred take that keeps yadif's previous, current and next frames referenced would let the conversion thread compute only the rows it reads, deinterlacing included (then K workers): expected 1080i MXF sequential with row yadif from ~16.6 s to about 12-13 s. Only for the library configuration with FastYuv's `Yadif` (the CLI deinterlaces with FFmpeg's yadif, which C already covers); parallel runs gain little (the chunks keep the cores busy). A FrameReader change (docs/decisions/2026-10-22-decode-split.md, docs/frame-references.md)
  - Status: Maybe (the owner, 2026-10-22: parked)

- An opt-in fast mode that doesn't promise scenedetect's results: measure first
  - Why: The 2026-10-21 profile put 45-87% of CPU in decoding and up to 40% in deinterlacing (1080i), with scenedetect's own maths at a few percent, so exactness costs most where every full frame must be decoded and deinterlaced. Candidates, each changing some output: FFmpeg's `lowres` decoding at 1/2 or 1/4 size (MPEG-1/2, MPEG-4 Part 2, MJPEG: broadcast MPEG-2 above all), skipping h264's deblocking (`skip_loop_filter`), one field instead of deinterlacing on 1080i, scoring on YUV or luma without BGR/HSV. Measure on real broadcast files (MXF/TS MPEG-2, h264): the speed-up and how many cuts move against the exact run, before deciding whether a mode is worth having. The default stays exact (the owner, 2026-10-22: "Maybe row, measure first"); any mode would be opt-in with its deviations documented
  - Status: Maybe; measured 2026-10-27 (docs/decisions/2026-10-27-fast-mode.md): only one field instead of yadif plus `lowres` on MPEG-1/2/4/MJPEG is a candidate (about 2-2.8x on broadcast MPEG-2 and 1080i, adaptive about no cuts moved, content up to ~15% moved); `skip_loop_filter` and luma-only dropped; revisit with a real off-air TS/MXF with cuts

- FastYuv's row yadif on 9-16-bit video with Vector128
  - Why: Its 8-bit rows already use portable `Vector128` (and `Vector256`), but `Row16` (interlaced 10-bit such as AVC-Intra and ProRes, with the in-process FastYuv `Yadif`) is scalar on every platform. The 10-bit conversion it feeds became 2-4x faster in #508. A port would need 32-bit lanes (16-bit samples' differences don't fit 16 bits), its own exactness argument, and timings on CI's ARM runners. It pays only for interlaced 10-bit sources deinterlaced in-process, which CI treats as informational
  - Status: Maybe

- FastYuv: 10-bit 4:2:0 of odd width
  - Why: FastYuv returns null there (swscale's scaled path forces full chroma interpolation, done in C; docs/fastyuv-10bit-422.md, "Odd sizes"), so on ARM such videos keep ARM's conversion rounding instead of x86's results; the one ARM gap left in the formats FastYuv covers. Rare (odd widths are unusual in 10-bit sources)
  - Status: Maybe

- OpenCV stops early on some damaged files: scenedetect reads only the frames before the damage
  - Why: Found 2026-10-28 (docs/decisions/2026-10-28-damaged-frame-pts.md): with tools/make-broken.py's corruption on re-encoded Sintel bases, OpenCV read 69 of 422 frames (640x360 stand-in, seed 1), 75 of 404 (seed 2) and 380 of 706 (1080p, seed 1) of corrupt mp4s, and 218 of 407 of a TS with denser damage (the stand-in, 100 runs of 512 bytes, seed 1), where ffprobe and ShotDetector decode them all. Not checked yet: where OpenCV's read stops (a read error it treats as the end?) and whether to follow it
  - Status: Maybe

- The last x86-only SIMD paths as Vector128: `Hsv.Convert` (AVX2/NEON only), `CvResize.HResize` (SSE2 only), `HashDetector` (scalar everywhere)
  - Why: On browser-wasm these run scalar (wasm profile, 2026-10-25). The ceiling is small: a few hundred ms of a 4.5 s Sintel run in the browser (decoding is ~80 %), nothing natively, where the existing x86/ARM paths stay. Worth doing only alongside other wasm work, with byte-identical results and no native slowdown
  - Status: Maybe

- Frame sources: optional per-frame colour tags on `YuvFrame`
  - Why: `Detect(YuvVideo, frames)` takes the colour matrix and range once, on `YuvVideo` (docs/decisions/2026-10-24-per-frame-tags-fastyuv.md, "by design"), while `Detect(path)` follows each frame's tags since 2026-10-24/27; a spliced source whose matrix or range changes midway is the case where the two differ on x86. `YuvFrame` has carried per-frame field flags since docs/decisions/2026-10-30-frame-source-deinterlace.md, so nullable `ColorSpace`/`ColorRange` (null: the video's) would follow the same shape. Found in the 2026-10-31 decision review
  - Status: Maybe

- The CLI as a dotnet tool with FastYuv beside it
  - Why: The `shotdetect` binaries leave FastYuv (LGPL) out, so on ARM (Apple silicon too) they give ARM's default results, not x86's (docs/decisions/2026-10-17-arm-results.md). The CLI already ships LGPL FFmpeg libraries as separate, replaceable files; FastYuv as its own DLL beside the dotnet tool (not inside a Native AOT binary) could follow the same LGPL terms (docs/decisions/2026-10-01-cli-and-licensing.md). A licensing question for the owner before any work. Found in the 2026-10-31 decision review
  - Status: Maybe

- ShotDetector as Subtitle Edit's shot-change engine (#633)
  - Why: Subtitlers snap cues to shot changes; Subtitle Edit uses FFmpeg's scene score. Scoping: docs/ideas/subtitle-edit.md (no engine seam in SE; SE5 MIT, SE4 GPL-3.0; 3-5 PRs here plus 1 in SE)
  - Status: Maybe; first slice done 2026-10-31 (`--save-shotchanges` and `Timeline.ShotChanges`, SE's .shotchanges format); prototype and hand-labelled numbers 2026-11-09 (docs/subtitle-edit-prototype.md): adaptive beats SE's default on clean material, loses on repeated frames, and FFmpeg at 0.2 beats both, so SE waited on adaptive's repeated frames (the owner, 2026-11-10: not before that row is done and the numbers are measured again); measured again 2026-11-17 (§6 there): ignoring repeated frames left adaptive 3 at 47 missed / 67 false of 243 (FFmpeg 0.2: 20 / 28), because the false cuts sit on the encodes' keyframes, not next to repeats; the option was dropped (2026-11-22, the row in backlog-done.md), so SE stays parked; the keyframe pulses are the row below

- Adaptive: keyframe pulses in low-bitrate encodes
  - Why: In archive.org's 512 kb/s encodes (Elephants Dream, Duck and Cover; a keyframe every 12 frames) content_val jumps 3 to 4 times at each keyframe of a moving shot, and adaptive calls it a cut: 56 of its 67 false cuts on the Subtitle Edit labels sit exactly on a keyframe (docs/subtitle-edit-prototype.md §6). scenedetect does the same. A remedy would depart from scenedetect (an option, off by default), and real cuts land on keyframes too (16 of the 115 found), so it needs a design the owner approves first, then the labels again
  - Status: Maybe

- `Auto`'s http(s) fallback to an FFmpeg 9 executable
  - Why: when the libraries fail to open an http or https URL (a format FrameReader.Native leaves out, such as DASH), `Auto` reports the failure instead of using the executable (`VideoReader.AutoHttpRefusal`), because the executable didn't check an HLS playlist's https segments. FFmpeg 9 does (docs/decisions/2026-11-03-hls-warning-ffmpeg-9.md), so with an FFmpeg 9 executable the fallback would be as safe as in-process. It would ask the executable's version before falling back, and change what `Auto` does with a URL, so it is the owner's call
  - Status: Maybe

- release.yml: a run waiting for approval and the pushes after it
  - Why: on 2026-11-06 three release runs on main (41591db, b77de6a, 14a7c04) were cancelled: GitHub keeps one pending run per concurrency group and cancels the older pending one, whatever it would have released. Since the skip guard a lost version fails the next run instead of vanishing, but check whether a run that sits in approval for days should leave the queue (approval as its own workflow, or a tag pushed by the approved run)
  - Status: Maybe

- FrameReader: each decoded frame's timecode (`DecodedFrame`/`FrameDecoder`), from the frame's S12M or GOP timecode side data
  - Why: drop-frame timecode (29.97/59.94) is only a label; files that carry it per frame and not in a container tag (MPEG-2 GOP headers, H.264/HEVC timecode SEI, DV, MPEG-TS with no `timecode` tag) show it only in the frames: around a minute boundary not divisible by 10 the labels jump `;29` to `;02`. `MediaProbe.ProbeJson`'s `timecode` tag covers MOV/MP4/MXF; today only `ffprobe -show_frames` reads the per-frame ones (checked 2026-11-05 on generated MPEG-2 TS, which has no tag). FFmpeg's `av_timecode_make_smpte_tc_string2` gives the string with the DF flag; asked for by the owner
  - Status: Maybe

- An accuracy benchmark: precision and recall of each detector against hand-labelled cuts on public sets (BBC Planet Earth, RAI, ClipShots, AutoShot), nightly, the numbers in the run's summary
  - Why: every check today says "same as scenedetect", none says how good that is. The Subtitle Edit prototype's hand labels (docs/subtitle-edit-prototype.md) found adaptive's 67 false cuts, 56 of them on the keyframes of low-bitrate encodes (its §6); a standing measure would be the yardstick for the fast mode, the keyframe-pulse row, Subtitle Edit and the detectors below. Unchecked: each set's licence and whether CI may download it (films pinned by SHA-256, as tools/realworld.py)
  - Status: Maybe (the owner, 2026-11-21: add as Maybe; suggested as the first of these seven)

- A score timeline page: `--stats-html <file>`, each frame's scores against the threshold, the cuts and the shots' thumbnails, one page with no scripts as `qc --html` (QcHtml.cs)
  - Why: tuning `-t` and `-m` means reading the stats CSV; a picture shows why a cut was found or missed, and would show the accuracy benchmark's misses too. Small: the stats and the thumbnails exist
  - Status: Maybe (the owner, 2026-11-21)

- A detector for gradual transitions (dissolves, wipes), opt-in, giving a transition's first and last frame
  - Why: scenedetect has no detector for them; adaptive and content find some as one cut and miss others, which subtitlers and `shotdetect diff` meet. ShotDetector's own, outside the exactness promise, so the owner decides first; measure on the accuracy benchmark's labels (ClipShots and AutoShot label gradual transitions) before keeping it
  - Status: Maybe (the owner, 2026-11-21)

- Shots grouped into scenes: consecutive shots that belong together (colour similarity between shots, shot/reverse-shot patterns, silence from FrameReader's `AudioAnalysis`), as a `Timeline` call beside `ChapterStarts`
  - Why: YouTube chapters, the Jellyfin plugin and shotdetector-videorag's chunks all stand in for scenes with a minimum length. ShotDetector's own, outside the exactness promise; unchecked: which public set labels scene boundaries to measure against
  - Status: Maybe (the owner, 2026-11-21)

- A neural detector as its own package (TransNetV2 or AutoShot through ONNX Runtime), opt-in, scored on the frames detection already decodes
  - Why: the published accuracy leaders; decoding is 45-87% of a run's CPU (the 2026-10-21 profile), so a second detector on the same pass costs little beside it. Unchecked: the weights' licences, ONNX Runtime under Native AOT, and the gain over adaptive, which the accuracy benchmark would give; only after that row
  - Status: Maybe (the owner, 2026-11-21)

- save-images: an opt-in pick of each shot's best frame (sharp, not black, not mid-motion) instead of scenedetect's positions
  - Why: scenedetect's picks (a frame in from the start, the middle, a frame before the end) land on blur and fades; contact sheets, the Jellyfin plugin and RAG thumbnails want a frame that shows the shot. FrameReader's `PictureMeter` and `BlackPixels` measure most of it. Off by default: the default picks stay scenedetect's
  - Status: Maybe (the owner, 2026-11-21)

- A shorter README: what it is, install, three examples and the parity claim, the reference (decoders, URLs, frame sources, QC, diff, where it differs) moved to pages under docs/
  - Why: a newcomer reads about FFmpeg 9's libraries and HLS certificates before a first example; the README is over 600 lines, and it is also the NuGet packages' front page. Alongside: a JSON schema for `--json` outputs, or an MCP server, so agents can call `shotdetect` and `qc`
  - Status: Maybe (the owner, 2026-11-21)

Finished rows (Done, Released, Dropped, Won't do): [backlog-done.md](backlog-done.md). What the owner decided and
why: [decisions/](decisions/).
