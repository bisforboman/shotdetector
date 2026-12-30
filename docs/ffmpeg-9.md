# Moving to FFmpeg 9's libraries

Status: decided (2026-12-30): support FFmpeg 8 and 9, as FrameReader 3.0.0 and ShotDetector 4.0.0
([decision](decisions/2026-12-30-ffmpeg-8-and-9.md)). No migration code yet; step 1 is next. The backlog's FFmpeg 9 row
points here; FrameReader's backlog has the same row under Waiting.

## Why now

- The trigger from [2026-10-09](decisions/2026-10-09-ffmpeg-9-s-libraries.md) has fired: opencv-python 5.1.0.95 bundles
  FFmpeg 9 (libavcodec 63) on Linux and Windows, so scenedetect's frames come from it.
- Results are not the reason. CI compares FFmpeg 8.1's libraries with scenedetect on OpenCV 5.1 and they are identical.
- Security is. FrameReader's first NVD check listed 121 CVEs for FFmpeg 8.1.3, most of whose ranges end at 9.0 or 9.1,
  with no 8.1.x fix recorded (FrameReader's docs/decisions/2026-11-27-security-policy.md). 8.1.4 fixed four that reach our
  build. How many of the rest FFmpeg 9 closes is not counted yet: step 1.
- A system FFmpeg 9 would load in-process. Today it is only used through its executable.

## What a trial showed

2026-12-30, Linux x64, throwaway copies: FrameReader 2.29.0 and ShotDetector 3.32.0 built against FFmpeg.AutoGen
9.0.1.1, run on BtbN's pinned FFmpeg 9.0 (n9.0.2-17), libraries and executable both.

- **Both compile without a source change.**
- **Same results as scenedetect** 0.7.4 on OpenCV 5.1.0.95: adaptive, content, threshold and histogram, with stats, on
  three trailers in-process, and on an interlaced 576-line MPEG-2 clip in-process and through the executable.
- **Tests**: 551 of FrameReader's 563 pass, 1,486 of ShotDetector's 1,502. The 28 failures:

| Failures | Cause | Work |
|---|---|---|
| 19 | FFmpeg 9's command line no longer has `-top`, which the tests make interlaced clips with | another way to flag the field order in the tests |
| 2 (`edit-end`) | the test patches an edit list assuming a movie timescale of 1000; FFmpeg 9 wrote 12800. OpenCV reads the same 6 frames | the test reads the timescale |
| 4 (rotated video to PNG) | not found yet: in FrameReader's three, our PNGs are 104 bytes larger than ffmpeg's, from before the image data on; in ShotDetector's one, the in-process PNGs differ from the executable's | find it: a change in FrameReader's ImageEncoder, or in the test |
| 1 (HLS over https) | **a behaviour change**: FFmpeg 9 checks every https connection, and a caller's `tls_verify=0` no longer reaches a playlist's segments (ffmpeg's own command line fails the same way) | FrameReader passes the caller's value on |
| 1 (Widevine DASH) | not found yet: the files we write are ffmpeg's byte for byte, but one frame's hash differs when ffmpeg decodes them back, on every run and not on 8.1 | find it; likely in the test's comparison, since the files match |
| 1 (`bitrate.mkv`) | fails on 8.1 here too: the known x264 variation | none |

Not tried: Windows, macOS, ARM, musl, our own native build on FFmpeg 9, Native AOT, the hash detector against
scenedetect, chunked runs on the real-world films, speed.

## What changes for users

In-process decoding keeps working with a system FFmpeg 8 and starts working with a system FFmpeg 9. FrameReader.Native, the
CLI tool and the release binaries move to FFmpeg 9 (assumed: shipping both would double their size, and the CVE reason
only holds for 9). The executable keeps working with either.

## How to support both (open: step 2 settles it)

FFmpeg.AutoGen 8 and 9 lay structs out differently, have the same assembly name, and NuGet gives an application one
version of a package. The source compiles against both, and neither product's public API should need AutoGen's types
(ShotDetector itself calls it in a few places). To compare:

- FrameReader compiled twice, each copy with its own bindings, behind one public API that picks by the libraries it finds.
  Needs the two AutoGen assemblies under different names, which its licence and Native AOT must allow.
- One build, with accessors of our own for the struct fields whose place differs. No second assembly, but every such
  field has to be found, and a missed one reads wrong memory silently.

## Steps

In FrameReader (its own repository):

1. Run its CVE check against the FFmpeg 9 release to be used, and compare it with 8.1.4's. If 9 closes few of them, come
   back to the owner before going on.
2. A prototype of the two ways above, trimmed and Native AOT included; the owner chooses.
3. The native build on FFmpeg 9 for all five platforms, with the libraries' new names (avcodec 63, avformat 63,
   avutil 61, swscale 10, swresample 7, avfilter 12).
4. The chosen way, the `tls_verify` fix, the PNG and Widevine differences, the tests above, the library versions in
   error messages and docs, and the hand-written struct layouts checked (AVBPrint, the Dolby Vision record,
   AVIOContext on Windows).
5. Its tests on both versions' libraries in CI, then prerelease 3.0.0.

Here:

6. A branch on that prerelease: its own AutoGen calls, the tests, the texts that name FFmpeg 8. CI's in-process jobs and the
   scenedetect comparison on both versions' libraries.
7. The whole comparison: samples, real-world films, ARM, Windows and macOS, FastYuv's bytes, and the weekly
   benchmark before and after.
8. Interlaced 4:2:0 of 486 lines stays as documented (converted whole) unless FFmpeg 9 has settled what it does there
   ([2026-12-25](decisions/2026-12-25-interlaced-field-by-field.md)).
9. FrameReader 3.0.0, then ShotDetector 4.0.0 without the obsolete scenedetect 0.7.1 and 0.7.2 modes, both when the owner
   says so.
