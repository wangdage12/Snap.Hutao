using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;

namespace Snap.Hutao.Service.Yae;

[Service(ServiceLifetime.Singleton)]
internal sealed partial class YaeStandaloneLauncher
{
    private const string DownloadUrl = "https://htcdn.wdg12.work/tools/Yae/Yae.exe";

    private const string ExpectedSha256 = "";

    private readonly IHttpClientFactory httpClientFactory;
    private readonly ILogger<YaeStandaloneLauncher> logger;

    [GeneratedConstructor]
    public partial YaeStandaloneLauncher(IServiceProvider serviceProvider);
    // 默认通过CDN下，失败以后由上级打开发布页让用户自己下
    public async ValueTask<bool> TryLaunchAsync()
    {
        string? executablePath = null;
        try
        {
            using HttpClient client = httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(60);
            client.MaxResponseContentBufferSize = 16 * 1024 * 1024;
            using HttpResponseMessage response = await client.GetAsync(DownloadUrl).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            byte[] executable = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            // if (Convert.ToHexString(SHA256.HashData(executable)) != ExpectedSha256)
            // {
            //     throw new InvalidDataException("The Yae executable does not match the official release checksum.");
            // }

            DirectoryInfo directory = Directory.CreateTempSubdirectory("SnapHutao-Yae-");
            executablePath = Path.Combine(directory.FullName, "Yae.exe");
            await File.WriteAllBytesAsync(executablePath, executable).ConfigureAwait(false);

            ProcessStartInfo startInfo = new()
            {
                FileName = executablePath,
                WorkingDirectory = directory.FullName,
                UseShellExecute = true,
                Verb = "runas",
            };

            Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start Yae.");
            _ = CleanUpAfterExitAsync(process, executablePath);
            executablePath = null;
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not download or start standalone Yae.");
            return false;
        }
        finally
        {
            if (executablePath is not null)
            {
                DeleteTemporaryExecutable(executablePath);
            }
        }
    }

    private async Task CleanUpAfterExitAsync(Process process, string executablePath)
    {
        try
        {
            using (process)
            {
                await process.WaitForExitAsync().ConfigureAwait(false);
            }

            DeleteTemporaryExecutable(executablePath);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not wait for standalone Yae to exit.");
        }
    }

    private void DeleteTemporaryExecutable(string executablePath)
    {
        try
        {
            File.Delete(executablePath);
            string directory = Path.GetDirectoryName(executablePath)!;
            if (!Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Could not remove the temporary Yae executable.");
        }
    }
}
