using System.Security.Cryptography;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using JiraTimeline.Export;
using JiraTimeline.Hosting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JiraTimeline.Pages;

/// <summary>Защищённый отчёт и команды администратора.</summary>
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class IndexModel(AdminSession session, Dashboard dashboard, IAntiforgery csrf,
    ScheduleService schedule, DetailsService details, DiscussionService discussion, ImageService images,
    ReportExport export, ImageCatalog catalog) : PageModel
{
    // Прозрачный GIF 1×1 позволяет показать инициалы при недоступности аватара.
    private static readonly byte[] EMPTY_AVATAR = Convert.FromBase64String(
        "R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAICRAEAOw==");

    /// <summary>Отдаёт книгу текущей выборки или стандартный JSON с причиной отказа.</summary>
    public async Task<IActionResult> OnPostExportAsync([FromBody] ExportQuery? query, CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            query = null;
        }

        ServiceResult<byte[]> result = await export.CreateAsync(User, query, ct);
        if (result.Error is not null)
        {
            return result.ToJson();
        }

        return File(result.Data!, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "JiraTimeline.xlsx");
    }

    /// <summary>Гостя направляет на отдельную страницу входа.</summary>
    public IActionResult OnGet()
    {
        if (!Dashboard.IsAdmin(User))
        {
            return RedirectToPage("/Login");
        }

        return Page();
    }

    /// <summary>Выдаёт токен текущей личности, в том числе после входа и выхода.</summary>
    public JsonResult OnGetSession()
    {
        string? token = csrf.GetAndStoreTokens(HttpContext).RequestToken;
        string? imageScope = catalog.Scope(User, User.FindFirst(AdminCredentials.VERSION_CLAIM)?.Value);

        return new JsonResult(new { success = true, data = new { token, authenticated = Dashboard.IsAdmin(User), imageScope } });
    }

    /// <summary>Отдаёт версии картинок независимо от версии отчёта.</summary>
    public async Task<JsonResult> OnGetImageVersionsAsync(CancellationToken ct)
    {
        return (await catalog.VersionsAsync(User, ct)).ToJson();
    }

    /// <summary>Возвращает только сохранённое описание выбранной редакции задачи.</summary>
    public async Task<JsonResult> OnGetDescriptionAsync(string key, Guid revision, CancellationToken ct)
    {
        return (await details.DescriptionAsync(User, key, revision, ct)).ToJson();
    }

    /// <summary>Возвращает текст списания и дату получения, при первом просмотре обращается к Jira.</summary>
    public async Task<JsonResult> OnGetCommentAsync(string key, string id, CancellationToken ct, Guid? revision = null)
    {
        if (revision.HasValue)
        {
            return (await discussion.PublishedWorklogAsync(User, key, id, revision.Value, ct)).ToJson();
        }

        return (await discussion.WorklogAsync(User, key, id, false, ct)).ToJson();
    }

    /// <summary>По команде пользователя обновляет кэш одного списания.</summary>
    public async Task<JsonResult> OnPostRefreshCommentAsync([FromForm] string key, [FromForm] string id, CancellationToken ct)
    {
        return (await discussion.WorklogAsync(User, key, id, true, ct)).ToJson();
    }

    /// <summary>Отдаёт одну страницу комментариев задачи без предварительной загрузки.</summary>
    public async Task<JsonResult> OnGetCommentsAsync(string key, int start, CancellationToken ct, bool descending = true,
        Guid? revision = null, string? visible = null)
    {
        if (revision.HasValue)
        {
            return (await discussion.PublishedAsync(User, key, revision.Value, start, descending, visible, ct)).ToJson();
        }

        return (await discussion.ListAsync(User, key, start, descending, ct)).ToJson();
    }

    /// <summary>Обновляет только открытую страницу обсуждения в выбранном порядке.</summary>
    public async Task<JsonResult> OnPostRefreshCommentsAsync([FromForm] string key, [FromForm] int start,
        [FromForm] bool descending, CancellationToken ct)
    {
        return (await discussion.ListAsync(User, key, start, descending, ct, refresh: true)).ToJson();
    }

    /// <summary>Отдаёт иконку типа из Jira.</summary>
    public async Task<IActionResult> OnGetTypeIconAsync(string id, CancellationToken ct)
    {
        return ImageResult(await images.TypeIconAsync(User, id, ct), true);
    }

    /// <summary>Возвращает иконку проекта из справочника текущего сайта.</summary>
    public async Task<IActionResult> OnGetProjectIconAsync(string key, CancellationToken ct)
    {
        return ImageResult(await images.ProjectIconAsync(User, key, ct), true);
    }

    /// <summary>Отдаёт изображение только из вложений выбранной задачи.</summary>
    public async Task<IActionResult> OnGetAttachmentAsync(string key, string name, CancellationToken ct)
    {
        return ImageResult(await images.AttachmentAsync(User, key, name, ct));
    }

    /// <summary>Помечает только иконки версией фактически переданных байтов.</summary>
    private IActionResult ImageResult(JiraImage? image, bool versioned = false)
    {
        if (image is null)
        {
            return NotFound();
        }

        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        if (versioned)
        {
            SetImageVersion(image.Bytes);
        }

        return File(image.Bytes, image.MediaType);
    }

    /// <summary>Версию берём из ответа, поскольку картинка могла измениться после чтения списка.</summary>
    private void SetImageVersion(byte[] bytes)
    {
        Response.Headers["X-Image-Version"] = Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    /// <summary>Отдаёт администратору растровый аватар или прозрачную заглушку без записи её в кэш Jira.</summary>
    public async Task<IActionResult> OnGetAvatarAsync(string id, CancellationToken ct)
    {
        if (!Dashboard.IsAdmin(User))
        {
            return NotFound();
        }

        Avatar? avatar = await details.AvatarAsync(User, id, ct);
        Response.Headers.XContentTypeOptions = "nosniff";
        if (avatar is null)
        {
            return File(EMPTY_AVATAR, "image/gif");
        }

        SetImageVersion(avatar.Bytes);

        return File(avatar.Bytes, avatar.MediaType);
    }

    /// <summary>Возвращает расписание и серверное время.</summary>
    public async Task<JsonResult> OnGetScheduleAsync(CancellationToken ct)
    {
        return (await schedule.ReadAsync(User, ct)).ToJson();
    }

    /// <summary>Проверяет и сохраняет ежедневное время загрузки.</summary>
    public async Task<JsonResult> OnPostScheduleAsync([FromForm] bool? enabled, [FromForm] string? time, CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            enabled = null;
        }

        return (await schedule.SaveAsync(User, enabled, time, ct)).ToJson();
    }

    /// <summary>Завершает сессию.</summary>
    public async Task<JsonResult> OnPostLogoutAsync()
    {
        return (await session.LogoutAsync(HttpContext)).ToJson();
    }

    /// <summary>Читает согласованный отчёт.</summary>
    public async Task<JsonResult> OnGetReportAsync(DateTimeOffset start, DateTimeOffset end, bool done,
        int offset, Guid version, CancellationToken ct, bool created = false, bool all = false)
    {
        if (!ModelState.IsValid)
        {
            return ServiceResult<Report>.Fail(ServiceError.InvalidRange).ToJson();
        }

        ReportWindow window = new(start.ToUniversalTime(), end.ToUniversalTime(), done, offset, version, created, all);

        return (await dashboard.ReadAsync(User, ct, window)).ToJson();
    }

    /// <summary>Загружает страницу выбранного справочника с поиском.</summary>
    public async Task<JsonResult> OnGetCatalogAsync(string kind, string? search, int offset,
        Guid version, CancellationToken ct)
    {
        return (await dashboard.CatalogAsync(User, kind, search, offset, version, ct)).ToJson();
    }

    /// <summary>Ставит обновление в очередь.</summary>
    public JsonResult OnPostSync(bool full = false)
    {
        return dashboard.Start(User, full).ToJson();
    }

    /// <summary>Обновляет из Jira только открытую задачу с её списаниями.</summary>
    public async Task<JsonResult> OnPostRefreshIssueAsync([FromForm] string key, [FromForm] Guid version, CancellationToken ct)
    {
        return (await dashboard.RefreshIssueAsync(User, key, version, ct)).ToJson();
    }

    /// <summary>Возвращает состояние фонового обновления.</summary>
    public async Task<JsonResult> OnGetStatusAsync(CancellationToken ct)
    {
        return (await dashboard.StatusAsync(User, ct)).ToJson();
    }

    /// <summary>Принимает подтверждение восстановления для конкретной версии отчёта.</summary>
    public async Task<JsonResult> OnPostRestoreAsync([FromForm] Guid version, CancellationToken ct)
    {
        return (await dashboard.RestoreAsync(User, version, ct)).ToJson();
    }
}
