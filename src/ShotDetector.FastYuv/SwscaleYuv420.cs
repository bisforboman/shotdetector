// SPDX-License-Identifier: LGPL-2.1-or-later
// Port of FFmpeg libswscale's yuv420p and yuv422p -> BGR24 conversion (libswscale/yuv2rgb.c,
// libswscale/x86/yuv2rgb.c, libswscale/x86/yuv_2_rgb.asm). Copyright (C) 2001-2007 Michael Niedermayer,
// (C) 2009-2010 Konstantin Shishkov. Licensed under the GNU Lesser General Public License,
// version 2.1 or (at your option) any later version; see COPYING.LGPL.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ShotDetector.FastYuv;

/// <summary>
/// yuv420p → BGR exactly as OpenCV gets it from swscale: for even-height yuv420p at the same size,
/// swscale uses its unscaled converter, on x86 ff_yuv_420_bgr24_ssse3 (libswscale/x86/yuv_2_rgb.asm),
/// with coefficients from ff_yuv2rgb_c_init_tables for the video's colour matrix and range. Chroma is
/// not interpolated: each 2x2 block shares one U and V. Verified against ffmpeg for all 2^24
/// (Y, U, V) and every supported matrix and range.
/// Lets ffmpeg skip colour conversion and lets ShotDetector convert only the pixels cv2.resize reads:
/// pass an instance as <see cref="DetectionOptions.Yuv420Converter"/>.
/// It converts yuv422p (and yuvj422p) as well (<see cref="IYuv422Converter"/>): swscale takes the same converter for
/// even-height yuv422p, the same function on x86, reading chroma row y rather than y / 2 (YUV2RGB_LOOP's vshift).
/// And 10-bit 4:2:0, yuv420p10le (<see cref="IYuv420P10Converter"/>): swscale scales that one (no unscaled converter),
/// so the port follows x86's scaled path, its MMXEXT vertical scaler and output, for even widths.
/// </summary>
public sealed partial class SwscaleYuv420 : IYuv420Converter, IYuv422Converter, IYuv420P10Converter, IYuvOddHeightConverter, IYuvInterlacedConverter, IYuvChromaRows
{
    /// <summary>ff_yuv2rgb_coeffs (crv, cbu, cgu, cgv), indexed by AVColorSpace.</summary>
    internal static readonly int[][] Coeffs =
    [
        [104597, 132201, 25675, 53279], // 0 no sequence_display_extension
        [117489, 138438, 13975, 34925], // 1 BT.709
        [104597, 132201, 25675, 53279], // 2 unspecified
        [104597, 132201, 25675, 53279], // 3 reserved
        [104448, 132798, 24759, 53109], // 4 FCC
        [104597, 132201, 25675, 53279], // 5 BT.470BG / BT.601-625
        [104597, 132201, 25675, 53279], // 6 SMPTE 170M / BT.601-525
        [117579, 136230, 16907, 35559], // 7 SMPTE 240M
        [0, 0, 0, 0],                   // 8 YCgCo (not supported)
        [110013, 140363, 12277, 42626], // 9 BT.2020 non-constant
        [110013, 140363, 12277, 42626], // 10 BT.2020 constant
    ];

    /// <summary>ffprobe's color_space names → AVColorSpace.</summary>
    internal static readonly Dictionary<string, int> ColorSpaces = new()
    {
        ["bt709"] = 1,
        ["unknown"] = 2,
        [""] = 2,
        ["fcc"] = 4,
        ["bt470bg"] = 5,
        ["smpte170m"] = 6,
        ["smpte240m"] = 7,
        ["bt2020nc"] = 9,
        ["bt2020c"] = 10,
    };

    // Each term of the asm is a 16-bit multiply-high of one shifted input, so precompute them per value.
    readonly int[] _yTerm = new int[256], _ubTerm = new int[256], _ugTerm = new int[256], _vrTerm = new int[256], _vgTerm = new int[256];

    const int ClipOffset = 1024;
    static readonly byte[] Clip = Enumerable.Range(-ClipOffset, 2 * ClipOffset).Select(v => (byte)Math.Clamp(v, 0, 255)).ToArray();

    /// <summary>BT.601, limited range: what swscale uses for untagged video.</summary>
    public SwscaleYuv420() : this(5, fullRange: false)
    {
    }

