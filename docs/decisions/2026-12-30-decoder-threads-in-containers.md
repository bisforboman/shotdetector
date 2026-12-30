# The default decoder threads in containers (2026-12-30)

### Question

Issue #811: with `DecodeThreads` unset, a job that requests 2 CPUs on an 8-CPU node, without a CPU limit, decodes 1080p
h264 with 16 threads, because `Environment.ProcessorCount` is the node's. Its table compares 16 threads with 4, 2 and 1,
not with 8, so it doesn't say what doubling the count
([2026-10-31](2026-10-31-sequential-decoder-threads-remeasure.md)) costs by itself. What should happen?

### Choices

1. **Document it**: the memory per thread, and that the count follows the node. *Recommended.*
2. **Document and remeasure** the CPU count against twice the count, peak memory included.
3. **Drop the doubling.**
4. **A memory-aware option** that picks the count.

### Answer

**2** (the owner, 2026-12-30).

### Measured

In-process, h264, adaptive, on a 4-CPU x64 cloud machine; rounds interleaved, wall and CPU the minimum, peak memory
(resident) the median. Every output identical.

| Video | CPUs | Threads | Wall | CPU | Peak |
|---|---|---|---|---|---|
| Sintel trailer, 1920x1080, sequential (9 rounds) | 4 | 4 | 2.07 s | 6.15 s | 156 MiB |
| | 4 | 8 | 2.07 s | 6.39 s | 183 MiB |
| The same (4 rounds) | 2 | 2 | 3.46 s | 6.22 s | 144 MiB |
| | 2 | 4 | 3.34 s | 6.21 s | 157 MiB |
| | 2 | 8 | 3.45 s | 6.33 s | 184 MiB |
| | 2 | 16 | 3.58 s | 6.66 s | 228 MiB |
| Tears of Steel, 150 s, 1280x534, sequential (7 rounds) | 4 | 4 | 3.29 s | 8.98 s | 106 MiB |
| | 4 | 8 | 3.18 s | 8.90 s | 115 MiB |
| The same, `--parallel` (5 rounds) | 4 | 4 | 3.42 s | 9.23 s | 121 MiB |
| | 4 | 8 | 3.23 s | 9.14 s | 135 MiB |

A thread costs 6-7 MB at 1080p here and in the issue's table, and about 25 MB at 2160p by the issue's. Not measured: 8
threads against 16 on 8 CPUs, HEVC, the executable's memory, ARM.

### Does the doubling stay?

1. **Keep it**: gain and cost are both small. *Recommended.*
2. **Drop it at 1080p**, where this measurement shows no gain.
3. **Drop it everywhere.**

**1, keep it** (the owner, 2026-12-30). The containers' problem is the node's count, which the documentation of
`DecodeThreads` and the README now cover.
