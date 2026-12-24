using AppUltimator.Core.Sources;

namespace AppUltimator.Core.Infrastructure;

internal static class WebRequests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    /// <summary>For short answers. A website that hangs gives a clear error instead of holding up a search.</summary>
    public static async Task<HttpResponseMessage> AskAsync(this HttpClient http, string url, string siteName, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Patience);
        try
        {
            return await http.GetAsync(new Uri(url), timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SourceException($"{siteName} did not answer in time.");
        }
        catch (HttpRequestException)
        {
            throw new SourceException($"{siteName} could not be reached. Check your connection.");
        }
    }
}
