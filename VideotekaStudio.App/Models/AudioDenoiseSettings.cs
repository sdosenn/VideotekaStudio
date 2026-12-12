namespace VideotekaStudio.App.Models;

public enum AudioDenoiseMethod { Spectral, UvrDenoiseDebleed }

public sealed record AudioDenoiseSettings
{
    public bool Enabled { get; init; }
    public AudioDenoiseMethod Method { get; init; }
    public double ReductionDb { get; init; } = 12;
    public double Sensitivity { get; init; } = 6;
    public int SmoothingBins { get; init; } = 3;
    public double[]? NoisePower { get; init; }
    public double ProfileStart { get; init; }
    public double ProfileDuration { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasProfile => NoisePower is { Length: 2050 } && NoisePower.All(value => double.IsFinite(value) && value >= 0);
}
