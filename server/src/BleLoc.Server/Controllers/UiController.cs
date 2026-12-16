// SPDX-License-Identifier: Apache-2.0
using Microsoft.AspNetCore.Mvc;

namespace BleLoc.Server.Controllers;

/// <summary>Base class of the web UI controllers: antiforgery on every unsafe request, JSON helpers.</summary>
[AutoValidateAntiforgeryToken]
public abstract class UiController : Controller
{
    protected IActionResult JsonError(string message, int status = 400) => StatusCode(status, new { error = message });

    protected void Flash(string message) => TempData["Message"] = message;

    protected void FlashError(string message) => TempData["Error"] = message;
}
