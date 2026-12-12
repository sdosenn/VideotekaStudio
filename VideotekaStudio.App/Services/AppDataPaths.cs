namespace VideotekaStudio.App.Services;

public static class AppDataPaths
{
    public const string FolderName = "VideotekaStudio";
    private const string LegacyFolderName = "StaxRipOff";

    private static readonly Lazy<string> ConfigDirectory =
        new(() => Resolve(Environment.SpecialFolder.ApplicationData));
    private static readonly Lazy<string> LocalDirectory =
        new(() => Resolve(Environment.SpecialFolder.LocalApplicationData));

    public static string Config => ConfigDirectory.Value;
    public static string LocalData => LocalDirectory.Value;

    // Settings written before the rename live under the old folder name; move them once.
    private static string Resolve(Environment.SpecialFolder folder)
    {
        var root = Environment.GetFolderPath(folder);
        var current = Path.Combine(root, FolderName);
        var legacy = Path.Combine(root, LegacyFolderName);
        try
        {
            if (!Directory.Exists(current) && Directory.Exists(legacy))
                Directory.Move(legacy, current);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Legacy settings could not be moved: {exception.Message}");
        }

        return current;
    }
}
