using System.Diagnostics;

namespace Clearloft.Tests;

/// <summary>A temporary folder tree that deletes itself.</summary>
internal sealed class TempTree : IDisposable
{
    public TempTree()
    {
        Root = Path.Combine(Path.GetTempPath(), "ClearloftTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string Folder(string relativePath)
    {
        string path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(path);
        return path;
    }

    public string File(string relativePath, int bytes)
    {
        string path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    /// <summary>
    /// Creates a file with its exact path. Without the \\?\ form, Windows drops a dot or a space at the end of a name.
    /// </summary>
    public void ExactFile(string relativePath, int bytes)
    {
        string path = ExactRoot + @"\" + relativePath;
        Directory.CreateDirectory(path[..path.LastIndexOf('\\')]);
        System.IO.File.WriteAllBytes(path, new byte[bytes]);
    }

    private string ExactRoot => @"\\?\" + Root;

    /// <summary>Creates an NTFS junction. Junctions do not need administrator rights.</summary>
    public void Junction(string relativeLink, string relativeTarget)
    {
        string link = Path.Combine(Root, relativeLink);
        string target = Path.Combine(Root, relativeTarget);
        using Process process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    public void Dispose()
    {
        try
        {
            // The exact form, or a folder whose name ends in a dot or a space would stay.
            Directory.Delete(ExactRoot, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: the OS cleans the temp folder later.
        }
    }
}
