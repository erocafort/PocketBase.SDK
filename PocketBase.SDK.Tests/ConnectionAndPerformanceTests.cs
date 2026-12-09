using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using PocketBase.SDK.Abstractions;
using PocketBase.SDK.DependencyInjection;

namespace PocketBase.SDK.Tests;

public class ConnectionAndPerformanceTests
{
    private static PocketBaseTransport Transport(HttpMessageHandler handler) =>
        new(new HttpClient(handler), new PocketBaseOptions { BaseUrl = "http://127.0.0.1:8090" }, new AuthStore());

    [Fact]
    public void Create_WithoutHttpClient_SharesOneConnectionPool()
    {
        var a = PocketBaseClient.Create(new PocketBaseOptions { BaseUrl = "http://a:8090" });
        var b = PocketBaseClient.Create(new PocketBaseOptions { BaseUrl = "http://b:8090" });

        var httpA = ((PocketBaseTransport)a.Transport).HttpClient;
        var httpB = ((PocketBaseTransport)b.Transport).HttpClient;

        Assert.Same(httpA, httpB);
        Assert.Same(PocketBaseHttp.SharedClient, httpA);
    }

    [Fact]
    public void Create_WithHttpClient_UsesTheCallerClient()
    {
        using var http = new HttpClient();
        var client = PocketBaseClient.Create(new PocketBaseOptions { BaseUrl = "http://a:8090" }, http);

        Assert.Same(http, ((PocketBaseTransport)client.Transport).HttpClient);
    }

    [Fact]
    public void CreateHandler_RecyclesPooledConnections()
    {
        using var handler = PocketBaseHttp.CreateHandler();

        var sockets = Assert.IsType<SocketsHttpHandler>(handler);
        Assert.Equal(PocketBaseHttp.PooledConnectionLifetime, sockets.PooledConnectionLifetime);
    }

    [Fact]
    public void AddPocketBase_UsesOneLongLivedPool()
    {
        var services = new ServiceCollection();
        services.AddPocketBase(o => o.BaseUrl = "http://127.0.0.1:8090");
        using var sp = services.BuildServiceProvider();

        var name = typeof(IPocketBaseTransport).Name; // typed client name
        Assert.Equal(Timeout.InfiniteTimeSpan, sp.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>().Get(name).HandlerLifetime);

        HttpMessageHandler handler = sp.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(name);
        while (handler is DelegatingHandler d) handler = d.InnerHandler!;

        var sockets = Assert.IsType<SocketsHttpHandler>(handler);
        Assert.Equal(PocketBaseHttp.PooledConnectionLifetime, sockets.PooledConnectionLifetime);
    }

