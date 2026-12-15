using System.Text;
using System.Text.RegularExpressions;

namespace YtMp3.Core;

/// <summary>
/// Produces file names that are safe on Windows, macOS and Linux and in a Content-Disposition header.
/// <see cref="Path.GetInvalidFileNameChars"/> is platform-specific (on Linux only '/' and '\0'),
/// so the Windows rules are applied everywhere: files produced on a Linux server are downloaded to Windows PCs.
/// </summary>
public static partial class FileNameSanitizer
{
    private const string InvalidChars = "<>:\"/\\|?*";

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex("_{2,}")]
    private static partial Regex RepeatedUnderscores();

    /// <summary>Sanitizes a base name (without extension).</summary>
    public static string Sanitize(string? name, string fallback = "audio", int maxLength = 150)
    {
        if (string.IsNullOrWhiteSpace(name))
            return fallback;

        var sb = new StringBuilder(name.Length);
        foreach (var c in name.Normalize(NormalizationForm.FormC))
            sb.Append(char.IsWhiteSpace(c) ? ' ' : char.IsControl(c) || InvalidChars.Contains(c) ? '_' : c);

        var result = Whitespace().Replace(sb.ToString(), " ");
        result = RepeatedUnderscores().Replace(result, "_");
        result = result.Trim(' ', '.', '_');

        if (result.Length > maxLength)
        {
            var cut = char.IsHighSurrogate(result[maxLength - 1]) ? maxLength - 1 : maxLength;
            result = result[..cut].TrimEnd(' ', '.', '_');
        }

        if (result.Length == 0)
            return fallback;

        var stem = result.Split('.', 2)[0];
        if (ReservedNames.Contains(stem))
            result = "_" + result;

        return result;
    }

    /// <summary>Returns "name.ext", or "name (2).ext", "name (3).ext"... if it already exists in <paramref name="directory"/>.</summary>
    public static string GetUniquePath(string directory, string baseName, string extension)
    {
        var path = Path.Combine(directory, $"{baseName}.{extension}");
        for (var i = 2; File.Exists(path); i++)
            path = Path.Combine(directory, $"{baseName} ({i}).{extension}");
        return path;
    }
}
