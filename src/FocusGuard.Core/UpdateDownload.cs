using System.Net;
using System.Net.Http.Headers;

namespace FocusGuard.Core;

/// <summary>Downloads an update on a slow or busy network: gives up on a connection that has gone quiet, and carries on from what it has.</summary>
public static class UpdateDownload
{
    /// <summary>
    /// Leaves the file at <paramref name="path"/>, or throws. What was downloaded is kept then, for the next time. The caller
    /// checks the contents.
    /// </summary>
    /// <param name="size">What the signed feed says. Nothing longer is accepted.</param>
    /// <param name="quiet">How long nothing may arrive before the connection is dropped.</param>
    /// <param name="longest">How long it may take altogether, so that a trickle doesn't hold up later checks for ever.</param>
    /// <param name="attempts">How many connections in a row may bring nothing new.</param>
    public static async Task GetAsync(HttpClient http, string url, string path, long size, TimeSpan quiet, TimeSpan longest, int attempts, TimeSpan between, Action<int> percent, CancellationToken ct)
    {
        using var whole = CancellationTokenSource.CreateLinkedTokenSource(ct);
        whole.CancelAfter(longest);
        try { await GetPartsAsync(http, url, path, size, quiet, attempts, between, percent, whole.Token); }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { throw new IOException("The download takes too long.", ex); }
    }

    private static async Task GetPartsAsync(HttpClient http, string url, string path, long size, TimeSpan quiet, int attempts, TimeSpan between, Action<int> percent, CancellationToken ct)
    {
        if (File.Exists(path) && new FileInfo(path).Length > size) File.Delete(path);
        for (var failed = 0; ;)
        {
            var had = Have(path);
            if (had == size) return;
            try
            {
                await ConnectAsync(http, url, path, size, quiet, percent, ct);
                if (Have(path) == size) return;
                throw new IOException("The download ended early.");
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                failed = Have(path) > had ? 0 : failed + 1;
                if (failed >= attempts) throw new IOException("The download keeps stopping.", ex);
            }
            await Task.Delay(between, ct);
        }
    }

    private static long Have(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

    private static async Task ConnectAsync(HttpClient http, string url, string path, long size, TimeSpan quiet, Action<int> percent, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(quiet);
        var total = Have(path);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (total > 0) request.Headers.Range = new RangeHeaderValue(total, null);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        response.EnsureSuccessStatusCode();
        // A server that doesn't do parts sends the whole file again.
        if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != total) total = 0;
        await using var source = await response.Content.ReadAsStreamAsync(limit.Token);
        await using var file = new FileStream(path, total == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write);
        var buffer = new byte[81920];
        while (true)
        {
            limit.CancelAfter(quiet);
            var read = await source.ReadAsync(buffer, limit.Token);
            if (read == 0) return;
            total += read;
            if (total > size) throw new InvalidDataException("The download is bigger than the update feed says.");
            await file.WriteAsync(buffer.AsMemory(0, read), ct);
            percent((int)(total * 100 / size));
        }
    }
}
