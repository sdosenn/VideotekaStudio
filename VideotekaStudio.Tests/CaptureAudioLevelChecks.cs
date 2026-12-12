using VideotekaStudio.App.Services;

internal static class CaptureAudioLevelChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void Run()
    {
        var samples = new byte[16];
        BitConverter.TryWriteBytes(samples.AsSpan(0), (short)1000);
        BitConverter.TryWriteBytes(samples.AsSpan(2), (short)-16384);
        BitConverter.TryWriteBytes(samples.AsSpan(4), (short)-32768);
        BitConverter.TryWriteBytes(samples.AsSpan(10), (short)8192);
        var levels = LiveAudioLevelMonitor.Peaks(samples);
        Check(levels.Left == 1 && levels.Right == .5, "Input peaks must be measured per interleaved stereo channel, including negative full scale.");
        Check(LiveAudioLevelMonitor.Peaks(new byte[8]) == new CaptureAudioLevels(0, 0) &&
              LiveAudioLevelMonitor.Peaks(samples.AsSpan(0, 3)) == new CaptureAudioLevels(0, 0),
            "Silence and partial sample frames must read as no signal.");
        Check(LiveCaptureSession.ClampInputGain(12) == 12 && LiveCaptureSession.ClampInputGain(40) == 20 &&
              LiveCaptureSession.ClampInputGain(-50) == -36 && LiveCaptureSession.ClampInputGain(double.NaN) == 0,
            "Capture input gain must allow boosting up to +20 dB and reject invalid saved values.");
        Console.WriteLine("PASS: capture input meter peaks per channel, silence handling and boosted input gain range.");
    }
}
