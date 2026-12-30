# Moving to FFmpeg 9's libraries

Status: proposed (2026-12-30), waiting for the owner's choices below. No migration code yet. The backlog's FFmpeg 9 row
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

## What users lose

With only FFmpeg 8's shared libraries installed, `Auto` falls back to the ffmpeg executable: the same results, slower, and
an error where there is no executable. `--decoder inprocess` stops with an error. Anyone using FrameReader.Native, the
CLI tool or the release binaries gets the new libraries with the update and notices nothing. The executable keeps
working with FFmpeg 8 and 9.

## Choices

1. **Move, support both, or stay?**
   - *Move everything to 9* (recommended): one set of bindings and one native build.
   - Support 8 and 9: the source compiles against both bindings, but they lay structs out differently, so it takes two
     builds of FrameReader, picked at run time, each tested. A permanent cost for people who install FFmpeg 8 themselves.
   - Stay on 8.1: nothing breaks and results stay identical, but the CVEs without an 8.1 fix stay.
2. **Versions?**
   - *FrameReader 3.0.0 and ShotDetector 4.0.0* (recommended). FrameReader needs its major: released ShotDetectors accept
     FrameReader up to 3.0, so a 2.x on FFmpeg 9 could be installed under them and break them. ShotDetector 4.0 because
     system FFmpeg 8 stops loading, and its own FrameReader and FFmpeg.AutoGen ranges move to new majors. The obsolete
     scenedetect 0.7.1 and 0.7.2 modes and other `[Obsolete]` members can then go, as their messages promise.
   - ShotDetector 3.33.0 on FrameReader 3.0.0: no major for users of the CLI, but a breaking change in a minor.

## Steps

In FrameReader (its own repository):

1. Run its CVE check against the FFmpeg 9 release to be used, and compare it with 8.1.4's. If 9 closes few of them, come
   back to choice 1 before going on.
2. The native build on FFmpeg 9 for all five platforms, with the libraries' new names (avcodec 63, avformat 63,
   avutil 61, swscale 10, swresample 7, avfilter 12).
3. FFmpeg.AutoGen `[9.0.1.1, 10.0.0)`, the `tls_verify` fix, the PNG and Widevine differences, the tests above, the library versions in
   error messages and docs, and the hand-written struct layouts checked (AVBPrint, the Dolby Vision record,
   AVIOContext on Windows).
4. Prerelease 3.0.0.

Here:

5. A branch on that prerelease: AutoGen's range, the tests, the texts that name FFmpeg 8. CI's in-process jobs on 9.0,
   and one job kept on an FFmpeg 8 executable, which stays supported.
6. The whole comparison: samples, real-world films, ARM, Windows and macOS, FastYuv's bytes, and the weekly
   benchmark before and after.
7. Interlaced 4:2:0 of 486 lines stays as documented (converted whole) unless FFmpeg 9 has settled what it does there
   ([2026-12-25](decisions/2026-12-25-interlaced-field-by-field.md)).
8. FrameReader 3.0.0, then ShotDetector's release, both when the owner says so.
