# Streamed mp4 without faststart: spill only those (2026-10-08)

Question: streamed mp4s with their headers (moov) last can't be read until the whole stream has arrived; how should
`Detect(Stream)` / `DetectStreamAsync` handle them? Choices: spill only those to a temporary file (recommended), spill
every stream (as fast as a file path, but no shots until the stream is in, always disk), or an opt-in option.
Answer: **spill only those**. Detected from the first bytes (an mdat box before the moov); other streams keep streaming.

Since 2026-12-25 (#799) one that can seek isn't spilled when FFmpeg's libraries decode it: it is read in place, as a file.
The temporary file is for a stream that can't seek and for the ffmpeg executable, which reads a pipe.
