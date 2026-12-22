using JiraTimeline.Application;
using JiraTimeline.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JiraTimeline.Pages;

/// <summary>Отдельная страница входа без данных отчёта.</summary>
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class LoginModel(AdminSession session) : PageModel
{
    /// <summary>Возвращает администратора с активной сессией в отчёт.</summary>
    public IActionResult OnGet()
    {
        if (Dashboard.IsAdmin(User))
        {
            return RedirectToPage("/Index");
        }

        return Page();
    }

    /// <summary>Проверяет учётную запись Bootstrap и сохраняет вход только по выбору администратора.</summary>
    public async Task<JsonResult> OnPostLoginAsync(
        [FromForm] string? login, [FromForm] string? password, [FromForm] bool rememberMe = false)
    {
        return (await session.LoginAsync(HttpContext, login, password, rememberMe)).ToJson();
    }
}
