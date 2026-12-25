namespace ShotDetector;

/// <summary>
/// Converts frames flagged interlaced to BGR field by field, exactly as OpenCV 5.1 gets them from FFmpeg 9 (swscale) on
/// x86: each field is a picture of its own, its chroma taken from its own rows, so 4:2:0 (yuv420p, yuvj420p,
/// yuv420p10le) comes out differently than as a progressive frame, and so does 8-bit 4:2:2 whose fields have an odd height
/// (yuv422p, yuvj422p). The pipeline uses it for such frames from scenedetect 0.7.4's mode on
/// (<see cref="PySceneDetectVersion.V0_7_4"/>), when the object given as <see cref="DetectionOptions.Yuv420Converter"/>
/// implements it; without it, a file's interlaced frames take the normal path (FFmpeg's conversion), and interlaced frames
/// from the caller are refused.
/// The ShotDetector.FastYuv package (LGPL) provides one: SwscaleYuv420 implements it.
/// </summary>
public interface IYuvInterlacedConverter
{
    /// <summary>
    /// A converter of interlaced frames of this layout (<paramref name="pixelFormat"/>, FFmpeg's name), size and colour
    /// metadata, or null if it isn't supported. <paramref name="colorSpace"/> is ffprobe's color_space; full range means a
    /// yuvj format or color_range "pc"; <paramref name="chromaLocation"/> is ffprobe's chroma_location (null when
    /// unspecified: center). The frames it takes are whole (both fields' rows in turn), as every converter's. It
    /// implements <see cref="IYuvChromaRows"/> too.
    /// </summary>
    IYuvFrameConverter? ForInterlaced(string pixelFormat, string colorSpace, bool fullRange, string? chromaLocation, int width, int height);
}
