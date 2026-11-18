using System.Net;
using System.Net.Http.Headers;
using Kouki.Kagedama.Api;
using Kouki.Kagedama.Api.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kouki.Tests;

/// <summary>
/// Проверки fail-closed токена ядра (T144 П2, §4.2): под <c>/api/*</c> открыты только
/// <c>/api/health</c> и явные <see cref="KoukiServerOptions.PublicPaths"/>.
/// </summary>
public sealed class ApiAuthTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Test",
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<IOptions<KoukiServerOptions>>(Options.Create(new KoukiServerOptions
        {
            Token = "auth-test-token",
            PublicPaths = ["/api/public"],
        }));

        _app = builder.Build();
        _app.UseMiddleware<TokenAuthMiddleware>();
        _app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));
        _app.MapGet("/api/healthz", () => Results.Ok(new { status = "ok" }));
        _app.MapGet("/api/tasks", () => Results.Ok(Array.Empty<object>()));
        _app.MapGet("/api/public/ping", () => Results.Ok(new { pong = true }));
        _app.MapGet("/page.html", () => Results.Text("<html></html>", "text/html"));
        await _app.StartAsync();

        string address = _app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.First();
        _client = new HttpClient { BaseAddress = new Uri(address) };
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task Health_is_public()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Api_without_token_is_unauthorized()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/tasks");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("unauthorized", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Api_with_token_is_allowed()
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/tasks");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "auth-test-token");

        HttpResponseMessage response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Health_prefix_is_not_public()
    {
        // Точное совпадение: /api/healthz не должен открываться префиксом /api/health.
        HttpResponseMessage response = await _client.GetAsync("/api/healthz");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Public_paths_are_allowed_by_prefix()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/public/ping");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Non_api_paths_stay_open()
    {
        HttpResponseMessage response = await _client.GetAsync("/page.html");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
