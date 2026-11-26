using System.Text.Json;
using System.Text.Json.Serialization;

namespace WiiUDownloader;

/// <summary>Same file and keys as the original app, so settings carry over.</summary>
public sealed class Config
{
    [JsonPropertyName("darkMode")] public bool DarkMode { get; set; } =
        Microsoft.UI.Xaml.Application.Current.RequestedTheme == Microsoft.UI.Xaml.ApplicationTheme.Dark;
    [JsonPropertyName("decryptContents")] public bool DecryptContents { get; set; }
    [JsonPropertyName("deleteEncryptedContents")] public bool DeleteEncryptedContents { get; set; }
    [JsonPropertyName("decryptOutputPath")] public string DecryptOutputPath { get; set; } = "";
    [JsonPropertyName("continueOnError")] public bool ContinueOnError { get; set; } = true;
    [JsonPropertyName("suggestRelatedContent")] public bool SuggestRelatedContent { get; set; } = true;
    [JsonPropertyName("selectedRegion")] public int SelectedRegion { get; set; } = Regions.All;
    [JsonPropertyName("didInitialSetup")] public bool DidInitialSetup { get; set; }
    [JsonPropertyName("lastSelectedPath")] public string LastSelectedPath { get; set; } = "";
    [JsonPropertyName("rememberLastPath")] public bool RememberLastPath { get; set; }
    [JsonPropertyName("getSizeOnQueue")] public bool GetSizeOnQueue { get; set; } = true;
}

public sealed record SavedQueueEntry(
    [property: JsonPropertyName("tid")] string Tid,
    [property: JsonPropertyName("version")] int Version);

public static class Store
{
    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WiiUDownloader");

    private static string ConfigPath => Path.Combine(Folder, "config.json");
    private static string QueuePath => Path.Combine(Folder, "queue.json");

    public static Config LoadConfig()
    {
        var config = Read<Config>(ConfigPath) ?? new Config();
        if (config.SelectedRegion is < 1 or > Regions.All) config.SelectedRegion = Regions.All;
        return config;
    }

    public static void SaveConfig(Config config) => Write(ConfigPath, config);

    public static List<SavedQueueEntry> LoadQueue() => Read<List<SavedQueueEntry>>(QueuePath) ?? [];

    public static void SaveQueue(IEnumerable<QueueItem> queue) =>
        Write(QueuePath, queue.Select(q => new SavedQueueEntry(q.Title.Tid, q.Version)).ToList());

    private static T? Read<T>(string path) where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Written to a temporary file first so a crash cannot truncate the original.
    private static void Write<T>(string path, T value)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(e);
        }
    }
}
