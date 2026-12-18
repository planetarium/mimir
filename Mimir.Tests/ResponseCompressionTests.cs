using System.IO.Compression;
using System.Net.Http;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Mimir.Extensions;

namespace Mimir.Tests;

public class ResponseCompressionTests : IAsyncLifetime
{
    private static readonly string Body =
        "{\"data\":{\"transactions\":{\"items\":["
        + string.Join(",", Enumerable.Repeat("{\"blockIndex\":20685539,\"object\":{\"signer\":\"0x0000000000000000000000000000000000000000\"}}", 200))
        + "]}}}";

    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddMimirResponseCompression();
        _app = builder.Build();
        _app.UseResponseCompression();
        _app.MapPost("/graphql", (HttpContext context) =>
            Results.Text(Body, context.Request.Query["type"].FirstOrDefault() ?? "application/json")
        );
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    private Task<HttpResponseMessage> PostAsync(string contentType, string? acceptEncoding)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/graphql?type={Uri.EscapeDataString(contentType)}")
        {
            Content = new StringContent("{\"query\":\"{ __typename }\"}", Encoding.UTF8, "application/json"),
        };
        if (acceptEncoding is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Encoding", acceptEncoding);
        }
        return _client.SendAsync(request);
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("application/graphql-response+json; charset=utf-8")]
    public async Task Gzip_IsUsed_WhenClientAcceptsIt(string contentType)
    {
        var response = await PostAsync(contentType, "gzip");

        Assert.Equal("gzip", Assert.Single(response.Content.Headers.ContentEncoding));
        var compressed = await response.Content.ReadAsByteArrayAsync();
        Assert.True(compressed.Length < Encoding.UTF8.GetByteCount(Body) / 3);

        await using var gzip = new GZipStream(new MemoryStream(compressed), CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        Assert.Equal(Body, await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task Brotli_IsPreferred_WhenClientAcceptsBoth()
    {
        var response = await PostAsync("application/json", "gzip, deflate, br");

        Assert.Equal("br", Assert.Single(response.Content.Headers.ContentEncoding));
    }

    [Fact]
    public async Task Response_IsUnchanged_WhenClientDoesNotAskForCompression()
    {
        var response = await PostAsync("application/json", null);

        Assert.Empty(response.Content.Headers.ContentEncoding);
        Assert.Equal(Body, await response.Content.ReadAsStringAsync());
    }
}
