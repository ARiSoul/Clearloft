using System.Text.Json;
using System.Text.Json.Serialization;

namespace Clearloft.Memory.Focus;

/// <summary>The original memory priority of one process that focus mode changed.</summary>
public sealed record FocusJournalEntry(int Id, long CreateTime, int Priority);

/// <summary>Keeps the original priorities, so they can be restored after a crash.</summary>
public interface IFocusJournalStore
{
    /// <summary>The saved entries, or an empty list when there is no journal or it cannot be read.</summary>
    IReadOnlyList<FocusJournalEntry> Load();

    /// <summary>Replaces the saved entries.</summary>
    void Save(IReadOnlyList<FocusJournalEntry> entries);

    /// <summary>Removes the journal. Does nothing when there is none.</summary>
    void Delete();

    /// <summary>True when a journal exists.</summary>
    bool Exists { get; }
}

/// <summary>The journal as <c>focus.json</c> in a folder. A save writes a temporary file, then moves it over the old one.</summary>
public sealed class FocusJournalFile(string folder) : IFocusJournalStore
{
    public const string FileName = "focus.json";

    private readonly string path = Path.Combine(folder, FileName);

    private string TempPath => path + ".tmp";

    public bool Exists => File.Exists(path);

    /// <summary>The error of the last save that failed; null after a save that succeeded.</summary>
    public Exception? LastSaveError { get; private set; }

    public IReadOnlyList<FocusJournalEntry> Load()
    {
        try
        {
            if (File.Exists(path))
            {
                using FileStream stream = File.OpenRead(path);
                return JsonSerializer.Deserialize(stream, FocusJournalJsonContext.Default.ListFocusJournalEntry) ?? [];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // A broken journal loads as empty: there is nothing safe to restore from it.
        }

        return [];
    }

    public void Save(IReadOnlyList<FocusJournalEntry> entries)
    {
        try
        {
            Directory.CreateDirectory(folder);
            using (FileStream stream = File.Create(TempPath))
            {
                JsonSerializer.Serialize(stream, new List<FocusJournalEntry>(entries), FocusJournalJsonContext.Default.ListFocusJournalEntry);
            }

            File.Move(TempPath, path, overwrite: true);
            LastSaveError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not saved: focus mode still works, but a crash cannot be undone at the next start.
            LastSaveError = ex;
        }
    }

    public void Delete()
    {
        try
        {
            File.Delete(path);
            File.Delete(TempPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left behind: the next start restores it again, which does no harm.
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(List<FocusJournalEntry>))]
internal sealed partial class FocusJournalJsonContext : JsonSerializerContext;
