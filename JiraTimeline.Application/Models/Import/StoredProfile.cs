namespace JiraTimeline.Application.Models;

/// <summary>Содержит известные данные профиля без байтов изображения.</summary>
public record StoredProfile(string AccountId, string? DisplayName, string? AvatarUrl, bool? Active, string? AccountType)
{
    /// <summary>Неполный ответ обсуждения не сбрасывает известный адрес и статус пользователя.</summary>
    public JiraUser Merge(JiraUser incoming, bool fullImport)
    {
        string? url = incoming.AvatarUrl;
        if (!fullImport && string.IsNullOrWhiteSpace(url))
        {
            url = AvatarUrl;
        }

        return incoming with
        {
            AvatarUrl = url,
            Active = incoming.Active ?? Active,
            AccountType = incoming.AccountType ?? AccountType
        };
    }
}
