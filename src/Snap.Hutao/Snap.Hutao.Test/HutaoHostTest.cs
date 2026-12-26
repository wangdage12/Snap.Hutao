using Snap.Hutao.Core.IO.Http;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Snap.Hutao.Test;

[TestClass]
public sealed class HutaoHostTest
{
    private const string Primary = HutaoHosts.Primary;
    private const string A = "https://a.invalid";
    private const string B = "https://b.invalid";

    [TestMethod]
    public async Task PromotesAfterFourthFailureAndRecoversWithoutChangingWrites()
    {
        bool recovered = false;
        Transport transport = new((request, _) =>
        {
            string origin = request.RequestUri!.GetLeftPart(UriPartial.Authority);
            if (origin == A)
            {
                throw new HttpRequestException();
            }

            bool available = origin == (recovered ? Primary : B);
            return Task.FromResult(new HttpResponseMessage(available ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable));
        });
        HutaoHosts hosts = new([A, B]);
        using HttpClient client = new(new HutaoHostHandler(hosts) { InnerHandler = transport });
        for (int i = 0; i < 4; i++)
        {
            transport.Calls.Clear();
            const string Path = "/api/metadata/latest?lang=zh-CN";
            using HttpResponseMessage response = await client.GetAsync(Primary + Path);
            Assert.IsTrue(response.IsSuccessStatusCode);
            CollectionAssert.AreEqual(new[] { Primary + Path, A + Path, B + Path }, transport.Calls);
        }

        transport.Calls.Clear();
        using var image = await client.GetAsync(Primary + "/static/raw/1.png");
        using var upload = await client.PostAsync(Primary + "/api/Record/Upload", null);
        using var delete = await client.GetAsync(Primary + "/api/GachaLog/Delete?Uid=1");
        using var sync = await client.PostAsync(Primary + "/api/Achievement/Sync", null);
        using var other = await client.GetAsync("https://third.invalid/api/ip");
        CollectionAssert.AreEqual(new[]
        {
            B + "/static/raw/1.png", Primary + "/api/Record/Upload", Primary + "/api/GachaLog/Delete?Uid=1",
            Primary + "/api/Achievement/Sync", "https://third.invalid/api/ip",
        }, transport.Calls);

        recovered = true;
        transport.Calls.Clear();
        using var first = await client.GetAsync(Primary + "/api/ip");
        using var second = await client.GetAsync(Primary + "/api/ip");
        CollectionAssert.AreEqual(new[] { B + "/api/ip", Primary + "/api/ip", Primary + "/api/ip" }, transport.Calls);
    }

    [TestMethod]
    public async Task ReplaysOnlyReadBodyAndHonorsCancellation()
    {
        using CancellationTokenSource cancel = new();
        Transport transport = new(async (request, token) =>
        {
            if (request.Content is null)
            {
                cancel.Cancel();
                token.ThrowIfCancellationRequested();
            }

            Assert.AreEqual("payload", await request.Content!.ReadAsStringAsync(token));
            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        });
        using HttpClient client = new(new HutaoHostHandler(new([A, A, B])) { InnerHandler = transport });
        using var response = await client.PostAsync(Primary + "/api/Achievement/Retrieve", new StringContent("payload"));
        Assert.HasCount(3, transport.Calls);
        await Assert.ThrowsAsync<OperationCanceledException>(() => client.GetAsync(Primary + "/api/ip", cancel.Token));
        Assert.HasCount(4, transport.Calls);
    }

    [TestMethod]
    public async Task TimesOutEachHostIndependently()
    {
        Transport transport = new(async (request, token) =>
        {
            if (request.RequestUri!.Host != "a.invalid")
            {
                await Task.Delay(Timeout.Infinite, token);
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using HttpClient client = new(new HutaoHostHandler(new([A])) { InnerHandler = transport });
        using HttpResponseMessage response = await client.GetAsync(Primary + "/api/ip").WaitAsync(TimeSpan.FromSeconds(15));
        Assert.HasCount(2, transport.Calls);
    }

    [TestMethod]
    public async Task ResumesZipOnNextHostWithRangeAndOriginalQuery()
    {
        const string Path = "/api/metadata/zip/file.zip?locale=zh-CN";
        Transport transport = new((request, _) =>
        {
            Assert.AreEqual("bytes=5-10", request.Headers.Range?.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent));
        });
        using HttpClient client = new(new HutaoHostHandler(new([A, B])) { InnerHandler = transport });
        using HttpRequestMessage request = new(HttpMethod.Get, Primary + Path);
        request.Headers.Range = new(5, 10);
        request.Options.Set(HutaoHostHandler.DownloadHost, 1);
        using HttpResponseMessage response = await client.SendAsync(request);
        CollectionAssert.AreEqual(new[] { B + Path }, transport.Calls);
        Assert.AreEqual(Primary + Path, request.RequestUri!.AbsoluteUri);
    }

    [TestMethod]
    public void RequiresConsecutiveSuccessAndLimitsBackups()
    {
        HutaoHosts hosts = new(["invalid", Primary, "http://untrusted.invalid", A, B, A, "https://c.invalid", "https://d.invalid"]);
        Assert.AreEqual(4, hosts.Count);
        for (int i = 0; i < 4; i++)
        {
            hosts.Report(0, false);
            hosts.Report(1, i != 2);
        }

        Assert.AreEqual(0, hosts.Preferred);
        hosts.Report(1, true);
        Assert.AreEqual(0, hosts.Preferred);
        hosts.Report(1, true);
        Assert.AreEqual(1, hosts.Preferred);
    }

    private sealed class Transport(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls.Add(request.RequestUri!.AbsoluteUri);
            return send(request, token);
        }
    }
}
