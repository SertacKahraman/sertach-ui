using System.IO;
using System.Reflection;

namespace SertachUI.Services;

internal static class AppAssetService
{
    private const string LocaleResourcePrefix = "SertachUI.Locales.";

    private static readonly string AppDataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "sertachUI",
        "App");

    public static string LocalesDirectory => Path.Combine(AppDataDirectory, "locales");

    public static void EnsureExtracted()
    {
        Assembly assembly = typeof(AppAssetService).Assembly;
        string[] resources = assembly.GetManifestResourceNames();
        string[] bundledResources = resources
            .Where(name => name.StartsWith(LocaleResourcePrefix, StringComparison.Ordinal))
            .ToArray();
        ShellLogger.Info($"Embedded locale resource count={bundledResources.Length}");
        int extracted = 0;

        foreach (string resourceName in bundledResources)
        {
            string relativePath = resourceName[LocaleResourcePrefix.Length..];
            string destination = Path.GetFullPath(Path.Combine(LocalesDirectory, relativePath));
            string normalizedRoot = Path.GetFullPath(LocalesDirectory) + Path.DirectorySeparatorChar;
            if (!destination.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Bundled asset has an invalid path: {resourceName}");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using Stream source = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidDataException($"Bundled asset could not be opened: {resourceName}");
            using var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.Read);
            source.CopyTo(target);
            extracted++;
        }

        if (extracted == 0)
        {
            throw new InvalidOperationException("Sertach UI's embedded locale files are missing from this executable.");
        }
        ShellLogger.Info($"Extracted {extracted} embedded locale file(s).");
    }
}
