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

    public bool IsUsable(string directory)
    {
        foreach (MetadataFileStrategy strategy in MetadataFileStrategies.All)
        {
            if (strategy.IsScattered)
            {
                string path = GetLocalizedPath(directory, strategy.Name);
                if (!Directory.Exists(path) || !Directory.EnumerateFiles(path, "*.json").Any())
                {
                    return false;
                }
            }
            else if (!File.Exists(GetLocalizedPath(directory, $"{strategy.Name}.json")))
            {
                return false;
            }
        }

        return true;
    }

    public string? GetCachedDirectory()
    {
        string? preferred = ReadPreferred();
        foreach (string directory in new[] { preferred, GitDirectory, AlternateGitDirectory }.OfType<string>())
        {
            if (IsUsable(directory))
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
        if (!File.Exists(SourceFile))
        {
            return default;
        }

        string source = File.ReadAllText(SourceFile);
        return source switch
        {
            GitSource => GitDirectory,
            AlternateGitSource => AlternateGitDirectory,
            _ when IsArchiveHash(source) => Path.Combine(ArchiveDirectory, source),
            _ => default,
        };
    }
}
