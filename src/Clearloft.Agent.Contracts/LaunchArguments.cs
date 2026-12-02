using System.Text;

namespace Clearloft.Agent.Contracts;

/// <summary>
/// The command line that a leak notice starts, and its parsing. Split follows the rules of
/// CommandLineToArgvW for the arguments part, in C#, so tests can run it.
/// </summary>
public static class LaunchArguments
{
    /// <summary>Command-line option: open the Memory view on this app id.</summary>
    public const string Memory = "--memory";

    /// <summary>The arguments that open the Memory view on <paramref name="appId"/>.</summary>
    public static string ForMemory(string appId)
    {
        var builder = new StringBuilder(Memory).Append(" \"");
        int backslashes = 0;
        foreach (char c in appId)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                // Double the backslashes before a quote, then escape the quote.
                builder.Append('\\', (backslashes * 2) + 1).Append('"');
            }
            else
            {
                builder.Append('\\', backslashes).Append(c);
            }

            backslashes = 0;
        }

        // Backslashes before the closing quote must not escape it.
        return builder.Append('\\', backslashes * 2).Append('"').ToString();
    }

    /// <summary>The value after <see cref="Memory"/>, or null.</summary>
    public static string? MemoryAppId(IReadOnlyList<string> arguments)
    {
        for (int i = 0; i + 1 < arguments.Count; i++)
        {
            if (string.Equals(arguments[i], Memory, StringComparison.OrdinalIgnoreCase))
            {
                return arguments[i + 1];
            }
        }

        return null;
    }

    /// <summary>
    /// The arguments without a first token that is the program path. A redirected activation carries the
    /// program path first; the first launch does not (its caller skips it), so both get the same shape.
    /// </summary>
    public static IReadOnlyList<string> WithoutProgram(IReadOnlyList<string> arguments, string? programPath) =>
        arguments.Count > 0 && programPath is not null
            && string.Equals(arguments[0], programPath, StringComparison.OrdinalIgnoreCase)
            ? arguments.Skip(1).ToList()
            : arguments;

    /// <summary>Splits an arguments string (without the program name) like CommandLineToArgvW.</summary>
    public static IReadOnlyList<string> Split(string commandLine)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;
        bool inArgument = false;
        int i = 0;
        while (i < commandLine.Length)
        {
            char c = commandLine[i];
            if (c == '\\')
            {
                int start = i;
                while (i < commandLine.Length && commandLine[i] == '\\')
                {
                    i++;
                }

                int count = i - start;
                inArgument = true;
                if (i < commandLine.Length && commandLine[i] == '"')
                {
                    current.Append('\\', count / 2);
                    if (count % 2 == 1)
                    {
                        current.Append('"');
                        i++;
                    }
                }
                else
                {
                    current.Append('\\', count);
                }

                continue;
            }

            if (c == '"')
            {
                inArgument = true;
                if (inQuotes && i + 1 < commandLine.Length && commandLine[i + 1] == '"')
                {
                    current.Append('"');
                    i += 2;
                    continue;
                }

                inQuotes = !inQuotes;
            }
            else if (!inQuotes && (c == ' ' || c == '\t'))
            {
                if (inArgument)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    inArgument = false;
                }
            }
            else
            {
                current.Append(c);
                inArgument = true;
            }

            i++;
        }

        if (inArgument)
        {
            result.Add(current.ToString());
        }

        return result;
    }
}
