using Snap.Hutao.Core.DependencyInjection.Annotation.HttpClient;
using Snap.Hutao.Model.InterChange.Achievement;
using Snap.Hutao.Web.Endpoint.Hutao;
using Snap.Hutao.Web.Hutao.Response;
using Snap.Hutao.Web.Request.Builder;
using Snap.Hutao.Web.Request.Builder.Abstraction;
using System.Collections.Immutable;
using System.Net.Http;

namespace Snap.Hutao.Web.Hutao.Achievement;

[HttpClient(HttpClientConfiguration.Default)]
internal sealed partial class HomaAchievementClient
{
    private readonly IHttpRequestMessageBuilderFactory httpRequestMessageBuilderFactory;
    private readonly IHutaoEndpointsFactory hutaoEndpointsFactory;
    private readonly HttpClient httpClient;

    [GeneratedConstructor]
    public partial HomaAchievementClient(IServiceProvider serviceProvider, HttpClient httpClient);

    public async ValueTask<HutaoResponse<ImmutableArray<AchievementEntry>>> GetEntriesAsync(string? accessToken, CancellationToken token = default)
    {
        HttpRequestMessageBuilder builder = httpRequestMessageBuilderFactory.Create()
            .SetRequestUri(hutaoEndpointsFactory.Create().AchievementEntries())
            .SetAccessToken(accessToken)
            .Get();
        HutaoResponse<ImmutableArray<AchievementEntry>>? response = await builder
            .SendAsync<HutaoResponse<ImmutableArray<AchievementEntry>>>(httpClient, token)
            .ConfigureAwait(false);
        return Web.Response.Response.DefaultIfNull(response);
    }

    public async ValueTask<HutaoResponse<ImmutableArray<UIAFItem>>> RetrieveAsync(string? accessToken, string name, CancellationToken token = default)
    {
        HttpRequestMessageBuilder builder = httpRequestMessageBuilderFactory.Create()
            .SetRequestUri(hutaoEndpointsFactory.Create().AchievementRetrieve())
            .SetAccessToken(accessToken)
            .PostJson(new ArchiveName(name));
        HutaoResponse<ImmutableArray<UIAFItem>>? response = await builder
            .SendAsync<HutaoResponse<ImmutableArray<UIAFItem>>>(httpClient, token)
            .ConfigureAwait(false);
        return Web.Response.Response.DefaultIfNull(response);
    }

    public async ValueTask<HutaoResponse<ImmutableArray<UIAFItem>>> SynchronizeAsync(string? accessToken, string name, ImmutableArray<UIAFItem> items, CancellationToken token = default)
    {
        HttpRequestMessageBuilder builder = httpRequestMessageBuilderFactory.Create()
            .SetRequestUri(hutaoEndpointsFactory.Create().AchievementSync())
            .SetAccessToken(accessToken)
            .PostJson(new ArchiveItems(name, items));
        HutaoResponse<ImmutableArray<UIAFItem>>? response = await builder
            .SendAsync<HutaoResponse<ImmutableArray<UIAFItem>>>(httpClient, token)
            .ConfigureAwait(false);
        return Web.Response.Response.DefaultIfNull(response);
    }

    public async ValueTask<HutaoResponse> UploadAsync(string? accessToken, string name, ImmutableArray<UIAFItem> items, CancellationToken token = default)
    {
        HttpRequestMessageBuilder builder = httpRequestMessageBuilderFactory.Create()
            .SetRequestUri(hutaoEndpointsFactory.Create().AchievementUpload())
            .SetAccessToken(accessToken)
            .PostJson(new ArchiveItems(name, items));
        HutaoResponse? response = await builder.SendAsync<HutaoResponse>(httpClient, token).ConfigureAwait(false);
        return Web.Response.Response.DefaultIfNull(response);
    }

    public async ValueTask<HutaoResponse> DeleteAsync(string? accessToken, string name, CancellationToken token = default)
    {
        HttpRequestMessageBuilder builder = httpRequestMessageBuilderFactory.Create()
            .SetRequestUri(hutaoEndpointsFactory.Create().AchievementDelete())
            .SetAccessToken(accessToken)
            .PostJson(new ArchiveName(name));
        HutaoResponse? response = await builder.SendAsync<HutaoResponse>(httpClient, token).ConfigureAwait(false);
        return Web.Response.Response.DefaultIfNull(response);
    }

    private sealed record ArchiveName(string Name);

    private sealed record ArchiveItems(string Name, ImmutableArray<UIAFItem> Items);
}
