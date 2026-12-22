using JiraTimeline.Application;

namespace JiraTimeline.Hosting;

/// <summary>Единственная учётная запись сайта из закрытого файла конфигурации.</summary>
public class BootstrapOptions
{
    public string Login { get; set; } = "";
    public string Password { get; set; } = "";
    public string Version { get; internal set; } = "";

    /// <summary>Проверяет пригодность пары для формы входа до переключения сеансов.</summary>
    public bool IsValid()
    {
        return AccountCredentialRules.IsValid(Login, Password, []);
    }
}
