namespace VideotekaStudio.App.Models;

public enum AiUpscaleModel { Off, RealEsrganGeneral }
public enum AiUpscaleBackend { Auto, OpenVino, Vulkan }

public sealed record AiUpscaleSettings
{
    public AiUpscaleModel Model { get; init; }
    public AiUpscaleBackend Backend { get; init; }
    public double Strength { get; init; } = .5;
    public int DeviceIndex { get; init; }
    public int TileSize { get; init; } = 192;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Enabled => Model == AiUpscaleModel.RealEsrganGeneral && double.IsFinite(Strength) && Strength > 0;
}
