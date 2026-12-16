// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Net.Http.Headers;
using static Microsoft.Playwright.Assertions;

namespace BleLoc.UiTests;

[Collection("server")]
public sealed class ApiKeyTests(ServerFixture server)
{
    [Fact]
    public async Task CreateAndRevokeApiKey()
    {
        var page = await server.NewPageAsync();
        await page.GotoAsync("/Settings");
        await page.GetByTestId("api-key-name").FillAsync("Home Assistant Test");
        await page.GetByTestId("api-key-create").ClickAsync();
        var key = (await page.GetByTestId("new-api-key").InnerTextAsync()).Trim();
        Assert.StartsWith("blk_", key);

        using var http = new HttpClient { BaseAddress = new Uri(server.BaseUrl) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        var ok = await http.GetAsync("/api/v1/info");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("\"version\"", await ok.Content.ReadAsStringAsync());

        await page.GetByTestId("revoke-" + key[..8]).ClickAsync();
        await Expect(page.GetByTestId("api-key-" + key[..8])).ToContainTextAsync("widerrufen");
        var denied = await http.GetAsync("/api/v1/info");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        await page.Context.CloseAsync();
    }
}