    SwscaleYuv420(int colorSpace, bool fullRange)
    {
        // ff_yuv2rgb_c_init_tables with brightness 0, contrast and saturation 1 (1 << 16).
        var t = Coeffs[colorSpace];
        long crv = t[0], cbu = t[1], cgu = -t[2], cgv = -t[3], cy = 1 << 16, oy = 0;
        if (!fullRange)
        {
            cy = cy * 255 / 219;
            oy = 16 << 16;
        }
        else
        {
            crv = crv * 224 / 255;
            cbu = cbu * 224 / 255;
            cgu = cgu * 224 / 255;
            cgv = cgv * 224 / 255;
        }

        int yCoeff = RoundToInt16(cy * (1 << 13)), yOffset = RoundToInt16(oy * (1 << 3));
        int vrCoeff = RoundToInt16(crv * (1 << 13)), ubCoeff = RoundToInt16(cbu * (1 << 13));
        int ugCoeff = RoundToInt16(cgu * (1 << 13)), vgCoeff = RoundToInt16(cgv * (1 << 13));
        for (int i = 0; i < 256; i++)
        {
            int y = (short)((i << 3) - yOffset), c = Sat16((i << 3) - 1024);
            _yTerm[i] = MulHi(y, yCoeff);
            _ubTerm[i] = MulHi(c, ubCoeff);
            _ugTerm[i] = MulHi(c, ugCoeff);
            _vrTerm[i] = MulHi(c, vrCoeff);
            _vgTerm[i] = MulHi(c, vgCoeff);
        }

        _vectorTerms = new(yCoeff, yOffset, ubCoeff, ugCoeff, vrCoeff, vgCoeff);
    }

    /// <inheritdoc/>
    public IYuv420Converter? ForColor(string colorSpace, bool fullRange) =>
        ColorSpaces.TryGetValue(colorSpace, out int cs) ? new SwscaleYuv420(cs, fullRange) : null;

    /// <inheritdoc/>
    IYuv422Converter? IYuv422Converter.ForColor(string colorSpace, bool fullRange) =>
        ColorSpaces.TryGetValue(colorSpace, out int cs) ? new SwscaleYuv420(cs, fullRange) : null;

    internal static int RoundToInt16(long f) => (short)Math.Clamp((f + (1 << 15)) >> 16, -0x8000, 0x7FFF);

    static int Sat16(int v) => Math.Clamp(v, short.MinValue, short.MaxValue);

    static int MulHi(int a, int b) => (short)a * (short)b >> 16; // pmulhw

    /// <inheritdoc/>
    public void RowToBgr(ReadOnlySpan<byte> yuv, int width, int height, int y, ReadOnlySpan<int> cols, Span<byte> bgrRow) =>
        RowToBgr(yuv, width, height, (height + 1) / 2, y, y >> 1, cols, bgrRow);

    /// <inheritdoc/>
    // 4:2:2: a chroma row for every row (vshift 0 in YUV2RGB_LOOP); the rest is the 4:2:0 conversion.
    void IYuv422Converter.RowToBgr(ReadOnlySpan<byte> yuv, int width, int height, int y, ReadOnlySpan<int> cols, Span<byte> bgrRow) =>
        RowToBgr(yuv, width, height, height, y, y, cols, bgrRow);

    /// <inheritdoc/>
    IYuv420P10Converter? IYuv420P10Converter.ForVideo(string colorSpace, bool fullRange, string? chromaLocation, int width, int height) =>
        SwscaleYuv420P10.For(colorSpace, fullRange, chromaLocation, width, height);

    /// <inheritdoc/>
    // swscale's scaled path, as for 10-bit: the 10-bit port on the 8-bit samples (see SwscaleYuv420P10).
    IYuvFrameConverter? IYuvOddHeightConverter.ForOddHeight(string pixelFormat, string colorSpace, bool fullRange, string? chromaLocation, int width, int height) =>
        height % 2 == 0 || pixelFormat is not ("yuv420p" or "yuvj420p" or "yuv422p" or "yuvj422p")
            ? null
            : SwscaleYuv420P10.For(colorSpace, fullRange, chromaLocation, width, height, eightBit: true, chroma422: pixelFormat is "yuv422p" or "yuvj422p");

    /// <inheritdoc/>
    // 10-bit: every field scaled. 8-bit: a field of an even height by the unscaled converter, one of an odd height scaled.
    IYuvFrameConverter? IYuvInterlacedConverter.ForInterlaced(string pixelFormat, string colorSpace, bool fullRange, string? chromaLocation, int width, int height)
    {
        bool tenBit = pixelFormat == "yuv420p10le", chroma422 = pixelFormat is "yuv422p" or "yuvj422p";
        if (!(tenBit || chroma422 || pixelFormat is "yuv420p" or "yuvj420p") || height < 2 || !ColorSpaces.TryGetValue(colorSpace, out int cs))
            return null;

        // 4:2:0 of a height of 4n + 2: the bottom field lacks its last chroma row (swscale refuses, or reads past the plane).
        if (!chroma422 && height % 4 == 2)
            return null;
        SwscaleYuv420P10? scaled = null;
        if (tenBit || height % 4 != 0)
        {
            scaled = SwscaleYuv420P10.For(colorSpace, fullRange, chromaLocation, width, height, eightBit: !tenBit, chroma422, byField: true);
            if (scaled is null || tenBit || height % 4 == 2)
                return scaled;
        }

        return new SwscaleFields(new SwscaleYuv420(cs, fullRange), scaled, chroma422);
    }

    SwscaleYuv420P10? _untagged10;

