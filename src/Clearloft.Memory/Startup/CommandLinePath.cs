namespace Clearloft.Memory.Startup;

/// <summary>Finds the program in a <c>Run</c> command line.</summary>
public static class CommandLinePath
{
    private const char Quote = '"';
    private const string ExeSuffix = ".exe";

    /// <summary>
    /// Expands environment variables. A quoted first token is the path. Otherwise the shortest prefix that ends in
    /// <c>.exe</c> and that <paramref name="fileExists"/> accepts is the path, then the first token.
    /// </summary>
    public static string? Executable(string command, Func<string, bool> fileExists)
    {
        var text = Environment.ExpandEnvironmentVariables(command).Trim();
        if (text.Length == 0)
        {
            return null;
        }

        if (text[0] == Quote)
        {
            var end = text.IndexOf(Quote, 1);
            var quoted = (end < 0 ? text[1..] : text[1..end]).Trim();
            return quoted.Length == 0 ? null : quoted;
        }

        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != ' ' && i != text.Length - 1)
            {
                continue;
            }

            var prefix = text[..(text[i] == ' ' ? i : i + 1)];
            if (prefix.EndsWith(ExeSuffix, StringComparison.OrdinalIgnoreCase) && fileExists(prefix))
            {
                return prefix;
            }
        }

        var space = text.IndexOf(' ');
        return space < 0 ? text : text[..space];
    }
}
