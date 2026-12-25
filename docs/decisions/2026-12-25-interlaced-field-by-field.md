# Interlaced video: field by field, as OpenCV 5.1 converts it (2026-12-25)

opencv-python 5.0.0.93 (FFmpeg 8) gave scenedetect the same nearly black image for every interlaced frame
([2026-10-08](2026-10-08-interlaced-video-not-reproducing-opencv-s-black-frames.md)). 5.1.0.95 bundles FFmpeg 9, whose swscale
converts a frame flagged interlaced as two pictures, its fields. Where swscale interpolates or repeats chroma rows, a
field's own rows give other pixels than the whole frame's: in all 4:2:0, and in 4:2:2 where swscale scales. ShotDetector
converted whole frames, so stats, and now and then a cut, differed from scenedetect's on most interlaced H.264 and MPEG-2.

## Questions, choices and answers

**Should ShotDetector follow, and in which modes?** (the owner, 2026-12-24). **Answer: match in the 0.7.4 mode.**

- **Match in the 0.7.4 mode**, the default: exactness first, and 0.7.4 is the release whose CI pin is OpenCV 5.1. 0.7.3's and
  older modes keep their results. *Recommended, chosen.*
- A mode of its own, or an option: no change in default results, but the default would differ from scenedetect's.
- Leave it, documented as a difference.

**Which release?** 3.31.0 was merged and waiting for approval, with the 0.7.4 mode in it. **Answer (the owner, 2026-12-25): hold
3.31.0 and put this in it**, so the 0.7.4 mode never ships with other results on interlaced video.

**FrameReader 2.28.0 has `BgrConverter.InterlacedByField`, but nothing that says whether a frame is flagged interlaced**, which
FastYuv, converting the planes itself, needs in-process. **Answer (the owner, 2026-12-25): release FrameReader 2.29.0** with
`FrameDecoder.Interlaced`, and 3.31.0 waits for it; not 3.31.0 on 2.28.0 with that path as a gap.

## 4:2:0 of a height of 4n + 2

Decided while building it, open to revisit. At 486 lines, say, the chroma has 243 rows: 122 for the top field and 121 for the
bottom one, whose 243 rows need 122. FFmpeg 9 (and 8.1.3) reads the row past the end of the chroma plane, whatever is
in memory there; 8.1.4 refuses the conversion. Our in-process libraries are 8.1.4's, so ShotDetector converts such frames whole, on
every path: the same results on all of them, and a documented difference from scenedetect (README). 480, 576 and 1080
lines, and odd heights, aren't affected.

## How it works

- `VideoReader.ConvertsByField`: the 0.7.4 mode, not deinterlaced. Each frame goes by its own flag, as in OpenCV.
- The executable: the scale filter's `interl=-1` (fields where the frame is flagged). In-process: FrameReader's
  `InterlacedByField`. FastYuv: `IYuvInterlacedConverter`, each field by swscale's unscaled converter where the field's
  height is even and its scaled path where it is odd (so at an odd frame height, one of each); through the executable the
  flag comes from showinfo's line.
- Frames from the caller: `YuvFrame.Interlaced`, which until now only yadif read.

Checked against scenedetect 0.7.4 with OpenCV 5.1.0.95: every detector, stats included, through both decoders, with and without
FastYuv, on 4:2:0 and 4:2:2 in 8 and 10 bits, at even and odd heights. CI compares `samples/interlaced/` and the AVC-Intra and
ProRes clips exactly; `InterlacedTests` compares the pixels with ffmpeg's `interl=-1`.
