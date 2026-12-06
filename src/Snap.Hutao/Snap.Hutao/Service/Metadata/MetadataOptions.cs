// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Snap.Hutao.Core;
using System.IO;

namespace Snap.Hutao.Service.Metadata;

[Service(ServiceLifetime.Singleton)]
internal sealed partial class MetadataOptions
{
    public const string RepositoryOverrideSetting = "Snap::Hutao::Git::Repository::Override";

    private const string GitSource = "git";
    private const string AlternateGitSource = "git-fallback";

    private readonly CultureOptions cultureOptions;
    private readonly ILogger<MetadataOptions> logger;
    private readonly JsonSerializerOptions jsonOptions;

    [GeneratedConstructor]
    public partial MetadataOptions(IServiceProvider serviceProvider);

    public string GitDirectory { get => Path.Combine(HutaoRuntime.GetDataRepositoryDirectory(), "Snap.Metadata"); }

    public string AlternateGitDirectory { get => Path.Combine(HutaoRuntime.GetDataRepositoryDirectory(), "Snap.Metadata.Fallback"); }

    public string ArchiveDirectory { get => Path.Combine(HutaoRuntime.GetDataRepositoryDirectory(), "Snap.Metadata.Zip"); }

    private string SourceFile { get => Path.Combine(ArchiveDirectory, "current"); }

    public static bool IsArchiveHash(string? value)
    {
        return value is { Length: 64 } && value.All(static ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

    public string GetLocalizedPath(string directory, string file = "")
    {
        return Path.Combine(directory, "Genshin", cultureOptions.LocaleName, file);
    }

    public async ValueTask<bool> ValidateAsync(string directory, CancellationToken token)
    {
        string localePath = GetLocalizedPath(directory);
        if (!Directory.Exists(localePath))
        {
            return false;
        }

        string path = localePath;
        try
        {
            foreach (MetadataFileStrategy strategy in MetadataFileStrategies.All)
            {
                token.ThrowIfCancellationRequested();
                path = Path.Combine(localePath, strategy.IsScattered ? strategy.Name : $"{strategy.Name}.json");
                string[] files = strategy.IsScattered ? Directory.GetFiles(path, "*.json") : [path];
                if (files.Length == 0)
                {
                    return false;
                }

                foreach (string file in files)
                {
                    path = file;
                    if (!await strategy.ValidateFileAsync(path, jsonOptions, token).ConfigureAwait(false))
                    {
                        logger.LogWarning("Invalid metadata content in {File}.", file);
                        return false;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or NotSupportedException or InvalidOperationException or FormatException)
        {
            logger.LogWarning(ex, "Could not validate metadata at {Path}.", path);
            return false;
        }
        catch (ArgumentException ex)
        {
            logger.LogWarning(ex, "Could not validate metadata at {Path}.", path);
            return false;
        }

        return true;
    }

    public async ValueTask<string?> GetCachedDirectoryAsync(CancellationToken token)
    {
        string? preferred = ReadPreferred();
        foreach (string directory in new[] { preferred, GitDirectory, AlternateGitDirectory }.OfType<string>().Distinct())
        {
            if (await ValidateAsync(directory, token).ConfigureAwait(false))
            {
                return directory;
            }
        }

        return default;
    }

    public void SetPreferred(string directory)
    {
        string source = directory == GitDirectory ? GitSource
            : directory == AlternateGitDirectory ? AlternateGitSource
            : Path.GetFileName(directory);
        Directory.CreateDirectory(ArchiveDirectory);
        string path = Path.Combine(ArchiveDirectory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(path, source);
            File.Move(path, SourceFile, true);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private string? ReadPreferred()
    {
        string source;
        try
        {
            source = File.ReadAllText(SourceFile);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return default;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not read the preferred metadata source marker.");
            return default;
        }

        return source switch
        {
            GitSource => GitDirectory,
            AlternateGitSource => AlternateGitDirectory,
            _ when IsArchiveHash(source) => Path.Combine(ArchiveDirectory, source),
            _ => default,
        };
    }
}
