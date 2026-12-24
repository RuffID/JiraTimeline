using System.Net;

namespace JiraTimeline.Tests;

/// <summary>Имитирует загрузку файлов Jira и фиксирует фактические запросы за изображениями.</summary>
internal sealed class ImageClient : HttpMessageHandler, IHttpClientFactory
{
    public const string NO_CHANGES = """{"startAt":0,"total":0,"isLast":true,"values":[]}""";
    public List<string> Paths { get; } = [];
    public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
    public Func<HttpRequestMessage, CancellationToken, HttpResponseMessage>? Reply { get; init; }
    public byte[] Bytes { get; init; } = [137, 80, 78, 71, 13, 10, 26, 10];

    /// <inheritdoc />
    public HttpClient CreateClient(string name)
    {
        return new HttpClient(this, false) { BaseAddress = new Uri("https://example.atlassian.net/rest/api/3/") };
    }

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Paths.Add(request.RequestUri!.PathAndQuery);

        if (Reply is not null)
        {
            return Task.FromResult(Reply(request, ct));
        }

        ByteArrayContent content = new(Bytes);
        content.Headers.ContentType = new("image/png");

        if (request.RequestUri.AbsolutePath.Contains("attachment"))
        {
            content.Headers.ContentType = new("application/octet-stream");
        }

        return Task.FromResult(new HttpResponseMessage(Status) { Content = content });
    }
}
