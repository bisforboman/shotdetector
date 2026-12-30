### New

- `--save-chapters <file>` and `Timeline.Chapters`: scenedetect 0.7.4's `save-chapters`, a chapter per shot in FFmpeg's
  metadata format, byte-identical, to add to the video without re-encoding (`ffmpeg -i video.mp4 -i chapters.txt
  -map_chapters 1 -codec copy out.mp4`). `--chapter-title`, or the config file's `[save-chapters] title`, sets the titles
  (issue #795).
