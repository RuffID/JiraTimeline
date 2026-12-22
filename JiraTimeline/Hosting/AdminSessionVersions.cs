using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace JiraTimeline.Hosting;

/// <summary>Сохраняет только последнюю версию сеансов и защищённый отпечаток пары Bootstrap.</summary>
public class AdminSessionVersions(DirectoryInfo directory, IDataProtectionProvider protection)
{
    private readonly string _path = Path.Combine(directory.FullName, "admin-sessions.bin");
    private readonly IDataProtector _protector = protection.CreateProtector("JiraTimeline.AdminSessions.v1");

    /// <summary>Восстанавливает версию только при старте с той же парой. Каждая смена получает новую версию.</summary>
    public string Resolve(BootstrapOptions credentials, bool initial)
    {
        byte[] pair = JsonSerializer.SerializeToUtf8Bytes(new[] { credentials.Login, credentials.Password });
        byte[] fingerprint = SHA256.HashData(pair);
        if (initial && File.Exists(_path))
        {
            byte[] data = _protector.Unprotect(File.ReadAllBytes(_path));
            SessionState state = JsonSerializer.Deserialize<SessionState>(data)
                ?? throw new InvalidDataException("Не удалось прочитать версию сеансов.");

            if (CryptographicOperations.FixedTimeEquals(state.Fingerprint, fingerprint))
            {
                return state.Version;
            }
        }

        SessionState next = new(Guid.NewGuid().ToString("N"), fingerprint);
        byte[] encrypted = _protector.Protect(JsonSerializer.SerializeToUtf8Bytes(next));
        string temporary = _path + ".tmp";

        File.WriteAllBytes(temporary, encrypted);
        File.Move(temporary, _path, overwrite: true);

        return next.Version;
    }

    /// <summary>Версия последней принятой пары внутри защищённого файла.</summary>
    private record SessionState(string Version, byte[] Fingerprint);
}
