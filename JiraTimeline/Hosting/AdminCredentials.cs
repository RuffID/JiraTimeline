using System.Security.Claims;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace JiraTimeline.Hosting;

/// <summary>Меняет реквизиты целиком без перезагрузки настроек подключения.</summary>
public class AdminCredentials : IDisposable
{
    public const string VERSION_CLAIM = "credentials-version";
    private const string INVALID = "Проверьте Bootstrap. Логин от 1 до 200 символов, пароль от 15 символов и отличается от логина.";
    private readonly ILogger<AdminCredentials> _logger;
    private readonly IDisposable _watch;
    private readonly Lock _gate = new();
    private volatile BootstrapOptions _value;

    public BootstrapOptions Value => _value;

    /// <summary>Проверяет исходный файл и наблюдает только за закрытой конфигурацией узла.</summary>
    public AdminCredentials(IFileProvider files, ILogger<AdminCredentials> logger)
    {
        _logger = logger;
        _value = new BootstrapOptions();
        const string PATH = "Config/config.json";
        _watch = ChangeToken.OnChange(() => files.Watch(PATH), Reload);
        Reload();
        if (!_value.IsValid())
        {
            _watch.Dispose();
            throw new InvalidOperationException(INVALID);
        }

        void Reload()
        {
            lock (_gate)
            {
                try
                {
                    using Stream stream = files.GetFileInfo(PATH).CreateReadStream();
                    using ConfigurationRoot config = (ConfigurationRoot)new ConfigurationBuilder().AddJsonStream(stream).Build();
                    TryChange(config.GetSection("Bootstrap").Get<BootstrapOptions>());
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                    or FormatException or InvalidOperationException or System.Text.Json.JsonException)
                {
                    _logger.LogError("Не удалось прочитать Bootstrap. Тип ошибки {Kind}", error.GetType().Name);
                }
            }
        }
    }

    /// <summary>Оставляет прежнюю пару при ошибке или повторной записи без изменений.</summary>
    private void TryChange(BootstrapOptions? next)
    {
        if (next is null || !next.IsValid())
        {
            _logger.LogError(INVALID);
            return;
        }

        if (_value.Login == next.Login && _value.Password == next.Password)
        {
            return;
        }

        _value = next;
        _logger.LogInformation("Применены реквизиты администратора. Старые сеансы отозваны.");
    }

    /// <summary>Отсекает билеты предыдущей пары, в том числе после возврата старого пароля.</summary>
    public bool Current(ClaimsPrincipal? user)
    {
        return user?.HasClaim(VERSION_CLAIM, Value.Version) == true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _watch.Dispose();
    }
}
