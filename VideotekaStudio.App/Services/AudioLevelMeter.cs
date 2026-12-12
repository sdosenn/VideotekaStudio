namespace VideotekaStudio.App.Services;

internal static class AudioLevelMeter
{
    internal static double Decibels(double amplitude) => double.IsFinite(amplitude) && amplitude > 0 ? 20 * Math.Log10(amplitude) : double.NegativeInfinity;
    internal static double Position(double amplitude) => Math.Clamp((Decibels(amplitude) + 60) / 60, 0, 1);
    internal static string Color(double amplitude) => amplitude >= 1 ? "#E45B55" : Decibels(amplitude) >= -6 ? "#E7BC57" : "#65C984";
    internal static string Label(double amplitude) => Decibels(amplitude) is var db && double.IsFinite(db) && db > -80 ? $"{db:+0.0;-0.0;0.0}" : "−∞";
}
