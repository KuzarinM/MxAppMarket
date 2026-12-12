using ChocolateyAppMaker.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ChocolateyAppMaker.Pages.Admin
{
    [Authorize(Roles = "Admin")]
    public class AuthentikLinksModel : PageModel
    {
        private readonly UserManager<IdentityUser> _userManager;
        private readonly AppDbContext _dbContext;

        public AuthentikLinksModel(UserManager<IdentityUser> userManager, AppDbContext dbContext)
        {
            _userManager = userManager;
            _dbContext = dbContext;
        }

        public List<UserLinkRow> Users { get; set; } = new();

        public class UserLinkRow
        {
            public string Id { get; set; } = "";
            public string UserName { get; set; } = "";
            public string? Email { get; set; }
            public string? AuthentikSub { get; set; }
            public bool IsAdmin { get; set; }
            public bool HasPassword { get; set; }
        }

        public async Task OnGetAsync()
        {
            await LoadUsersAsync();
        }

        public async Task<IActionResult> OnPostBindAsync(string userId, string sub)
        {
            sub = sub?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(sub))
            {
                TempData["Error"] = "Укажите пользователя и непустой sub (ProviderKey).";
                return RedirectToPage();
            }

            var targetUser = await _userManager.FindByIdAsync(userId);
            if (targetUser == null)
            {
                TempData["Error"] = "Пользователь не найден.";
                return RedirectToPage();
            }

            var existingOwner = await _userManager.FindByLoginAsync("Authentik", sub);
            if (existingOwner != null)
            {
                TempData["Error"] = existingOwner.Id == targetUser.Id
                    ? "Этот sub уже привязан к выбранному пользователю."
                    : $"Этот sub уже привязан к пользователю '{existingOwner.UserName}'. Используйте перенос.";
                return RedirectToPage();
            }

            var currentLogins = await _userManager.GetLoginsAsync(targetUser);
            if (currentLogins.Any(l => l.LoginProvider == "Authentik"))
            {
                TempData["Error"] = $"У пользователя '{targetUser.UserName}' уже есть привязка Authentik. Сначала отвяжите её.";
                return RedirectToPage();
            }

            var res = await _userManager.AddLoginAsync(
                targetUser,
                new UserLoginInfo("Authentik", sub, "Authentik"));

            TempData[res.Succeeded ? "Message" : "Error"] = res.Succeeded
                ? $"Привязка Authentik ({sub}) добавлена пользователю '{targetUser.UserName}'."
                : "Ошибка привязки: " + string.Join("; ", res.Errors.Select(e => e.Description));

            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostUnbindAsync(string userId)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
            {
                TempData["Error"] = "Пользователь не найден.";
                return RedirectToPage();
            }

            var logins = await _userManager.GetLoginsAsync(user);
            var authentikLogin = logins.FirstOrDefault(l => l.LoginProvider == "Authentik");
            if (authentikLogin == null)
            {
                TempData["Error"] = "У пользователя нет привязки Authentik.";
                return RedirectToPage();
            }

            var res = await _userManager.RemoveLoginAsync(
                user,
                authentikLogin.LoginProvider,
                authentikLogin.ProviderKey);

            TempData[res.Succeeded ? "Message" : "Error"] = res.Succeeded
                ? $"Привязка Authentik отвязана от пользователя '{user.UserName}'."
                : "Ошибка отвязки: " + string.Join("; ", res.Errors.Select(e => e.Description));

            return RedirectToPage();
        }

        public async Task<IActionResult> OnPostTransferAsync(
            string sourceUserId,
            string targetUserId,
            bool deleteSourceAccount = false)
        {
            if (string.IsNullOrWhiteSpace(sourceUserId) ||
                string.IsNullOrWhiteSpace(targetUserId) ||
                sourceUserId == targetUserId)
            {
                TempData["Error"] = "Выберите корректного исходного и целевого пользователя.";
                return RedirectToPage();
            }

            var sourceUser = await _userManager.FindByIdAsync(sourceUserId);
            var targetUser = await _userManager.FindByIdAsync(targetUserId);

            if (sourceUser == null || targetUser == null)
            {
                TempData["Error"] = "Один из пользователей не найден.";
                return RedirectToPage();
            }

            var sourceLogins = await _userManager.GetLoginsAsync(sourceUser);
            var authentikLogin = sourceLogins.FirstOrDefault(l => l.LoginProvider == "Authentik");
            if (authentikLogin == null)
            {
                TempData["Error"] = $"У '{sourceUser.UserName}' нет привязки Authentik для переноса.";
                return RedirectToPage();
            }

            var targetLogins = await _userManager.GetLoginsAsync(targetUser);
            if (targetLogins.Any(l => l.LoginProvider == "Authentik"))
            {
                TempData["Error"] = $"У целевого пользователя '{targetUser.UserName}' уже есть привязка Authentik.";
                return RedirectToPage();
            }

            var sub = authentikLogin.ProviderKey;

            var removeRes = await _userManager.RemoveLoginAsync(sourceUser, "Authentik", sub);
            if (!removeRes.Succeeded)
            {
                TempData["Error"] = "Не удалось снять привязку с исходного пользователя.";
                return RedirectToPage();
            }

            var addRes = await _userManager.AddLoginAsync(
                targetUser,
                new UserLoginInfo("Authentik", sub, "Authentik"));

            if (!addRes.Succeeded)
            {
                // Возвращаем привязку обратно при ошибке
                await _userManager.AddLoginAsync(sourceUser, new UserLoginInfo("Authentik", sub, "Authentik"));
                TempData["Error"] = "Не удалось добавить привязку целевому пользователю: " +
                                    string.Join("; ", addRes.Errors.Select(e => e.Description));
                return RedirectToPage();
            }

            var deletedNote = "";
            if (deleteSourceAccount)
            {
                var isCurrent = sourceUser.UserName == User.Identity?.Name;
                var isSourceAdmin = await _userManager.IsInRoleAsync(sourceUser, "Admin");
                var hasPwd = await _userManager.HasPasswordAsync(sourceUser);

                if (!isCurrent && !isSourceAdmin && !hasPwd)
                {
                    await _userManager.DeleteAsync(sourceUser);
                    deletedNote = $" Пустой аккаунт '{sourceUser.UserName}' удалён.";
                }
                else
                {
                    deletedNote = $" Аккаунт '{sourceUser.UserName}' не удалён (имеет пароль, права Admin или текущая сессия).";
                }
            }

            TempData["Message"] = $"sub '{sub}' перенесён от '{sourceUser.UserName}' к '{targetUser.UserName}'.{deletedNote}";
            return RedirectToPage();
        }

        private async Task LoadUsersAsync()
        {
            var users = await _userManager.Users.OrderBy(u => u.UserName).ToListAsync();
            var authentikLogins = await _dbContext.UserLogins
                .Where(l => l.LoginProvider == "Authentik")
                .ToDictionaryAsync(l => l.UserId, l => l.ProviderKey);

            Users.Clear();
            foreach (var u in users)
            {
                authentikLogins.TryGetValue(u.Id, out var sub);
                Users.Add(new UserLinkRow
                {
                    Id = u.Id,
                    UserName = u.UserName ?? "",
                    Email = u.Email,
                    AuthentikSub = sub,
                    IsAdmin = await _userManager.IsInRoleAsync(u, "Admin"),
                    HasPassword = await _userManager.HasPasswordAsync(u)
                });
            }
        }
    }
}