    /// <inheritdoc/>
    // Untagged 10-bit (BT.601, limited range, centred chroma), set up for the frame's size on first use.
    void IYuv420P10Converter.RowToBgr(ReadOnlySpan<byte> yuv, int width, int height, int y, ReadOnlySpan<int> cols, Span<byte> bgrRow) =>
        (_untagged10 ??= SwscaleYuv420P10.Untagged(width, height)).RowToBgr(yuv, width, height, y, cols, bgrRow);

    /// <inheritdoc/>
    // 8-bit: the one chroma row RowToBgr reads, y / 2 for 4:2:0 and y for 4:2:2 (no vertical interpolation). 10-bit
    // conversions are ForVideo's, which say their own.
    public (int First, int Count) ChromaRows(int width, int height, int chromaHeight, int y) =>
        (chromaHeight == height ? y : y >> 1, 1);

    /// <summary>Converts <paramref name="cols"/> of row <paramref name="y"/> with the chroma in row <paramref name="chromaRow"/> of planes <paramref name="chromaHeight"/> rows high.</summary>
    internal void RowToBgr(ReadOnlySpan<byte> yuv, int width, int height, int chromaHeight, int y, int chromaRow, ReadOnlySpan<int> cols, Span<byte> bgrRow)
    {
        int chromaWidth = (width + 1) / 2, chromaSize = chromaWidth * chromaHeight;
        var luma = yuv.Slice(y * width, width);
        var u = yuv.Slice(width * height + chromaRow * chromaWidth, chromaWidth);
        var v = yuv.Slice(width * height + chromaSize + chromaRow * chromaWidth, chromaWidth);

        // The asm saturates to 16 bits after each add, but every term here is within ±300, so
        // saturation never triggers and plain adds are exact; the final clamp to 0..255 is a lookup.
        // One range check per pixel (a column the row has, a pixel bgrRow has) instead of one per access: the tables
        // take any byte, and Clip any sum of three terms.
        var row = new Planes(luma, u, v, bgrRow, this);
        if (Vectorized && bgrRow.Length >= width * 3 && DenseEnough(cols) && PlanFor(cols, width) is { HasBlocks: true } plan)
        {
            // Blocks of 16 pixels that the columns fill enough, with vectors, and the plan's other columns.
            Planes.ByPlan(row, plan, _vectorTerms);
            return;
        }

        Planes.Pixels(row, cols, Math.Min(width, bgrRow.Length / 3));
    }

    /// <summary>One row's planes and the converter's tables, read without range checks (callers check the column).</summary>
    private readonly ref partial struct Planes(ReadOnlySpan<byte> luma, ReadOnlySpan<byte> u, ReadOnlySpan<byte> v, Span<byte> bgr, SwscaleYuv420 c)
    {
        readonly ref byte _luma = ref MemoryMarshal.GetReference(luma), _u = ref MemoryMarshal.GetReference(u), _v = ref MemoryMarshal.GetReference(v);
        readonly ref byte _bgr = ref MemoryMarshal.GetReference(bgr), _clip = ref MemoryMarshal.GetArrayDataReference(Clip);
        readonly ref int _y = ref MemoryMarshal.GetArrayDataReference(c._yTerm), _ub = ref MemoryMarshal.GetArrayDataReference(c._ubTerm);
        readonly ref int _ug = ref MemoryMarshal.GetArrayDataReference(c._ugTerm), _vr = ref MemoryMarshal.GetArrayDataReference(c._vrTerm);
        readonly ref int _vg = ref MemoryMarshal.GetArrayDataReference(c._vgTerm);

        /// <summary>The pixels at <paramref name="cols"/> (each below <paramref name="limit"/>, the pixels both the row and bgr have).</summary>
        // Not inlined, so its profile (tiered PGO) is its own: inlined into RowToBgr after a narrow video, whose plans
        // never come here, it ran markedly slower for a wider video in the same process.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Pixels(Planes row, ReadOnlySpan<int> cols, int limit)
        {
            foreach (int x in cols)
            {
                if ((uint)x >= (uint)limit)
                    throw new ArgumentOutOfRangeException(nameof(cols), x, "a column outside the row");
                row.Pixel(x);
            }
        }

        /// <summary>Pixel x (0 &lt;= x &lt; the row's width and bgr's pixels) to BGR.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Pixel(int x)
        {
            int yy = Unsafe.Add(ref _y, Unsafe.Add(ref _luma, x)) + ClipOffset;
            int cu = Unsafe.Add(ref _u, x >> 1), cv = Unsafe.Add(ref _v, x >> 1);
            ref byte o = ref Unsafe.Add(ref _bgr, x * 3);
            o = Unsafe.Add(ref _clip, Unsafe.Add(ref _ub, cu) + yy);
            Unsafe.Add(ref o, 1) = Unsafe.Add(ref _clip, Unsafe.Add(ref _ug, cu) + Unsafe.Add(ref _vg, cv) + yy);
            Unsafe.Add(ref o, 2) = Unsafe.Add(ref _clip, Unsafe.Add(ref _vr, cv) + yy);
        }
    }
}
