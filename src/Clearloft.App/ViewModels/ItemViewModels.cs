using System.Globalization;
using Clearloft.Core;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Clearloft.App.ViewModels;

/// <summary>
/// One row of the Largest files list. It copies what it needs from the file: a row can stay across a refresh, and the
/// file holds the whole tree of its scan.
/// </summary>
public sealed partial class LargestFileViewModel(LargestFile file, ItemActionsViewModel actions) : ObservableObject, IItemRow
{
    /// <summary>The query of the Largest files search, for the highlight. Empty when there is none.</summary>
    [ObservableProperty]
    public partial string MatchQuery { get; set; } = string.Empty;

    public long Bytes { get; } = file.Bytes;

    public long AllocatedBytes { get; } = file.AllocatedBytes;

    public DateTime LastWriteTimeUtc { get; } = file.LastWriteTimeUtc;

    public ItemReference Item { get; } = new(file.FullPath, file.AllocatedBytes);

    public bool CanRemove { get; } = actions.CanRemove(file.FullPath);

    public bool CanRefresh => false;

    public string Name { get; } = file.Name;

    public string Folder { get; } = file.Directory.GetFullPath();

    public string AllocatedText { get; } = ByteSize.Format(file.AllocatedBytes);

    public string SizeText { get; } = ByteSize.Format(file.Bytes);

    public string LastWriteText { get; } =
        file.LastWriteTimeUtc.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);

    /// <summary>True when this row already shows these numbers. The caller has compared the path.</summary>
    public bool IsSameAs(LargestFile other) =>
        Bytes == other.Bytes && AllocatedBytes == other.AllocatedBytes && LastWriteTimeUtc == other.LastWriteTimeUtc;
}