    [Fact]
    public async Task AddPocketBase_PrimaryHandlerCanBeOverridden()
    {
        var fake = new FakeHandler { ResponseBody = "{\"ok\":true}" };
        var services = new ServiceCollection();
        services.AddPocketBase(o => o.BaseUrl = "http://127.0.0.1:8090").ConfigurePrimaryHttpMessageHandler(() => fake);
        using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();

        var data = await scope.ServiceProvider.GetRequiredService<IPocketBaseTransport>().SendAsync("/api/x");

        Assert.True(data.GetProperty("ok").GetBoolean());
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task Send_JsonBody_IsUtf8WithCharset()
    {
        var handler = new FakeHandler();
        await Transport(handler).SendAsync("/api/x", new SendOptions { Method = HttpMethod.Post, Body = new { Title = "ñ€" } });

        Assert.Equal("application/json; charset=utf-8", handler.Last.Content!.Headers.ContentType!.ToString());
        Assert.Equal("{\"Title\":\"\\u00F1\\u20AC\"}", handler.LastBody);
    }

    [Fact]
    public async Task Send_PocoWithFileProperty_IsMultipart_PocoWithoutFiles_IsJson()
    {
        var handler = new FakeHandler();
        var transport = Transport(handler);

        await transport.SendAsync("/api/x", new SendOptions { Method = HttpMethod.Post, Body = new WithFile { Title = "a", Doc = FileUpload.FromBytes([1, 2], "a.bin") } });
        Assert.IsType<MultipartFormDataContent>(handler.Last.Content);
        Assert.Contains(handler.LastParts, p => p.Name == "Doc" && p.FileName == "a.bin");

        await transport.SendAsync("/api/x", new SendOptions { Method = HttpMethod.Post, Body = new WithFile { Title = "a" } });
        Assert.Equal("application/json", handler.Last.Content!.Headers.ContentType!.MediaType);

        await transport.SendAsync("/api/x", new SendOptions { Method = HttpMethod.Post, Body = new { Title = "a", Docs = new object[] { "x", FileUpload.FromBytes([1], "b.bin") } } });
        Assert.IsType<MultipartFormDataContent>(handler.Last.Content);

        await transport.SendAsync("/api/x", new SendOptions { Method = HttpMethod.Post, Body = new { Title = "a", Tags = new[] { "x", "y" } } });
        Assert.Equal("{\"Title\":\"a\",\"Tags\":[\"x\",\"y\"]}", handler.LastBody);
    }

    private sealed class WithFile
    {
        public string Title { get; set; } = "";
        public FileUpload? Doc { get; set; }
    }

    [Fact]
    public async Task SendT_DeserializesTypedResponses()
    {
        var handler = new FakeHandler { ResponseBody = "{\"page\":2,\"perPage\":1,\"items\":[{\"id\":\"a\"}]}" };
        var list = await Transport(handler).SendAsync<ResultList<RecordModel>>("/api/x");

        Assert.Equal(2, list!.Page);
        Assert.Equal("a", list.Items[0].Id);
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("  \n", 0)]
    [InlineData("null", 0)]
    [InlineData("42", 42)]
    public async Task SendT_EmptyOrNullBody_ReturnsDefault(string body, int expected)
    {
        var handler = new FakeHandler { ResponseBody = body };
        Assert.Equal(expected, await Transport(handler).SendAsync<int>("/api/x"));
    }

    [Fact]
    public async Task Send_NonJsonBody_IsReturnedAsString()
    {
        var handler = new FakeHandler { ResponseBody = "plain text" };
        var transport = Transport(handler);

        Assert.Equal("plain text", (await transport.SendAsync("/api/x")).GetString());
        Assert.Equal("plain text", await transport.SendAsync<string>("/api/x"));
    }

    [Fact]
    public async Task Send_BodyWithUtf8Bom_IsParsed()
    {
        var bom = new BomHandler();
        var data = await Transport(bom).SendAsync("/api/x");
        Assert.Equal("b", data.GetProperty("a").GetString());

        Assert.Equal("b", (await Transport(new BomHandler()).SendAsync<Dictionary<string, string>>("/api/x"))!["a"]);
    }

    private sealed class BomHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("{\"a\":\"b\"}")).ToArray();
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new("application/json") { CharSet = "utf-8" };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = content });
        }
    }

    [Fact]
    public async Task Send_ErrorResponse_KeepsParsedData()
    {
        var handler = new FakeHandler { Status = HttpStatusCode.BadRequest, ResponseBody = "{\"message\":\"bad\"}" };

        var ex = await Assert.ThrowsAsync<PocketBaseException>(() => Transport(handler).SendAsync<RecordModel>("/api/x"));

        Assert.Equal(400, ex.Status);
        Assert.Equal("bad", ex.Response.GetProperty("message").GetString());
    }

    [Fact]
    public void AuthStore_IsValid_FollowsTheSavedToken()
    {
        var store = new AuthStore();
        Assert.False(store.IsValid);

        store.Save(Jwt.WithExp(DateTimeOffset.UtcNow.AddHours(1)));
        Assert.True(store.IsValid);

        store.Save(Jwt.WithExp(DateTimeOffset.UtcNow.AddSeconds(-1)));
        Assert.False(store.IsValid);

        store.Save(Jwt.Create("{\"id\":\"x\"}")); // no exp -> valid
        Assert.True(store.IsValid);

        store.Save("invalid");
        Assert.False(store.IsValid);

        store.Save(Jwt.WithExp(DateTimeOffset.UtcNow.AddHours(1)));
        store.Clear();
        Assert.False(store.IsValid);
    }
}
