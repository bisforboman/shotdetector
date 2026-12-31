# The x64 binaries and AVX2 (2026-12-31)

net11.yml's first run showed the linux-x64 `shotdetect` binary (Native AOT) slower than the JIT build on small films,
and compiling it for `x86-64-v3` (AVX2) took about 20% off a 426x240 clip. A binary compiled so doesn't start on a
processor without AVX2 (Intel before 2013, some later Atoms and Celerons).

## Question, choices and answer

**Should the released x64 binaries need AVX2?**

- **Try the hot loops first (recommended)**: speed up only what is slow, and keep a binary that starts everywhere.
- **AVX2 only**: a build setting; drops older processors for the binaries.
- **Leave as is.**

**Answer (the owner, 2026-12-31): the hot loops first.** It was enough: the binary that starts everywhere is now as fast
as the AVX2-only one, so that isn't needed.

## Why it was slow

Compiled for any x64 processor, Native AOT:

- makes `Avx2.IsSupported` and `Vector256.IsHardwareAccelerated` false, on every processor: it asks for AVX2 at run time
  only when the whole binary is compiled for AVX. So HSV took its scalar loop, the largest part of our own work.
- does ask at run time for SSSE3 and SSE4.1 where code names them (`Ssse3.IsSupported`, `Sse41.IsSupported`), but
  compiles the portable operations that need them (`Vector128.Shuffle` of bytes, `*` on 32-bit lanes) without them, as
  slow calls or emulation. FastYuv's conversion was up to 8 times slower than under the JIT for that alone.

So an x64 path that matters has a 128-bit version, and names SSSE3's and SSE4.1's instructions instead of using the
portable operation: `Hsv.Convert128`, `BgrVectors.Pick` and `Multiply`. The resize's vertical pass
(`CvResize.VResizeSse2`, 16-bit lanes as OpenCV's) and the frame difference (`AbsDiffSumSse2`, psadbw) need only SSE2 and
are at least as fast as the AVX2 loops they replaced, so the JIT takes them too.
