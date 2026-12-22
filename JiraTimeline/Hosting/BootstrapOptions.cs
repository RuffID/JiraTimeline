namespace JiraTimeline.Hosting;

/// <summary>Единственная учётная запись сайта из закрытого файла конфигурации.</summary>
public class BootstrapOptions
{
    public string Login { get; set; } = "";
    public string Password { get; set; } = "";
    public string Version { get; } = Guid.NewGuid().ToString("N");

    /// <summary>Проверяет пригодность пары для формы входа до переключения сеансов.</summary>
    public bool IsValid()
    {
        return !string.IsNullOrWhiteSpace(Login) && Login.Length <= 200
            && !string.IsNullOrWhiteSpace(Password) && Password.Length >= 15
            && !string.Equals(Password.Trim(), Login.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
