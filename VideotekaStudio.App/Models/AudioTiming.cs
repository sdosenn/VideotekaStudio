namespace VideotekaStudio.App.Models;

public static class AudioTiming
{
    public static double SourcePosition(double videoPosition, double videoIn, double audioIn,
        bool linked, int shiftMilliseconds) =>
        (linked ? videoPosition : audioIn + videoPosition - videoIn) - shiftMilliseconds / 1000d;

    public static double SourceStart(bool linked, double audioIn) => linked ? 0 : audioIn;

    public static double SourceEnd(bool linked, double audioOut, double mediaDuration) =>
        linked ? mediaDuration : audioOut;
}
