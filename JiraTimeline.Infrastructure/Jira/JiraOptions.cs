using System.Net.Mail;
using System.Text.RegularExpressions;

namespace JiraTimeline.Infrastructure.Jira;

/// <summary>Параметры единственного источника Jira Cloud.</summary>
public class JiraOptions
{
    public string Site { get; set; } = "";
    public string Email { get; set; } = "";
    public string ApiToken { get; set; } = "";
    public string WebhookSecret { get; set; } = "";

    /// <summary>Ограничивает адрес передачи обычного токена сайтом Jira Cloud.</summary>
    public bool IsValid()
    {
        if (!Regex.IsMatch(Site, @"\Ahttps://[a-z0-9][a-z0-9-]*\.atlassian\.net\z", RegexOptions.IgnoreCase)
            || !MailAddress.TryCreate(Email, out _) || string.IsNullOrWhiteSpace(ApiToken))
        {
            return false;
        }

        return true;
    }

    /// <summary>Использует REST API самого сайта с обычным API-токеном.</summary>
    public Uri ApiBase()
    {
        return new Uri($"{Site}/rest/api/3/");
    }
}
