### New

- `DetectionOptions.CodecOptions`: FFmpeg decoder options passed to the video's decoder, in-process and with the
  executable, for callers who accept inexact decoding (`skip_loop_filter` = `all`, `lowres`, `skip_frame`). Results can
  then differ from PySceneDetect's, which `DetectionResult.Warnings` says; a name the decoder doesn't have is an
  `ArgumentException` (issue #810).
- `DecodeThreads` and the README say what a decoder thread costs in memory, and that in a container without a CPU limit
  the default follows the node's CPUs, not the container's request (issue #811). The default is unchanged.
