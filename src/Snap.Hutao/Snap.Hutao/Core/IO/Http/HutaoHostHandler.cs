using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Snap.Hutao.Core.IO.Http;

internal sealed class HutaoHosts
{
    // API的客户端容错机制，配置主要API和备用API
    // 在预期的设计中，备用API的数据库是只读的，无法修改数据
    public const int TimeoutSeconds = 10;
    public const string Primary = "https://htserver.wdg12.work";
    public const string ApiRoot = Primary + "/api";

    // Trusted HTTPS origins only. Read requests can contain the user's access token.
    private static readonly string[] BackupApiHosts = [];

    public static readonly HutaoHosts Shared = new(BackupApiHosts);

    private readonly Lock gate = new();
    private readonly Uri[] hosts;
    private readonly int[] successes;
    private int failures;
    private int preferred;

    public HutaoHosts(string[] backupApiHosts)
    {
        hosts = [new Uri(Primary), .. backupApiHosts
            .Select(static address => Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) ? uri : null)
            .OfType<Uri>()
            .Where(static uri => uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0
                && uri.PathAndQuery == "/" && uri.Fragment.Length == 0 && uri.GetLeftPart(UriPartial.Authority) != Primary)
            .Distinct().Take(3)];
        successes = new int[hosts.Length];
    }

    public static TimeSpan RequestBudget => TimeSpan.FromSeconds((Shared.hosts.Length * TimeoutSeconds) + 1);

    public int Count => hosts.Length;

    public int Preferred => Volatile.Read(ref preferred);

    public Uri GetUri(int index, Uri original)
    {
        return index == 0 ? original : new Uri(hosts[index].GetLeftPart(UriPartial.Authority) + original.PathAndQuery);
    }

    public void Report(int index, bool success)
    {
        lock (gate)
        {
            if (index == 0)
            {
                if (success)
                {
                    failures = 0;
                    Array.Clear(successes);
                    Volatile.Write(ref preferred, 0);
                }
                else
                {
                    failures++;
                }
            }
            else if (!success)
            {
                successes[index] = 0;
                if (preferred == index)
                {
                    Volatile.Write(ref preferred, 0);
                }
            }
            else if (++successes[index] >= 3 && failures > 3)
            {
                Volatile.Write(ref preferred, index);
            }
        }
    }
}

internal sealed class HutaoHostHandler(HutaoHosts hosts) : DelegatingHandler
{
    private const long MaxBufferedContent = 64L * 1024 * 1024;

    // Metadata range retries resume on the next origin after an interrupted stream.
    internal static readonly HttpRequestOptionsKey<int> DownloadHost = new("HutaoDownloadHost");

    internal static bool Handles(Uri? uri)
    {
        return uri is not null && uri.GetLeftPart(UriPartial.Authority) == HutaoHosts.Primary;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is not { } original || !Handles(original))
        {
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }

        bool read = IsRead(request.Method, original.AbsolutePath);
        int count = read ? hosts.Count : 1;
        bool download = request.Options.TryGetValue(DownloadHost, out int previous);
        bool resuming = read && download && previous >= 0;
        int first = read ? hosts.Preferred : 0;
        if (read && request.Content is { } content)
        {
            await content.LoadIntoBufferAsync(cancellationToken).ConfigureAwait(false);
        }

        for (int attempt = 0; ; attempt++)
        {
            // After a promoted host fails, try the primary, then the remaining backups in order.
            int index = resuming ? (previous + 1 + attempt) % count
                : attempt == 0 ? first : attempt <= first ? attempt - 1 : attempt;
            bool last = attempt + 1 == count;
            cancellationToken.ThrowIfCancellationRequested();
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(HutaoHosts.TimeoutSeconds));
            HttpResponseMessage? response = null;
            try
            {
                request.RequestUri = hosts.GetUri(index, original);
                response = await base.SendAsync(request, timeout.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    if (download)
                    {
                        request.Options.Set(DownloadHost, index);
                        return response;
                    }

                    // Keep large static ZIPs streaming into the existing file-backed download worker.
                    if (!original.AbsolutePath.StartsWith("/static/zip/", StringComparison.Ordinal)
                        && response.Content.Headers.ContentLength is not > MaxBufferedContent)
                    {
                        await response.Content.LoadIntoBufferAsync(timeout.Token).ConfigureAwait(false);
                    }

                    if (read)
                    {
                        hosts.Report(index, true);
                    }

                    return response;
                }

                bool retry = read && response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest);
                if (!retry || last)
                {
                    await response.Content.LoadIntoBufferAsync(timeout.Token).ConfigureAwait(false);
                    if (retry)
                    {
                        hosts.Report(index, false);
                    }

                    return response;
                }

                hosts.Report(index, false);
                response.Dispose();
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
            {
                response?.Dispose();
                cancellationToken.ThrowIfCancellationRequested();
                if (read)
                {
                    hosts.Report(index, false);
                }

                if (last)
                {
                    if (ex is OperationCanceledException)
                    {
                        throw new HttpRequestException("Hutao server timed out after 10 seconds.", ex);
                    }

                    throw;
                }
            }
            finally
            {
                request.RequestUri = original;
            }
        }
    }

    private static bool IsRead(HttpMethod method, string path)
    {
        if (method == HttpMethod.Post)
        {
            return path is "/api/Achievement/Retrieve" or "/api/GachaLog/Retrieve" or "/api/Announcement/List";
        }

        if (method != HttpMethod.Get && method != HttpMethod.Head)
        {
            return false;
        }

        // GachaLog/Delete and the service administration endpoints use GET for writes.
        return path.StartsWith("/static/", StringComparison.Ordinal)
            || path is "/api/Passport/v2/UserInfo" or "/api/Achievement/Entries"
                or "/api/GachaLog/Entries" or "/api/GachaLog/EndIds" or "/api/Record/Check" or "/api/Record/Rank"
                or "/api/RoleCombat/Statistics" or "/api/Announcement/List" or "/api/ip" or "/api/ips"
                or "/api/mgnt/am-i-banned" or "/api/git-repository/all"
            || path.StartsWith("/api/metadata/", StringComparison.Ordinal)
            || path.StartsWith("/api/GachaLog/Statistics/", StringComparison.Ordinal)
            || path.StartsWith("/api/Statistics/", StringComparison.Ordinal)
            || path.StartsWith("/api/strategy/", StringComparison.Ordinal)
            || path.StartsWith("/api/patch/", StringComparison.Ordinal)
            || path.StartsWith("/api/client/", StringComparison.Ordinal)
            || path.StartsWith("/api/enka/", StringComparison.Ordinal)
            || path == "/api/tools"
            || path.StartsWith("/api/wallpaper/", StringComparison.Ordinal);
    }
}
