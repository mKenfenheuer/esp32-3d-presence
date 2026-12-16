// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Text.RegularExpressions;

namespace BleLoc.UiTests;

/// <summary>
/// Home Assistant ingress: the Supervisor proxy (127.0.0.1 in the fixture) has signed the user
/// in already, so pages load without a BLE-Loc login and all links keep the ingress path.
/// </summary>
[Collection("server")]
public sealed class IngressTests(ServerFixture server)
{
    private const string Base = "/api/hassio_ingress/t0ken";

    private HttpClient Client()
    {
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri(server.BaseUrl),
        };
        http.DefaultRequestHeaders.Add("X-Ingress-Path", Base);
        return http;
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/Nodes")]
    [InlineData("/FloorPlan")]
    [InlineData("/Home/Geometry")]
    public async Task Pages_load_without_a_login_cookie(string path)
    {
        using var http = Client();
        var response = await http.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Live_map_link_keeps_the_trailing_slash()
    {
        using var http = Client();
        var html = await http.GetStringAsync("/Nodes");
        // HA answers ".../<token>" without the slash with 404.
        var href = Regex.Match(html, "href=\"([^\"]*)\"[^>]*data-testid=\"nav-home\"|data-testid=\"nav-home\"[^>]*href=\"([^\"]*)\"");
        Assert.True(href.Success, "nav-home link missing");
        Assert.Equal(Base + "/", href.Groups[1].Success ? href.Groups[1].Value : href.Groups[2].Value);
    }
}
