namespace VideotekaStudio.App.Models;

public sealed record MediaInfo(
    string Path,
    string FileName,
    int Width,
    int Height,
    double FramesPerSecond,
    double DurationSeconds,
    string VideoCodec,
    string FieldOrder,
    string AudioDescription,
    bool HasVideoStream = true);
