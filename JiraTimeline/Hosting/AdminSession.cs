using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using JiraTimeline.Application;
using JiraTimeline.Application.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;

namespace JiraTimeline.Hosting;

/// <summary>Вход одного администратора без базы пользователей и ролей.</summary>
public class AdminSession(IOptions<BootstrapOptions> credentials, ILogger<AdminSession> logger, TimeProvider clock)
{
    private const string SCHEME = CookieAuthenticationDefaults.AuthenticationScheme;

    /// <summary>Проверяет обе части пары без записи ввода в журнал.</summary>
    public async Task<ServiceResult<string>> LoginAsync(
        HttpContext context, string? login, string? password, bool rememberMe = false)
    {
        BootstrapOptions current = credentials.Value;
        bool correctLogin = Same(current.Login, login);
        bool correctPassword = Same(current.Password, password);
        if (!correctLogin || !correctPassword)
        {
            logger.LogWarning("Отклонена попытка входа");
            return ServiceResult<string>.Fail(ServiceError.Unauthorized);
        }

        ClaimsIdentity identity = new([new Claim(ClaimTypes.NameIdentifier, "bootstrap"),
            new Claim(AdminCredentials.VERSION_CLAIM, current.Version)], SCHEME);
        AuthenticationProperties properties = new()
        {
            IsPersistent = rememberMe,
            AllowRefresh = rememberMe
        };
        if (!rememberMe)
        {
            DateTimeOffset issued = clock.GetUtcNow();
            properties.IssuedUtc = issued;
            properties.ExpiresUtc = issued.AddHours(8);
        }

        await context.SignInAsync(SCHEME, new ClaimsPrincipal(identity), properties);
        logger.LogInformation("Администратор вошёл в систему");
        return ServiceResult<string>.Success("bootstrap");
    }

    /// <summary>Аннулирует cookie текущей сессии.</summary>
    public async Task<ServiceResult<string>> LogoutAsync(HttpContext context)
    {
        if (!Dashboard.IsAdmin(context.User))
        {
            return ServiceResult<string>.Fail(ServiceError.Unauthorized);
        }

        await context.SignOutAsync(SCHEME);
        logger.LogInformation("Администратор вышел из системы");
        return ServiceResult<string>.Success("anonymous");
    }

    /// <summary>Сравнивает значения фиксированной длины.</summary>
    private static bool Same(string expected, string? input)
    {
        byte[] left = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        byte[] right = SHA256.HashData(Encoding.UTF8.GetBytes(input ?? ""));
        return CryptographicOperations.FixedTimeEquals(left, right);
    }
}
