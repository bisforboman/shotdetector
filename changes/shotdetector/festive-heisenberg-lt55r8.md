### Faster

- `Detect(Stream)`, `DetectAsync(Stream)` and `DetectStreamAsync(Stream)` read an mp4 with its headers last (no
  faststart) in place when the stream can seek (a `FileStream`, a `MemoryStream`, a seekable blob stream) and FFmpeg's
  libraries decode it: no temporary copy of the video, and the first shots come without waiting for one, with the same
  results. A stream that can't seek, and the ffmpeg executable, still need the copy (#799).
