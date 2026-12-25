using FFmpeg.AutoGen;
using FrameReader;

namespace ShotDetector;

/// <summary>
/// Writes FrameReader's decoded frames in exactly the layout ffmpeg's command line sends for a
/// <see cref="FramePipeline"/>: the same swscale conversion (FrameReader's <see cref="BgrConverter"/>: bicubic flag,
/// the frame's colour tags), so the same bytes, without a second process or a pipe. With <paramref name="turn"/>, the
/// converted frame is rotated clockwise by it (90, 180 or 270), as the executable's transpose/hflip,vflip on bgr24 and
/// OpenCV's cv::rotate do. Every frame is converted at <paramref name="size"/>, the stream's size from its headers
/// (OpenCV's buffer, as the executable's scale=): a frame of another size is scaled to it in the same conversion.
/// Without a decoder (null), it writes <see cref="Frame"/>, a frame taken from one (<see cref="FrameDecoder.TakeFrame"/>):
/// the same bytes, on another thread than the decoding one. With <paramref name="byField"/>, frames flagged interlaced
/// are converted field by field, as the executable's scale=interl=-1 (<see cref="VideoReader.ConvertsByField"/>).
/// </summary>
internal sealed unsafe class FrameWriter(FrameDecoder? decoder, (int Width, int Height) size, int turn = 0, bool byField = false) : IDisposable
{
    readonly FrameDecoder? _d = decoder;
    readonly BgrConverter _progressive = decoder is null ? new() { Size = size } : new(decoder) { Size = size };
    readonly BgrConverter? _fields = !byField ? null
        : decoder is null ? new() { Size = size, InterlacedByField = true } : new(decoder) { Size = size, InterlacedByField = true };

    readonly int _turn = turn;
    byte[] _turned = [];
    SwsContext* _toSize;

    /// <summary>The frame written: one taken from the decoder; null: the decoder's current frame.</summary>
    public DecodedFrame? Frame { get; set; }

    /// <summary>The frame's width in pixels.</summary>
    public int Width => Frame?.Width ?? Decoder.Width;

    /// <summary>The frame's height in pixels.</summary>
    public int Height => Frame?.Height ?? Decoder.Height;

    /// <summary>The frame's pixel format name.</summary>
    public string PixelFormat => Frame?.PixelFormat ?? Decoder.PixelFormat;

    /// <summary>Whether the current frame has the stream's size (the YUV pipelines' layout).</summary>
    public bool HasStreamSize => (Width, Height) == size;

    FrameDecoder Decoder => _d ?? throw new InvalidOperationException("No decoder: set Frame.");

    /// <summary>The current frame's converter: field by field where that is asked for and the frame's fields have all their chroma rows.</summary>
    BgrConverter Bgr => _fields is { } fields && VideoReader.FieldsFit(PixelFormat, Height) ? fields : _progressive;

    /// <summary>The whole frame converted (not turned).</summary>
    ReadOnlySpan<byte> Convert(out int stride) => Frame is { } f ? Bgr.Convert(f, out stride) : Bgr.Convert(out stride);

    /// <summary>Only the slices holding <paramref name="rows"/> converted (not turned).</summary>
    ReadOnlySpan<byte> Convert(int[] rows, out int stride) => Frame is { } f ? Bgr.Convert(f, rows, out stride) : Bgr.Convert(rows, out stride);

    /// <summary>The whole converted frame, turned: its bytes and row stride.</summary>
    ReadOnlySpan<byte> Converted(out int stride)
    {
        var bgr = Convert(out int s);
        if (_turn == 0)
        {
            stride = s;
            return bgr;
        }

        // The converter scales every frame to the stream's size: read it at that size, not at the current frame's,
        // which a stream changing size mid-way would make larger than the buffer.
        int w = size.Width, h = size.Height, ow = _turn == 180 ? w : h, oh = _turn == 180 ? h : w;
        if (_turned.Length != ow * oh * 3)
            _turned = new byte[ow * oh * 3];
        fixed (byte* src = bgr)
        {
            fixed (byte* dst = _turned)
            {
                for (int y = 0; y < oh; y++)
                {
                    byte* d = dst + (long)y * ow * 3;
                    for (int x = 0; x < ow; x++, d += 3)
                    {
                        var (sx, sy) = CvResize.TurnedSource(_turn, x, y, w, h);
                        byte* p = src + (long)sy * s + sx * 3;
                        (d[0], d[1], d[2]) = (p[0], p[1], p[2]);
                    }
                }
            }
        }

        stride = ow * 3;
        return _turned;
    }

