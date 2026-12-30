using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

internal sealed record LatestRelease(string Version, Uri PageUri);

internal static class LatestReleaseChecker
{
    private static readonly HttpClient Client = CreateClient();
    private static readonly Uri ApiUri = new("https://api.github.com/repos/cstalder/RacerSBridge/releases/latest");

    internal static Version CurrentVersion => typeof(LatestReleaseChecker).Assembly.GetName().Version ?? new Version(0, 0);

    internal static async Task<LatestRelease?> CheckAsync(CancellationToken cancellationToken = default)
    {
        using var response = await Client.GetAsync(ApiUri, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        response.EnsureSuccessStatusCode();
        await using var content = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(content, cancellationToken: cancellationToken);

        string? tag = document.RootElement.TryGetProperty("tag_name", out var tagElement)
            ? tagElement.GetString()
            : null;
        string? htmlUrl = document.RootElement.TryGetProperty("html_url", out var urlElement)
            ? urlElement.GetString()
            : null;
        string versionText = tag?.TrimStart('v', 'V') ?? string.Empty;

        if (!Version.TryParse(versionText, out var latestVersion)
            || latestVersion <= CurrentVersion
            || !Uri.TryCreate(htmlUrl, UriKind.Absolute, out var pageUri))
            return null;

        return new LatestRelease(latestVersion.ToString(3), pageUri);
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RacerSBridge", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }
}
