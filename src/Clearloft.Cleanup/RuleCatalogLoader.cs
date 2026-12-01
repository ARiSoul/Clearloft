using System.Text.Json;

namespace Clearloft.Cleanup;

public interface IRuleCatalogSource
{
    /// <exception cref="InvalidDataException">The catalog is not valid.</exception>
    /// <exception cref="IOException">The catalog cannot be read.</exception>
    RuleCatalog Load();
}

/// <summary>Reads rules.json next to the executable on every call, so edits apply to the next analysis.</summary>
public sealed class DefaultRuleCatalogSource : IRuleCatalogSource
{
    public RuleCatalog Load() => RuleCatalogLoader.LoadDefault();
}

public static class RuleCatalogLoader
{
    public const string DefaultFileName = "rules.json";

    public static RuleCatalog LoadDefault() =>
        LoadFile(Path.Combine(AppContext.BaseDirectory, DefaultFileName));

    public static RuleCatalog LoadFile(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Load(stream);
    }

    /// <exception cref="InvalidDataException">The catalog is not valid.</exception>
    public static RuleCatalog Load(Stream json)
    {
        RuleCatalog? catalog;
        try
        {
            catalog = JsonSerializer.Deserialize(json, RuleCatalogJsonContext.Default.RuleCatalog);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The rule catalog is not valid JSON: {ex.Message}", ex);
        }

        if (catalog is null)
        {
            throw new InvalidDataException("The rule catalog is empty.");
        }

        Validate(catalog);
        return catalog;
    }

    private static void Validate(RuleCatalog catalog)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CleanupRule rule in catalog.Rules)
        {
            if (!ids.Add(rule.Id))
            {
                throw new InvalidDataException($"Rule id '{rule.Id}' is used more than once.");
            }

            if (rule.Paths.Count == 0 && rule.FolderNames.Count == 0 && rule.OldFiles is null)
            {
                throw new InvalidDataException($"Rule '{rule.Id}' needs paths, folder names or old-file criteria.");
            }

            if ((rule.Action == CleanupAction.RecycleFile) != (rule.OldFiles is not null && rule.Action != CleanupAction.Manual))
            {
                throw new InvalidDataException($"Rule '{rule.Id}': RecycleFile goes with oldFiles, and oldFiles with RecycleFile or Manual.");
            }

            if (rule.OldFiles is { } old && (old.MinSizeMB < 1 || old.OlderThanDays < 1))
            {
                throw new InvalidDataException($"Rule '{rule.Id}': oldFiles needs a size and an age of at least 1.");
            }

            if (rule.Risk == CleanupRisk.Protected && rule.Action != CleanupAction.Manual)
            {
                throw new InvalidDataException($"Rule '{rule.Id}' is protected, so its action must be Manual.");
            }

            if (rule.Name.IsEmpty || rule.Description.IsEmpty)
            {
                throw new InvalidDataException($"Rule '{rule.Id}' needs a name and a description.");
            }

            if (rule.Action == CleanupAction.Manual && (rule.Advice is null || rule.Advice.IsEmpty))
            {
                throw new InvalidDataException($"Rule '{rule.Id}' is manual, so it needs advice.");
            }

            if (rule.FolderNames.Count > 0 && rule.Action == CleanupAction.RecycleFolder &&
                rule.RequiresAll.Count == 0 && rule.RequiresAny.Count == 0 && rule.Risk == CleanupRisk.Safe)
            {
                // Generic names like "bin" match far too much without a project file next to them.
                bool generic = rule.FolderNames.Any(static n => n is "bin" or "obj" or "target" or "build" or "dist" or "out");
                if (generic)
                {
                    throw new InvalidDataException($"Rule '{rule.Id}' matches a generic folder name without any requirement.");
                }
            }
        }
    }
}
