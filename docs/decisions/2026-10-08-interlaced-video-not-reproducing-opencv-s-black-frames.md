# Interlaced video: not reproducing OpenCV's black frames (2026-10-08)

Found by the broadcast samples (issue #42): on interlaced video, opencv-python 5.0.0.93's FFmpeg 8 swscale refuses
the conversion ("Cannot convert interlaced to progressive frames or vice versa") and OpenCV returns the same nearly
black image (min 0, max 97, mean 0.0) for every frame; ffmpeg decodes the same files correctly. Progressive video is
pixel-identical. Reproducing it would mean analysing black frames, so ShotDetector reads the real ones: a documented
difference (README), compared informationally in CI with deinterlacing off and exactly with Auto against a lossless
yadif copy. Decided during unattended work (the user was away), as the only sensible behaviour; open to revisit.

Confirmed by the owner on 2026-10-31
([2026-10-31-interlaced-real-frames-confirmed.md](2026-10-31-interlaced-real-frames-confirmed.md)).

Since 2026-12-25 ([2026-12-25-interlaced-field-by-field.md](2026-12-25-interlaced-field-by-field.md)) the 0.7.4 mode converts
interlaced frames field by field, as OpenCV 5.1 does, and CI compares them exactly.
