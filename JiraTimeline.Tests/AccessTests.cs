using System.Net;
using System.Security.Claims;
using System.Text.Json;
using JiraTimeline.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace JiraTimeline.Tests;

/// <summary>Проверяет вход и границу прокси без запуска сайта, сети и чтения рабочего файла.</summary>
public class AccessTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();

    /// <inheritdoc />
    public void Dispose()
    {
        _root.Delete(recursive: true);
    }

    /// <summary>Невалидная правка не меняет сессию, действительная отзывает даже старую пару после возврата.</summary>
    [Fact]
    public void RotatesOnlyValidCredentials()
    {
        // Arrange
        ConfigurationFile file = new();
        const string FIRST = "Test1!ab";
        file.Change(FIRST);
        AdminSessionVersions versions = new(_root, new EphemeralDataProtectionProvider());
        using AdminCredentials credentials = new(file, versions, NullLogger<AdminCredentials>.Instance);
        ClaimsPrincipal original = Ticket(credentials);

        // Act
        file.Change(FIRST);
        file.Change("MissingDigitsHere!");
        file.Change("Valid1!password", "abc");
        file.Change("administrator-test");
        file.Change(null);

        // Assert
        Assert.True(credentials.Current(original));
        Assert.Equal(FIRST, credentials.Value.Password);
        Assert.Equal("administrator-test", credentials.Value.Login);

        // Act
        const string SECOND = "Next2!password";
        file.Change(SECOND);
        ClaimsPrincipal current = Ticket(credentials);

        // Assert
        Assert.False(credentials.Current(original));
        Assert.True(credentials.Current(current));
        Assert.Equal(SECOND, credentials.Value.Password);

        // Act
        file.Change(FIRST);

        // Assert
        Assert.False(credentials.Current(original));
        Assert.False(credentials.Current(current));
    }

    /// <summary>Запрещает старт без исходного пригодного пароля.</summary>
    [Theory]
    [InlineData("short")]
    [InlineData("MissingDigitsHere!")]
    public void StopsOnInvalidInitialCredentials(string password)
    {
        // Arrange
        ConfigurationFile file = new();
        file.Change(password);
        AdminSessionVersions versions = new(_root, new EphemeralDataProtectionProvider());

        // Act
        Exception? error = Record.Exception(() => new AdminCredentials(file, versions, NullLogger<AdminCredentials>.Instance));

        // Assert
        Assert.IsType<InvalidOperationException>(error);
        Assert.DoesNotContain(password, error.Message);
        Assert.Empty(_root.EnumerateFiles());
    }

    /// <summary>Проверяет доверенный адрес, прямое обращение, отключение и лишний переход.</summary>
    [Theory]
    [InlineData(true, "192.0.2.1", "198.51.100.5", "https")]
    [InlineData(true, "192.0.2.2", "192.0.2.2", "http")]
    [InlineData(false, "192.0.2.1", "192.0.2.1", "http")]
    public async Task RespectsProxyBoundary(bool enabled, string remote, string expected, string scheme)
    {
        // Arrange
        ProxySettings settings = new() { Enabled = enabled, KnownProxies = ["192.0.2.1"] };
        ForwardedHeadersOptions options = settings.Build();
        DefaultHttpContext request = new();
        request.Connection.RemoteIpAddress = IPAddress.Parse(remote);
        request.Request.Scheme = "http";
        request.Request.Headers["X-Forwarded-For"] = "203.0.113.1, 198.51.100.5";
        request.Request.Headers["X-Forwarded-Proto"] = "http, https";
        request.Request.Headers["X-Forwarded-Host"] = "spoof.invalid";
        ForwardedHeadersMiddleware middleware = new(_ => Task.CompletedTask, NullLoggerFactory.Instance, Options.Create(options));

        // Act
        await middleware.Invoke(request);

        // Assert
        Assert.Equal(expected, request.Connection.RemoteIpAddress.ToString());
        Assert.Equal(scheme, request.Request.Scheme);
        Assert.False(request.Request.Host.HasValue);
    }

    /// <summary>Пустые, глобальные и неверные источники отклоняются.</summary>
    [Theory]
    [InlineData("", "", 1)]
    [InlineData("bad", "", 1)]
    [InlineData("", "0.0.0.0/0", 1)]
    [InlineData("", "::/0", 1)]
    [InlineData("192.0.2.1", "", 0)]
    public void RejectsUntrustedProxy(string ip, string network, int limit)
    {
        // Arrange
        ProxySettings settings = new() { Enabled = true, ForwardLimit = limit };
        if (ip.Length > 0)
        {
            settings.KnownProxies = [ip];
        }

        if (network.Length > 0)
        {
            settings.KnownNetworks = [network];
        }

        // Act
        Exception? error = Record.Exception(() => settings.Build());

        // Assert
        Assert.IsType<InvalidOperationException>(error);
    }

    /// <summary>Создаёт билет текущей версии.</summary>
    private static ClaimsPrincipal Ticket(AdminCredentials credentials)
    {
        return new ClaimsPrincipal(new ClaimsIdentity([new Claim(AdminCredentials.VERSION_CLAIM, credentials.Value.Version)]));
    }

    /// <summary>Имитирует событие изменения конфигурации в памяти.</summary>
    private class ConfigurationFile : IFileProvider, IFileInfo
    {
        private CancellationTokenSource _source = new();
        private byte[] _bytes = [];
        public bool Exists => true;
        public long Length => _bytes.Length;
        public string? PhysicalPath => null;
        public string Name => "config.json";
        public DateTimeOffset LastModified => DateTimeOffset.UnixEpoch;
        public bool IsDirectory => false;

        /// <summary>Передаёт новую пару либо повреждённый JSON.</summary>
        public void Change(string? password, string login = "administrator-test")
        {
            _bytes = JsonSerializer.SerializeToUtf8Bytes(new { Bootstrap = new { Login = login, Password = password } });
            if (password is null)
            {
                _bytes = "{"u8.ToArray();
            }

            using CancellationTokenSource previous = _source;
            _source = new CancellationTokenSource();
            previous.Cancel();
        }

        /// <inheritdoc />
        public Stream CreateReadStream()
        {
            return new MemoryStream(_bytes);
        }

        /// <inheritdoc />
        public IChangeToken Watch(string filter)
        {
            return new CancellationChangeToken(_source.Token);
        }

        /// <inheritdoc />
        public IFileInfo GetFileInfo(string subpath)
        {
            return this;
        }

        /// <inheritdoc />
        public IDirectoryContents GetDirectoryContents(string subpath)
        {
            throw new NotSupportedException();
        }
    }
}
