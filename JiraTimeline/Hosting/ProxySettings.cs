using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace JiraTimeline.Hosting;

/// <summary>Доверяет цепочке исходных адресов только за явно указанным прокси.</summary>
public class ProxySettings
{
    public bool Enabled { get; set; }
    public string[] KnownProxies { get; set; } = [];
    public string[] KnownNetworks { get; set; } = [];
    public int ForwardLimit { get; set; } = 1;

    /// <summary>При выключенной настройке middleware не читает ни одного заголовка.</summary>
    public ForwardedHeadersOptions Build()
    {
        ForwardedHeadersOptions options = new() { ForwardedHeaders = ForwardedHeaders.None };
        if (!Enabled)
        {
            return options;
        }

        if (ForwardLimit < 1 || KnownProxies.Length + KnownNetworks.Length == 0)
        {
            throw new InvalidOperationException("Для ForwardedHeaders задайте доверенный адрес и положительный ForwardLimit.");
        }

        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (string value in KnownProxies)
        {
            if (!IPAddress.TryParse(value, out IPAddress? ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
            {
                throw new InvalidOperationException("Некорректный адрес в ForwardedHeaders.KnownProxies.");
            }

            options.KnownProxies.Add(ip);
        }

        foreach (string value in KnownNetworks)
        {
            if (!System.Net.IPNetwork.TryParse(value, out System.Net.IPNetwork network) || network.PrefixLength == 0)
            {
                throw new InvalidOperationException("Некорректная сеть в ForwardedHeaders.KnownNetworks.");
            }

            options.KnownIPNetworks.Add(network);
        }

        options.ForwardLimit = ForwardLimit;
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        return options;
    }
}
