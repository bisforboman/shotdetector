// SPDX-License-Identifier: LGPL-2.1-or-later
// How FFmpeg's libswscale converts interlaced frames (libswscale/graph.c, get_field: a field is every second row of each
// plane, a picture of its own). Copyright (C) 2024 Niklas Haas. Licensed under the GNU Lesser General Public License,
// version 2.1 or (at your option) any later version; see COPYING.LGPL.

using System.Buffers;

namespace ShotDetector.FastYuv;

/// <summary>
/// Interlaced 8-bit 4:2:0 and 4:2:2 → BGR, each field converted on its own as swscale does: by the unscaled converter
/// where the field's height is even, by the scaled path (<paramref name="scaled"/>, set up for fields) where it is odd,
/// which at an odd frame height is one field of the two. In 4:2:0 row y of a field takes the field's chroma row y / 2:
/// rows 0 and 2 of the frame chroma row 0, rows 1 and 3 chroma row 1.
/// </summary>
internal sealed class SwscaleFields(SwscaleYuv420 unscaled, SwscaleYuv420P10? scaled, bool chroma422) : IYuvFrameConverter, IYuvChromaRows
{
    /// <summary>The scaled path when it converts row <paramref name="y"/>: its field's height is odd.</summary>
    SwscaleYuv420P10? Scaled(int height, int y) => ((height + 1 - (y & 1)) >> 1) % 2 != 0 ? scaled : null;

    /// <summary>The chroma row under row <paramref name="y"/> in the unscaled conversion: the field's, y / 2 of it for 4:2:0.</summary>
    int ChromaRow(int y) => chroma422 ? y : (2 * (y >> 2)) + (y & 1);

    /// <inheritdoc/>
    public (int First, int Count) ChromaRows(int width, int height, int chromaHeight, int y) =>
        Scaled(height, y)?.ChromaRows(width, height, chromaHeight, y) ?? (ChromaRow(y), 1);

    /// <inheritdoc/>
    public void RowToBgr(ReadOnlySpan<byte> yuv, int width, int height, int y, ReadOnlySpan<int> cols, Span<byte> bgrRow)
    {
        if (Scaled(height, y) is { } converter)
            converter.RowToBgr(yuv, width, height, y, cols, bgrRow);
        else
            unscaled.RowToBgr(yuv, width, height, chroma422 ? height : (height + 1) / 2, y, ChromaRow(y), cols, bgrRow);
    }

    /// <inheritdoc/>
    public void FrameToBgr(ReadOnlySpan<byte> yuv, int width, int height, ReadOnlySpan<int> rows, ReadOnlySpan<int> cols, Span<byte> bgr)
    {
        byte[] row = ArrayPool<byte>.Shared.Rent(width * 3);
        try
        {
            int o = 0;
            foreach (int y in rows)
            {
                RowToBgr(yuv, width, height, y, cols, row.AsSpan(0, width * 3));
                foreach (int x in cols)
                {
                    (bgr[o], bgr[o + 1], bgr[o + 2]) = (row[x * 3], row[(x * 3) + 1], row[(x * 3) + 2]);
                    o += 3;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(row);
        }
    }
}
