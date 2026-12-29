using Avalonia.Platform.Storage;

namespace CADViewer.App;

internal static class StartupFileResolver
{
    public static readonly string[] SupportedExtensions =
    [
        ".step", ".stp",
        ".igs", ".iges",
        ".brep", ".brp",
        ".stl",
        ".obj",
        ".gltf", ".glb"
    ];

    public static bool IsSupportedModelExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var ext = Path.GetExtension(path);
        return SupportedExtensions.Any(e => ext.Equals(e, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsStepExtension(string? path) => IsSupportedModelExtension(path);

    public static string? NormalizeCandidatePath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var candidate = raw.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(candidate)) return null;

        // Ignore OS/CLI option flags such as macOS "-psn_0_12345"
        if (candidate.StartsWith('-')) return null;

        if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            candidate = uri.LocalPath;
        }

        try
        {
            return Path.GetFullPath(candidate);
        }
        catch
        {
            return null;
        }
    }

    public static IReadOnlyList<string> ExtractFromCommandLineArgs(string[]? args)
    {
        if (args is null || args.Length == 0) return [];

        var results = new List<string>();
        var seen = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        foreach (var arg in args)
        {
            var path = NormalizeCandidatePath(arg);
            if (path is null) continue;

            // Accept existing files or explicit supported model paths (so missing paths still surface an error)
            if (File.Exists(path) || IsSupportedModelExtension(path))
            {
                if (seen.Add(path))
                {
                    results.Add(path);
                }
            }
        }

        return results;
    }

    public static IReadOnlyList<string> ExtractFromStorageItems(IEnumerable<IStorageItem>? items, bool supportedOnly = false)
    {
        if (items is null) return [];

        var results = new List<string>();
        var seen = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        foreach (var item in items)
        {
            var localPath = item.TryGetLocalPath();
            var path = NormalizeCandidatePath(localPath ?? item.Path?.ToString());
            if (path is null) continue;

            if (supportedOnly && !IsSupportedModelExtension(path)) continue;

            if (seen.Add(path))
            {
                results.Add(path);
            }
        }

        return results;
    }
}
