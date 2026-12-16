// SPDX-License-Identifier: Apache-2.0
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BleLoc.Server.Infrastructure;
using Microsoft.Extensions.Options;

namespace BleLoc.Server.Services;

/// <summary>
/// Inside the Home Assistant app: creates an API key for Home Assistant and announces the
/// server through the Supervisor discovery API (service "bleloc"), see docs/api.md.
/// </summary>
public sealed class SupervisorService(
    IOptions<BleLocOptions> options,
    SettingsService settings,
    ApiKeyService apiKeys,
    IHttpClientFactory http,
    ILogger<SupervisorService> log) : BackgroundService
{
    public static bool IsAvailable => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SUPERVISOR_TOKEN"));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!IsAvailable || !options.Value.SupervisorDiscovery) return;
        var token = Environment.GetEnvironmentVariable("SUPERVISOR_TOKEN")!;

        var key = settings.Get(SettingsService.AppApiKeyKey);
        if (await apiKeys.ValidateAsync(key, stoppingToken) is null)
        {
            var (_, plain) = await apiKeys.CreateAsync("Home Assistant (app)", stoppingToken);
            await settings.SetAsync(SettingsService.AppApiKeyKey, plain, stoppingToken);
            key = plain;
        }

        var payload = new
        {
            service = "bleloc",
            config = new { host = "127.0.0.1", port = options.Value.HttpPort, api_key = key, id = settings.ServerId },
        };

        for (var attempt = 0; attempt < 10 && !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                var client = http.CreateClient();
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
                var response = await client.PostAsJsonAsync("http://supervisor/discovery", payload, stoppingToken);
                if (response.IsSuccessStatusCode)
                {
                    log.LogInformation("Announced the server to Home Assistant via Supervisor discovery");
                    return;
                }
                log.LogWarning("Supervisor discovery returned {Status}", response.StatusCode);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                log.LogWarning(ex, "Supervisor discovery failed");
            }
            await Task.Delay(TimeSpan.FromSeconds(10 * (attempt + 1)), stoppingToken);
        }
    }
}
