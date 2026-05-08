namespace Google_Drive_CLI_Manager.Services;

/// <summary>
/// Helpers for the local Downloads directory that acts as the sync target.
/// </summary>
public static class LocalFileService
{
    /// <summary>
    /// Returns (and creates if necessary) the Downloads folder that lives next
    /// to the executable.  Keeping it beside the binary makes the tool
    /// self-contained and easy to inspect.
    /// </summary>
    public static string GetDownloadsDirectory()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Downloads");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Returns true when a file with this exact name has already been downloaded.</summary>
    public static bool IsDownloaded(string fileName)
    {
        var path = Path.Combine(GetDownloadsDirectory(), SanitizeFileName(fileName));
        return File.Exists(path);
    }

    /// <summary>
    /// Builds the full local path for a given file name and verifies it stays
    /// inside the Downloads directory, preventing path-traversal attacks where
    /// a Drive file named e.g. "../../evil.exe" could escape the sandbox.
    /// </summary>
    public static string GetLocalPath(string fileName)
    {
        var downloadsDir = GetDownloadsDirectory();
        var sanitized    = SanitizeFileName(fileName);
        var fullPath     = Path.GetFullPath(Path.Combine(downloadsDir, sanitized));

        if (!fullPath.StartsWith(downloadsDir, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Blocked path-traversal attempt for file name: '{fileName}'");

        return fullPath;
    }

    /// <summary>
    /// Strips characters that are illegal in file names on Windows, macOS, and Linux.
    /// Path separator characters (/ and \) are also replaced so a name like
    /// "../../evil" cannot navigate outside the Downloads directory.
    /// </summary>
    public static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars()
                         .Concat(['/', '\\'])
                         .ToHashSet();
        return string.Concat(name.Select(c => invalid.Contains(c) ? '_' : c));
    }
}
