// SPDX-License-Identifier: Apache-2.0
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace BleLoc.UiTests;

[Collection("server")]
public sealed class AuthTests(ServerFixture server)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WrongPasswordShowsError(bool mobile)
    {
        var page = await server.NewPageAsync(mobile, login: false);
        await page.GotoAsync("/");
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/Account/Login"));
        await page.FillAsync("#UserName", ServerFixture.AdminUser);
        await page.FillAsync("#Password", "falsch-falsch");
        await page.ClickAsync("button[type=submit]");
        await Expect(page.GetByTestId("login-error")).ToContainTextAsync("Benutzername oder Passwort ist falsch");
        await page.Context.CloseAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoginAndLogout(bool mobile)
    {
        var page = await server.NewPageAsync(mobile);
        await Expect(page.GetByTestId("live-map")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("user-name")).ToHaveTextAsync(ServerFixture.AdminUser);
        await page.GetByTestId("logout").ClickAsync();
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/Account/Login"));
        await page.GotoAsync("/Nodes");
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/Account/Login"));
        await page.Context.CloseAsync();
    }
}
