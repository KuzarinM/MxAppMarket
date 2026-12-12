using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.Security.Claims;
using System.Text.RegularExpressions;

namespace ChocolateyAppMaker.Pages.Account
{
    [AllowAnonymous]
    public class ExternalLoginModel : PageModel
    {
        private readonly SignInManager<IdentityUser> _signInManager;
        private readonly UserManager<IdentityUser> _userManager;
        private readonly RoleManager<IdentityRole> _roleManager;

        public ExternalLoginModel(
            SignInManager<IdentityUser> signInManager,
            UserManager<IdentityUser> userManager,
            RoleManager<IdentityRole> roleManager)
        {
            _signInManager = signInManager;
            _userManager = userManager;
            _roleManager = roleManager;
        }

        public IActionResult OnGet() => RedirectToPage("/Account/Login");

        public async Task<IActionResult> OnGetCallbackAsync(string? returnUrl = null, string? remoteError = null)
        {
            returnUrl = !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
                ? returnUrl
                : Url.Content("~/");

            if (!string.IsNullOrEmpty(remoteError))
            {
                TempData["Error"] = $"Ошибка Authentik: {remoteError}";
                return RedirectToPage("/Account/Login", new { ReturnUrl = returnUrl });
            }

            var info = await _signInManager.GetExternalLoginInfoAsync();
            if (info == null)
            {
                TempData["Error"] = "Не удалось получить информацию от Authentik.";
                return RedirectToPage("/Account/Login", new { ReturnUrl = returnUrl });
            }

            var sub = info.ProviderKey;
            if (string.IsNullOrWhiteSpace(sub))
            {
                await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
                TempData["Error"] = "Authentik не передал идентификатор пользователя (sub).";
                return RedirectToPage("/Account/Login", new { ReturnUrl = returnUrl });
            }

            // 1. Поиск строго по ("Authentik", sub) в AspNetUserLogins
            var signInResult = await _signInManager.ExternalLoginSignInAsync(
                info.LoginProvider,
                sub,
                isPersistent: true,
                bypassTwoFactor: true);

            if (signInResult.Succeeded)
            {
                await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
                return LocalRedirect(returnUrl);
            }

            if (signInResult.IsLockedOut)
            {
                await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
                TempData["Error"] = "Учетная запись заблокирована администратором.";
                return RedirectToPage("/Account/Login", new { ReturnUrl = returnUrl });
            }

            // 2. Автосоздание нового пользователя (без слияния по email или UserName)
            var preferredUsername = info.Principal.FindFirstValue("preferred_username")
                                    ?? info.Principal.FindFirstValue(ClaimTypes.Name)
                                    ?? info.Principal.FindFirstValue("name");

            var email = info.Principal.FindFirstValue(ClaimTypes.Email)
                        ?? info.Principal.FindFirstValue("email");

            var uniqueUserName = await GenerateUniqueUserNameAsync(preferredUsername, email, sub);

            var newUser = new IdentityUser
            {
                UserName = uniqueUserName,
                Email = !string.IsNullOrWhiteSpace(email) ? email : $"{uniqueUserName}@authentik.local",
                EmailConfirmed = true
            };

            var createResult = await _userManager.CreateAsync(newUser);
            if (!createResult.Succeeded)
            {
                await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
                TempData["Error"] = "Ошибка создания пользователя: " +
                                    string.Join("; ", createResult.Errors.Select(e => e.Description));
                return RedirectToPage("/Account/Login", new { ReturnUrl = returnUrl });
            }

            if (await _roleManager.RoleExistsAsync("User"))
            {
                await _userManager.AddToRoleAsync(newUser, "User");
            }

            var addLoginResult = await _userManager.AddLoginAsync(
                newUser,
                new UserLoginInfo("Authentik", sub, "Authentik"));

            if (!addLoginResult.Succeeded)
            {
                await _userManager.DeleteAsync(newUser);
                await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
                TempData["Error"] = "Ошибка привязки Authentik: " +
                                    string.Join("; ", addLoginResult.Errors.Select(e => e.Description));
                return RedirectToPage("/Account/Login", new { ReturnUrl = returnUrl });
            }

            await _signInManager.SignInAsync(newUser, isPersistent: true);
            await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            return LocalRedirect(returnUrl);
        }

        private async Task<string> GenerateUniqueUserNameAsync(string? preferredUsername, string? email, string sub)
        {
            var baseName = preferredUsername;
            if (string.IsNullOrWhiteSpace(baseName) && !string.IsNullOrWhiteSpace(email) && email.Contains('@'))
            {
                baseName = email.Split('@')[0];
            }

            // Фильтр под стандартные AllowedUserNameCharacters в ASP.NET Core Identity
            baseName = Regex.Replace(baseName ?? "", @"[^a-zA-Z0-9\-._@+]", "_").Trim('_');
            if (string.IsNullOrWhiteSpace(baseName))
            {
                var safeSub = Regex.Replace(sub, @"[^a-zA-Z0-9]", "");
                baseName = "user_" + (safeSub.Length > 8 ? safeSub[..8] : safeSub);
            }

            var candidate = baseName;
            var suffix = 1;
            while (await _userManager.FindByNameAsync(candidate) != null)
            {
                candidate = $"{baseName}_{suffix}";
                suffix++;
            }

            return candidate;
        }
    }
}