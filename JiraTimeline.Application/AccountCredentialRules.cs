using System.Text;

namespace JiraTimeline.Application;

/// <summary>Общие требования к учётным записям сайта, включая администратора Bootstrap.</summary>
public static class AccountCredentialRules
{
    public const int MIN_LOGIN_LENGTH = 4;
    public const int MAX_LOGIN_LENGTH = 20;
    public const int MIN_PASSWORD_LENGTH = 8;
    public const int MAX_PASSWORD_LENGTH = 100;

    /// <summary>Проверяет пару при создании или замене реквизитов с учётом занятых логинов.</summary>
    public static bool IsValid(string? login, string? password,
        IEnumerable<(string Id, string Login)> accounts, string? editingId = null)
    {
        if (!IsLoginAvailable(login, accounts, editingId))
        {
            return false;
        }

        if (password is null || password.Length is < MIN_PASSWORD_LENGTH or > MAX_PASSWORD_LENGTH)
        {
            return false;
        }

        if (string.Equals(password.Trim(), login?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        bool lower = false;
        bool upper = false;
        bool digit = false;
        bool special = false;

        foreach (Rune character in password.EnumerateRunes())
        {
            lower |= Rune.IsLower(character);
            upper |= Rune.IsUpper(character);
            digit |= Rune.IsDigit(character);
            special |= Rune.IsPunctuation(character) || Rune.IsSymbol(character);
        }

        return lower && upper && digit && special;
    }

    /// <summary>При редактировании исключает из сравнения только саму учётную запись.</summary>
    public static bool IsLoginAvailable(string? login,
        IEnumerable<(string Id, string Login)> accounts, string? editingId = null)
    {
        if (string.IsNullOrWhiteSpace(login) || login.Length > MAX_LOGIN_LENGTH)
        {
            return false;
        }

        string candidate = login.Trim();
        if (candidate.Length < MIN_LOGIN_LENGTH)
        {
            return false;
        }

        foreach ((string id, string existing) in accounts)
        {
            if (editingId is not null && id == editingId)
            {
                continue;
            }

            if (string.Equals(candidate, existing.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }
}
