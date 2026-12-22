using System.Net.Http.Headers;
using System.Text;
using HttpClientLibrary.Abstractions;
using HttpClientLibrary.Clients;
using JiraTimeline.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace JiraTimeline.Infrastructure.Jira;

/// <summary>Связывает прикладные источники Jira с изолированными HTTP-клиентами.</summary>
public static class JiraRegistration
{
    /// <summary>Запрещает редиректы и логирование содержимого ответов Jira.</summary>
    public static void AddJira(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<JiraOptions>().Bind(config.GetRequiredSection("Jira"))
            .PostConfigure(value => value.Site = value.Site.ToLowerInvariant())
            .Validate(value => value.IsValid(), "Проверьте параметры Jira Cloud.").ValidateOnStart();

        services.AddHttpClient("Jira", (provider, http) =>
        {
            JiraOptions jira = provider.GetRequiredService<IOptions<JiraOptions>>().Value;
            string pair = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{jira.Email}:{jira.ApiToken}"));
            http.BaseAddress = jira.ApiBase();
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", pair);
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            http.Timeout = TimeSpan.FromSeconds(60);
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        });

        services.AddScoped<IHttpApiClient>(provider =>
        {
            HttpClient http = provider.GetRequiredService<IHttpClientFactory>().CreateClient("Jira");
            return new HttpApiClient(http, NullLogger<HttpApiClient>.Instance);
        });
        services.AddSingleton<PriorityCache>();
        services.AddScoped<IJiraSource, JiraReader>();
        services.AddScoped<IDiscussionSource, DiscussionReader>();
        services.AddScoped<IImageSource, ImageReader>();
        services.AddHttpClient<IAvatarReader, AvatarReader>().RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false
            });
    }
}
