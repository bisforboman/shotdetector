# Decoder options passed through (2026-12-30)

### Question

Issue #810 asks for `DetectionOptions` to pass FFmpeg decoder options to the decoder, as FrameReader's `CodecOptions`
does, mainly `skip_loop_filter` for cheaper h264 and HEVC decoding. [2026-10-27-fast-mode.md](2026-10-27-fast-mode.md)
measured that one: 10-17% faster, with false cuts on some files. What should happen?

### Choices

1. **Reply, keep as Maybe**: the measurements on the issue, the pass-through as a Maybe row. *Recommended.*
2. **Build the pass-through**: `DetectionOptions.CodecOptions` on both decoding paths, documented as inexact, with a
   warning in the result.
3. **Build `skip_loop_filter` only**: one named option.
4. **Decline and close.**

### Answer

**2, build the pass-through** (the owner, 2026-12-30).

### How it works

- In-process, FrameReader's `FrameDecoderOptions.CodecOptions`; with the executable, options before `-i`. Both give the
  same frames (checked with `skip_loop_filter`, `skip_frame`, `lowres` and `idct`, on h264 and MPEG-2, MPEG-PS included).
- The caller's `idct` replaces ours (`VideoReader.IdctOptions`).
- ffmpeg's command line takes any name it knows as its own option (`ss` seeks), so names are checked against libavcodec's
  video decoding options in `ffmpeg -h full`. A name another decoder has passes that check; ffmpeg then warns that it
  wasn't used, and the run ends with the same `ArgumentException` as in-process.
- `threads` and `max_pixels` are refused, as in FrameReader.
- A value the decoder can't parse is a `ShotDetectionException` (DecodeFailed) with the executable; in-process it is
  FrameReader's error for a decoder that doesn't open.
- Options that drop frames or change their size need nothing more: frames are labelled by their packets, and a frame of
  another size is scaled to the stream's, as for damaged files and resolution changes.
- Not in `ScoreRange`'s fingerprint: frames from the caller aren't decoded here, so it is ignored there, as
  `DecodeThreads` is.
- No CLI option: the issue asks for the library's.
