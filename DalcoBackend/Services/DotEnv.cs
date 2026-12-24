namespace DalcoBackend.Services;

/// <summary>
/// Minimal .env loader: KEY=VALUE lines, '#' comments, optional surrounding quotes.
/// Variables already set in the real environment win, so deployments can override the file.
/// Use "__" for nesting, e.g. Jwt__Key maps to configuration key Jwt:Key.
/// </summary>
public static class DotEnv
{
    public static void Load(string fileName = ".env")
    {
        var path = Find(fileName);
        if (path is null)
            return;

        foreach (var rawLine in File.ReadAllLines(path))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            if (line.StartsWith("export "))
                line = line["export ".Length..].TrimStart();

            var separator = line.IndexOf('=');
            if (separator <= 0)
                continue;

            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
                value = value[1..^1];

            if (Environment.GetEnvironmentVariable(key) is null)
                Environment.SetEnvironmentVariable(key, value);
        }
    }

    // Looks in the working directory and its parents, then in the build output folder and its
    // parents (bin/Debug/net10.0 -> project folder), so it works however the app is started.
    private static string? Find(string fileName)
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, fileName);
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        return null;
    }
}
