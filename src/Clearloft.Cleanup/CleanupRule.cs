using System.Text.Json.Serialization;

namespace Clearloft.Cleanup;

public enum CleanupRisk
{
    /// <summary>The data is a cache or build output that its owner rebuilds on demand.</summary>
    Safe,

    /// <summary>Often safe, but the user must look first.</summary>
    Review,

    /// <summary>Never delete by hand. The rule explains the right tool.</summary>
    Protected,
}

public enum CleanupAction
{
    /// <summary>Send everything inside the folder to the Recycle Bin, and keep the folder.</summary>
    RecycleContents,

    /// <summary>Send the folder itself to the Recycle Bin.</summary>
    RecycleFolder,

    /// <summary>Send each file found by <see cref="CleanupRule.OldFiles"/> to the Recycle Bin.</summary>
    RecycleFile,

    /// <summary>Clearloft never deletes it. The user follows the advice.</summary>
    Manual,
}

public sealed record CleanupRule
{
    public required string Id { get; init; }

    public required LocalizedText Name { get; init; }

    public required LocalizedText Description { get; init; }

    public CleanupRisk Risk { get; init; }

    public CleanupAction Action { get; init; }

    /// <summary>Folder paths. Environment variables are expanded. A "*" segment matches any one folder.</summary>
    public IReadOnlyList<string> Paths { get; init; } = [];

    /// <summary>Folder names to find anywhere on the disk, outside the catalog's excluded folders.</summary>
    public IReadOnlyList<string> FolderNames { get; init; } = [];

    /// <summary>For <see cref="FolderNames"/>: file patterns that must all exist next to the folder.</summary>
    public IReadOnlyList<string> RequiresAll { get; init; } = [];

    /// <summary>For <see cref="FolderNames"/>: file patterns of which at least one must exist next to the folder.</summary>
    public IReadOnlyList<string> RequiresAny { get; init; } = [];

    /// <summary>
    /// Finds large files not modified for a long time, anywhere outside the catalog's excluded
    /// folders, instead of folders. Uses the large files the scan collected.
    /// </summary>
    public OldFilesCriteria? OldFiles { get; init; }

    /// <summary>What to do instead of, or before, deleting.</summary>
    public LocalizedText? Advice { get; init; }

    [JsonIgnore]
    public bool CanRecycle => Risk != CleanupRisk.Protected && Action != CleanupAction.Manual;
}

public sealed record OldFilesCriteria
{
    /// <summary>Smallest space on disk, in MB.</summary>
    public int MinSizeMB { get; init; } = 100;

    /// <summary>Files modified more recently than this are left out.</summary>
    public int OlderThanDays { get; init; } = 365;

    /// <summary>File name patterns never suggested, such as pagefile.sys or $* (NTFS metadata).</summary>
    public IReadOnlyList<string> ExcludeNames { get; init; } = [];

    /// <summary>
    /// Folders left out for this rule only, on top of the catalog's excluded folders. For example
    /// OneDrive: removing a synced file there removes it from the cloud and every device too.
    /// </summary>
    public IReadOnlyList<string> ExcludeUnder { get; init; } = [];
}

public sealed record RuleCatalog
{
    public int Version { get; init; } = 1;

    /// <summary>Folder-name rules never look inside these folders (apps ship their own node_modules, bin, ...).</summary>
    public IReadOnlyList<string> FolderRulesExcludeUnder { get; init; } = [];

    public IReadOnlyList<CleanupRule> Rules { get; init; } = [];
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(RuleCatalog))]
internal sealed partial class RuleCatalogJsonContext : JsonSerializerContext;
