using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using Microsoft.UI.Xaml;

namespace WiiUDownloader;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class Regions
{
    public const int Japan = 1, Usa = 2, Europe = 4, All = Japan | Usa | Europe;

    public static string Format(int mask)
    {
        var names = new List<string>();
        if ((mask & Usa) != 0) names.Add("USA");
        if ((mask & Europe) != 0) names.Add("Europe");
        if ((mask & Japan) != 0) names.Add("Japan");
        return names.Count switch { 0 => "Unknown", 3 => "All", _ => string.Join("/", names) };
    }
}

public static class Format
{
    public static string Bytes(double bytes)
    {
        if (bytes < 1000) return $"{bytes:0} B";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var i = 0;
        while (bytes >= 1000 && i < units.Length - 1) { bytes /= 1000; i++; }
        return $"{bytes:0.00} {units[i]}";
    }

    public static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        if (t.TotalMinutes < 1) return $"{t.Seconds}s";
        if (t.TotalHours < 1) return $"{t.Minutes}m {t.Seconds:00}s";
        return $"{(int)t.TotalHours}h {t.Minutes:00}m";
    }
}

public sealed class Title : Observable
{
    [JsonPropertyName("tid")] public string Tid { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("region")] public int Region { get; set; }
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";
    [JsonPropertyName("category")] public int Category { get; set; }

    [JsonIgnore] public string RegionText => Regions.Format(Region);

    // Screen readers announce list rows through ToString.
    public override string ToString() => $"{Name}, {Kind}, {RegionText}";

    private bool _queued;
    [JsonIgnore]
    public bool Queued
    {
        get => _queued;
        set { _queued = value; Raise(); Raise(nameof(QueuedMark)); }
    }

    [JsonIgnore] public string QueuedMark => Queued ? "" : "";

    private string? _searchName;
    [JsonIgnore] public string SearchName => _searchName ??= Search.Normalize(Name);
}

public sealed class QueueItem : Observable
{
    public const int Latest = -1;

    public required Title Title { get; init; }

    private int _version = Latest;
    public int Version
    {
        get => _version;
        set { _version = value; Raise(); Raise(nameof(Detail)); }
    }

    private ulong? _size;
    public ulong? Size
    {
        get => _size;
        set { _size = value; Raise(); Raise(nameof(Detail)); }
    }

    private string _sizeStatus = "";
    public string SizeStatus
    {
        get => _sizeStatus;
        set { _sizeStatus = value; Raise(); Raise(nameof(Detail)); }
    }

    private string _state = "";
    public string State
    {
        get => _state;
        set { _state = value; Raise(); Raise(nameof(Detail)); }
    }

    public string Name => Title.Name;
    public override string ToString() => $"{Name}, {Detail}";

    public string Detail
    {
        get
        {
            var parts = new List<string>
            {
                Title.Kind,
                Title.RegionText,
                Version < 0 ? "latest" : $"v{Version}",
            };
            if (Size is { } size) parts.Add(Format.Bytes(size));
            else if (SizeStatus.Length > 0) parts.Add(SizeStatus);
            if (State.Length > 0) parts.Add(State);
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>Token-wise subsequence matching, as in the original app.</summary>
public static class Search
{
    public static string Normalize(string text)
    {
        var chars = text.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ').ToArray();
        return string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public static bool Matches(string query, Title title)
    {
        if (query.Length == 0) return true;
        if (title.Tid.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        var wanted = Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (wanted.Length == 0) return false;
        var tokens = title.SearchName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return wanted.All(w => tokens.Any(t => Subsequence(w, t)));
    }

    private static bool Subsequence(string needle, string hay)
    {
        var i = 0;
        foreach (var c in hay)
            if (i < needle.Length && needle[i] == c) i++;
        return i == needle.Length;
    }
}

public sealed record RunError(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("tid")] string Tid,
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("errorType")] string ErrorType,
    [property: JsonPropertyName("error")] string Error);

public sealed record RunResult(
    [property: JsonPropertyName("errors")] List<RunError> Errors,
    [property: JsonPropertyName("cancelled")] bool Cancelled);

public sealed class FileNode : Observable
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    public bool IsFolder { get; init; }
    public bool Shared { get; init; }
    public int Depth { get; init; }
    public ulong Size { get; set; }
    public FileNode? Parent { get; init; }
    public List<FileNode> Children { get; } = [];

    private bool? _checked = false;
    public bool? Checked
    {
        get => _checked;
        set { if (_checked != value) { _checked = value; Raise(); } }
    }

    private bool _expanded;
    public bool Expanded
    {
        get => _expanded;
        set { _expanded = value; Raise(); Raise(nameof(Chevron)); }
    }

    public Thickness Indent => new(Depth * 20, 0, 0, 0);
    public string Chevron => !IsFolder ? "" : Expanded ? "" : "";
    public bool Selectable => !Shared;
    public string SizeText => Shared ? "shared" : Format.Bytes(Size);
}
