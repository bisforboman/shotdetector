namespace ShotDetector.Tests;

/// <summary>
/// Timeline.Chapters: scenedetect 0.7.4's save-chapters. The escaped values expected are what its _escape_ffmetadata gives; CI
/// compares whole files (tools/compare-timeline.py).
/// </summary>
public class ChaptersTests
{
    static DetectionResult Shots(string starts, Fps rate) => ShotDetection.LoadScenes(new YuvVideo
    {
        Width = 64,
        Height = 48,
        FrameRate = rate,
        FrameCount = 90,
        Codec = "h264",
    },
        new StringReader("Start Frame\n" + starts));

    // Frame 31 at 30000/1001 is 1034.366... ms: a chapter from 1034 would start on the shot before's last frame. Whole
    // milliseconds stay as they are.
    [Fact]
    public void TimesRoundUpToAMillisecond()
    {
        Assert.Contains("\nSTART=0\nEND=1035\ntitle=Scene 1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=1035\n", Timeline.Chapters(Shots("1\n32\n", new(30000, 1001))));
        Assert.Contains("\nSTART=0\nEND=1240\ntitle=Scene 1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=1240\n", Timeline.Chapters(Shots("1\n32\n", new(25, 1))));
    }

    [Fact]
    public void TheTitleIsATemplate() =>
        Assert.EndsWith("title=2 of stream\\; $SCENE_NUMBER $OTHER\n", Timeline.Chapters(Shots("1\n32\n", new(25, 1)), "$SCENE_NUMBER of ${VIDEO_NAME}; $$SCENE_NUMBER $OTHER"));

    [Theory]
    [InlineData("a=b;c#d", "a\\=b\\;c\\#d")]
    [InlineData("a\\b", "a\\\\b")]
    [InlineData("a\r\nb", "a\\\r\\\nb")]
    [InlineData("end\\", "end\\\\ ")]
    [InlineData("plain $ é", "plain $ é")]
    public void SpecialCharactersAreEscaped(string value, string expected) => Assert.Equal(expected, Timeline.EscapeMetadata(value));
}
