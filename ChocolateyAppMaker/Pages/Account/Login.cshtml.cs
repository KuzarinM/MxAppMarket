using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.ComponentModel.DataAnnotations;

namespace ChocolateyAppMaker.Pages.Account
{
    [AllowAnonymous]
    public class LoginModel : PageModel
    {
        private readonly SignInManager<IdentityUser> _signInManager;

        public LoginModel(SignInManager<IdentityUser> signInManager)
        {
            _signInManager = signInManager;
        }

        [BindProperty]
        public InputModel Input { get; set; } = new();

        public string? ReturnUrl { get; set; }
        public bool HasAuthentik { get; set; }

        public class InputModel
        {
            [Required(ErrorMessage = "Введите логин")]
            public string UserName { get; set; } = "";

            [Required(ErrorMessage = "Введите пароль")]
            [DataType(DataType.Password)]
            public string Password { get; set; } = "";
        }

        public async Task OnGetAsync(string? returnUrl = null, string? remoteError = null)
        {
            ReturnUrl = returnUrl;
            await LoadExternalSchemesAsync();

            if (!string.IsNullOrEmpty(remoteError))
            {
                ModelState.AddModelError(string.Empty, $"Ошибка Authentik: {remoteError}");
            }
        }

        public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
        {
            returnUrl ??= Url.Content("~/");
            ReturnUrl = returnUrl;
            await LoadExternalSchemesAsync();

            if (ModelState.IsValid)
            {
                var result = await _signInManager.PasswordSignInAsync(
                    Input.UserName, Input.Password, true, lockoutOnFailure: false);

                if (result.Succeeded)
                {
                    return LocalRedirect(returnUrl);
                }

                if (result.IsLockedOut)
                {
                    ModelState.AddModelError(string.Empty, "Учетная запись заблокирована.");
                    return Page();
                }

                ModelState.AddModelError(string.Empty, "Неверный логин или пароль.");
            }

            return Page();
        }

        public IActionResult OnPostExternalLogin(string? returnUrl = null)
        {
            var redirectUrl = Url.Page("/Account/ExternalLogin", pageHandler: "Callback", values: new { returnUrl });
            var properties = _signInManager.ConfigureExternalAuthenticationProperties("Authentik", redirectUrl);
            return new ChallengeResult("Authentik", properties);
        }

        private async Task LoadExternalSchemesAsync()
        {
            var schemes = await _signInManager.GetExternalAuthenticationSchemesAsync();
            HasAuthentik = schemes.Any(s => s.Name == "Authentik");
        }
    }
}