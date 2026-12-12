namespace VideotekaStudio.App.Models;

public sealed record LineTbcSettings
{
    public bool Enabled { get; init; }
    public int MaximumShift { get; init; } = 16;
    public int EdgeSearchWidth { get; init; } = 64;
    public int BlackThreshold { get; init; } = 16;
    public int BottomGuardLines { get; init; } = 12;
}

public sealed record LineTbcStatistics(bool ReferenceLocked, double ReferenceLeft,
    int ReliableLines, int CorrectedLines, int EligibleLines, int MaximumAppliedShift);

public sealed record LineTbcReference(int Width, int Height, double Left, double ActiveWidth);
