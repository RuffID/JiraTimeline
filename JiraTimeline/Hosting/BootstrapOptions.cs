namespace JiraTimeline.Hosting;

/// <summary>Единственная учётная запись сайта из закрытого файла конфигурации.</summary>
public class BootstrapOptions
{
    public string Login { get; set; } = "";
    public string Password { get; set; } = "";
}
