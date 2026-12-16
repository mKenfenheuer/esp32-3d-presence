// SPDX-License-Identifier: Apache-2.0
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BleLoc.Server.Controllers;

public sealed class LoginModel
{
    [Required(ErrorMessage = "Benutzername fehlt.")] public string UserName { get; set; } = "";
    [Required(ErrorMessage = "Passwort fehlt.")] public string Password { get; set; } = "";
    public bool RememberMe { get; set; } = true;
    public string? ReturnUrl { get; set; }
}

public sealed class SetupModel
{
    [Required(ErrorMessage = "Benutzername fehlt.")] public string UserName { get; set; } = "admin";
    [Required(ErrorMessage = "Passwort fehlt."), MinLength(8, ErrorMessage = "Mindestens 8 Zeichen.")] public string Password { get; set; } = "";
    [Compare(nameof(Password), ErrorMessage = "Die Passwörter stimmen nicht überein.")] public string Confirm { get; set; } = "";
}

[AllowAnonymous]
public sealed class AccountController(SignInManager<IdentityUser> signIn, UserManager<IdentityUser> users) : UiController
{
    [HttpGet]
    public IActionResult Login(string? returnUrl = null) => View(new LoginModel { ReturnUrl = returnUrl });

    [HttpPost]
    public async Task<IActionResult> Login(LoginModel model)
    {
        if (!ModelState.IsValid) return View(model);
        var result = await signIn.PasswordSignInAsync(model.UserName, model.Password, model.RememberMe, lockoutOnFailure: true);
        if (result.Succeeded) return LocalRedirect(Url.IsLocalUrl(model.ReturnUrl) ? model.ReturnUrl! : Url.Content("~/"));
        ModelState.AddModelError("", result.IsLockedOut ? "Das Konto ist vorübergehend gesperrt." : "Benutzername oder Passwort ist falsch.");
        return View(model);
    }

    [HttpPost]
    public async Task<IActionResult> Logout()
    {
        await signIn.SignOutAsync();
        return RedirectToAction(nameof(Login));
    }

    [HttpGet]
    public async Task<IActionResult> Setup()
    {
        if (await users.Users.AnyAsync()) return RedirectToAction(nameof(Login));
        return View(new SetupModel());
    }

    [HttpPost]
    public async Task<IActionResult> Setup(SetupModel model)
    {
        if (await users.Users.AnyAsync()) return RedirectToAction(nameof(Login));
        if (!ModelState.IsValid) return View(model);
        var user = new IdentityUser(model.UserName);
        var result = await users.CreateAsync(user, model.Password);
        if (!result.Succeeded)
        {
            foreach (var e in result.Errors) ModelState.AddModelError("", e.Description);
            return View(model);
        }
        SetupRedirectMiddleware.MarkHasUsers();
        await signIn.SignInAsync(user, isPersistent: true);
        return Redirect(Url.Content("~/"));
    }
}
