namespace S3Explorer.Core;

public static class LocalPaths
{
    private static readonly HashSet<char> Invalid = [.. Path.GetInvalidFileNameChars(), '<', '>', ':', '"', '\\', '|', '?', '*'];
    private static readonly HashSet<string> Reserved = new(
        [.. Enumerable.Range(1, 9).SelectMany(i => new[] { $"COM{i}", $"LPT{i}" }), "CON", "PRN", "AUX", "NUL"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Maps an object key to a path that is always inside <paramref name="root"/>.</summary>
    public static string ForKey(string root, string relativeKey)
    {
        var parts = relativeKey.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Clean).ToArray();
        if (parts.Length == 0) throw new ArgumentException("The key has no file name.", nameof(relativeKey));
        var fullRoot = Path.GetFullPath(root);
        if (!Path.EndsInDirectorySeparator(fullRoot)) fullRoot += Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine([fullRoot, .. parts]));
        if (!full.StartsWith(fullRoot, StringComparison.Ordinal))
            throw new InvalidOperationException("The key points outside the download folder.");
        return full;
    }

    // Also turns "." and ".." into underscores, because trailing dots are replaced.
    private static string Clean(string segment)
    {
        var s = new string(segment.Select(c => Invalid.Contains(c) || c < ' ' ? '_' : c).ToArray());
        s = s.TrimEnd('.', ' ').PadRight(s.Length, '_');
        return Reserved.Contains(s.Split('.')[0]) ? "_" + s : s;
    }

    /// <summary>Moves a finished download into place without replacing an existing file.</summary>
    public static string MoveWithoutOverwrite(string source, string target)
    {
        var folder = Path.GetDirectoryName(target)!;
        var name = Path.GetFileNameWithoutExtension(target);
        var ext = Path.GetExtension(target);
        for (var i = 0; ; i++)
        {
            var candidate = i == 0 ? target : Path.Combine(folder, $"{name} ({i}){ext}");
            if (File.Exists(candidate) || Directory.Exists(candidate)) continue;
            try { File.Move(source, candidate, overwrite: false); return candidate; }
            catch (IOException) when (File.Exists(candidate)) { /* another download took the name */ }
        }
    }
}
