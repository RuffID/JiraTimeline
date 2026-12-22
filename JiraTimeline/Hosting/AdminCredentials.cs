using System.Security.Claims;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace JiraTimeline.Hosting;

/// <summary>Меняет реквизиты целиком без перезагрузки настроек подключения.</summary>
public class AdminCredentials : IDisposable
{
    public const string VERSION_CLAIM = "credentials-version";
    private const string INVALID = "Проверьте Bootstrap. Логин от 4 до 20 символов. Пароль от 8 до 100 символов, "
        + "содержит строчную и заглавную буквы, цифру и спецсимвол и отличается от логина.";
    private readonly ILogger<AdminCredentials> _logger;
    private readonly AdminSessionVersions _versions;
    private readonly IDisposable _watch;
    private readonly Lock _gate = new();
    private volatile BootstrapOptions _value;

    public BootstrapOptions Value => _value;

    /// <summary>Проверяет исходный файл и наблюдает только за закрытой конфигурацией узла.</summary>
    public AdminCredentials(IFileProvider files, AdminSessionVersions versions, ILogger<AdminCredentials> logger)
    {
        _logger = logger;
        _versions = versions;
        _value = new BootstrapOptions();
        const string PATH = "Config/config.json";
        _watch = ChangeToken.OnChange(() => files.Watch(PATH), Reload);
        try
        {
            Reload();
            if (!_value.IsValid())
            {
                throw new InvalidOperationException(INVALID);
            }
        }
        catch
        {
            _watch.Dispose();
            throw;
        }

        void Reload()
        {
            lock (_gate)
            {
                BootstrapOptions? next;
                try
                {
                    using Stream stream = files.GetFileInfo(PATH).CreateReadStream();
                    using ConfigurationRoot config = (ConfigurationRoot)new ConfigurationBuilder().AddJsonStream(stream).Build();
                    next = config.GetSection("Bootstrap").Get<BootstrapOptions>();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                    or FormatException or InvalidOperationException or System.Text.Json.JsonException)
                {
                    _logger.LogError("Не удалось прочитать Bootstrap. Тип ошибки {Kind}", error.GetType().Name);
                    return;
                }

                TryChange(next);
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

        bool initial = !_value.IsValid();
        next.Version = _versions.Resolve(next, initial);
        _value = next;

        if (!initial)
        {
            _logger.LogInformation("Administrator credentials changed. Previous sessions revoked.");
        }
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
