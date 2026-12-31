# Moving to FFmpeg 9's libraries

Status: waiting (the owner, 2026-12-31): we stay on FFmpeg 8.1 until it stops getting security fixes, scenedetect's frames
from OpenCV start to differ from ours, or users ask for a system FFmpeg 9 in-process. If it is picked up, the way is the one
decided on 2026-12-30: FFmpeg 8 and 9 both, as FrameReader 3.0.0 and ShotDetector 4.0.0
([decision](decisions/2026-12-30-ffmpeg-8-and-9.md)). The backlogs of both repositories have a row under Waiting.

## Why move

- The trigger from [2026-10-09](decisions/2026-10-09-ffmpeg-9-s-libraries.md) has fired: opencv-python 5.1.0.95 bundles
  FFmpeg 9 (libavcodec 63) on Linux and Windows, so scenedetect's frames come from it.
- Results are not the reason. CI compares FFmpeg 8.1's libraries with scenedetect on OpenCV 5.1 and they are identical.
- Nor is security, today: the next section.
- A system FFmpeg 9 would load in-process. Today it is only used through its executable.

## The CVE count

2026-12-31, FrameReader's tools/native_cves.py on the NVD's FFmpeg entries, beside FrameReader's triage of the high and
critical ones (its tools/native_cves_not_affected.json):

| FFmpeg | CVEs listed | High or critical | of those, fixed in 8.1.x by a backport | of those, in parts our build leaves out |
|---|---|---|---|---|
| 8.1.4 (ours) | 202 | 56 | 41 | 15 |
| 9.0.2 | 195 | 55 | 39 | 15 |
| 9.0.3 | 74 | 23 | 13 | 10 |
| 9.1 | 28 | 10 | not looked at | not looked at |

- The NVD records no 8.1.x backports, so its list for 8.1.4 is far too long: **none of the 56 reaches FrameReader's build.**
  Of the medium and low ones two do (CVE-2026-125224 and 125243), which FrameReader's backlog handles with FFmpeg 8.1.5 or a
  patch.
- 9.0.2's remaining one (CVE-2026-125248) is in a Vulkan encoder. 9.0.3 has no CVE listed that 8.1.4 lacks.
- The 13 listed against 9.0.3 are fixed in 8.1.4. Whether 9.0.x has the same backports was not checked: do so before
  shipping any 9.0.x.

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
| 4 (rotated video to PNG) | FrameReader left the display matrix on the frame it had turned, and FFmpeg 9's PNG encoder writes it as an Exif orientation (104 bytes), so viewers would turn the picture twice | fixed in FrameReader (its #108, after 2.29.0); with it all four pass |
| 1 (HLS over https) | **a behaviour change**: FFmpeg 9 checks every https connection, and a caller's `tls_verify=0` no longer reaches a playlist's segments (ffmpeg's own command line fails the same way) | FrameReader passes the caller's value on |
| 1 (Widevine DASH) | not encryption: FFmpeg 9 trims the padding of the last AAC packet of a plain MP4 (204 samples, not 1,024) but not of a fragmented one, and the test compares one of each; ffmpeg alone gives the same difference | the test's comparison; the release notes, as audio read from such an MP4 ends sooner |
| 1 (`bitrate.mkv`) | fails on 8.1 here too: the known x264 variation | none |

Not tried: Windows, macOS, ARM, musl, our own native build on FFmpeg 9, Native AOT, the hash detector against
scenedetect, chunked runs on the real-world films, speed.

## What changes for users

In-process decoding keeps working with a system FFmpeg 8 and starts working with a system FFmpeg 9. FrameReader.Native, the
CLI tool and the release binaries move to FFmpeg 9 (assumed: shipping both would double their size). The executable keeps working with either.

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

1. The CVE count again for the FFmpeg 9 release to be used, with each one 8.1.x has fixed looked up in that release's
   history.
2. A prototype of the two ways above, trimmed and Native AOT included; the owner chooses.
3. The native build on FFmpeg 9 for all five platforms, with the libraries' new names (avcodec 63, avformat 63,
   avutil 61, swscale 10, swresample 7, avfilter 12).
4. The chosen way, the `tls_verify` fix, the tests above (the Widevine one included), the library versions in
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