    /// <summary>
    /// The frame's yuv420p (or, with <paramref name="chroma422"/>, yuv422p; with <paramref name="bytesPerSample"/> 2,
    /// yuv420p10le) planes, packed (Y, then U, then V), as ffmpeg's rawvideo sends them. Not turned: the YUV pipelines
    /// turn after converting (CvResize.ResizeYuv). With <paramref name="rows"/> (luma rows, then the chroma rows of U and
    /// V), only those rows, where the whole frame would have them: the decoder computes no others (row-wise yadif); the
    /// rest of <paramref name="dst"/> keeps what it had.
    /// </summary>
    public void WriteYuv(byte[] dst, bool chroma422, int bytesPerSample = 1, (int[] Luma, int[] Chroma)? rows = null)
    {
        int w = Width, h = Height, cw = (w + 1) / 2, ch = chroma422 ? h : (h + 1) / 2, o = 0;
        for (int p = 0; p < 3; p++)
        {
            int pw = (p == 0 ? w : cw) * bytesPerSample, ph = p == 0 ? h : ch;
            if (rows is { } r)
            {
                var wanted = p == 0 ? r.Luma : r.Chroma;
                if (Frame is { } f)
                {
                    // A taken frame is never deinterlaced row by row (its rows are all there): CopyRows' plain copy.
                    var src = f.GetPlane(p, out int s);
                    foreach (int y in wanted)
                        src.Slice(y * s, pw).CopyTo(dst.AsSpan(o + (y * pw), pw));
                }
                else
                {
                    _d!.CopyRows(p, wanted, dst.AsSpan(o, pw * ph), pw);
                }

                o += pw * ph;
                continue;
            }

            var plane = Frame is { } frame ? frame.GetPlane(p, out int stride) : Decoder.GetPlane(p, out stride);
            for (int y = 0; y < ph; y++, o += pw)
                plane.Slice(y * stride, pw).CopyTo(dst.AsSpan(o));
        }
    }

    /// <summary>
    /// The converted frame resized by <paramref name="resizer"/> (its source the crop at <paramref name="crop"/>), read
    /// straight from the converter's rows: only <paramref name="rows"/> (the crop's, offset) are converted.
    /// </summary>
    public void WriteResized(byte[] dst, CvResize resizer, int[] rows, (int X, int Y) crop)
    {
        // Turned, the rows read are columns of the decoded frame: the whole frame then.
        var bgr = _turn == 0 ? Convert(rows, out int stride) : Converted(out stride);
        resizer.ResizeRows(bgr, stride, crop.X, crop.Y, dst);
    }

    /// <summary>
    /// The converted frame's <paramref name="rows"/> (the resize's source rows, offset by the crop), each the crop's
    /// width, one after another: for <see cref="CvResize.ResizePackedRows"/> on another thread. Only those rows are
    /// converted.
    /// </summary>
    public void WriteRows(byte[] dst, int[] rows, (int X, int Width) crop)
    {
        // Turned, the rows read are columns of the decoded frame: the whole frame then.
        var bgr = _turn == 0 ? Convert(rows, out int stride) : Converted(out stride);
        int n = crop.Width * 3;
        for (int i = 0; i < rows.Length; i++)
            bgr.Slice(rows[i] * stride + crop.X * 3, n).CopyTo(dst.AsSpan(i * n, n));
    }

    /// <summary>The converted frame's crop region, packed BGR (scale,format=bgr24,crop).</summary>
    public void WriteBgr(byte[] dst, (int X, int Y, int Width, int Height) crop)
    {
        var bgr = Converted(out int stride);
        for (int y = 0; y < crop.Height; y++)
            bgr.Slice((crop.Y + y) * stride + crop.X * 3, crop.Width * 3).CopyTo(dst.AsSpan(y * crop.Width * 3));
    }

    /// <summary>The converted frame's crop region scaled to width × height with swscale's bilinear (…,scale=W:H:flags=bilinear).</summary>
    public void WriteScaledBgr(byte[] dst, (int X, int Y, int Width, int Height) crop, int width, int height)
    {
        var converted = Converted(out int stride);
        if (_toSize == null)
        {
            _toSize = ffmpeg.sws_getContext(crop.Width,
                crop.Height,
                AVPixelFormat.AV_PIX_FMT_BGR24,
                width,
                height,
                AVPixelFormat.AV_PIX_FMT_BGR24,
                (int)SwsFlags.SWS_BILINEAR,
                null,
                null,
                null);
            if (_toSize == null)
                throw new ShotDetectionException(ShotDetectionError.DecodeFailed, "Can't set up the scaler.");
        }

        int[] srcStride = [stride, 0, 0, 0];
        fixed (byte* bgr = converted)
        {
            fixed (byte* d = dst)
            {
                byte*[] src = [bgr + crop.Y * stride + crop.X * 3, null, null, null];
                byte*[] dstPlanes = [d, null, null, null];
                int[] dstStride = [width * 3, 0, 0, 0];
                ffmpeg.sws_scale(_toSize, src, srcStride, 0, crop.Height, dstPlanes, dstStride);
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_toSize != null)
        {
            ffmpeg.sws_freeContext(_toSize);
            _toSize = null;
        }

        _progressive.Dispose();
        _fields?.Dispose();
    }
}
