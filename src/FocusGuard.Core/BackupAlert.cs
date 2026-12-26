using System.Security.Cryptography;

namespace FocusGuard.Core;

/// <summary>
/// Lets the guard service tell parents' phones that the main service can't start. Normally only the main service talks to
/// the phones (<see cref="PhoneLink"/>), and this doesn't get in its way: it asks for nothing and saves nothing.
/// </summary>
public sealed class BackupAlert
{
    private readonly PhoneRelay _relay;
    private readonly Func<PhoneLinkData?> _load;
    private readonly HashSet<string> _done = new();
    private News? _news;

    private sealed record News(string Title, string Body, string Kind, DateTimeOffset At, bool Over = false);

    /// <param name="load">Reads the connected phones, which the main service keeps. Null when that isn't possible just now.</param>
    public BackupAlert(PhoneRelay relay, Func<PhoneLinkData?> load)
    {
        _relay = relay;
        _load = load;
    }

    public bool Waiting => _news is not null;

    /// <summary>Sent at the next <see cref="StepAsync"/>, in place of any that is still waiting.</summary>
    public void Tell(string title, string body, string kind, DateTimeOffset now)
    {
        _news = new News(title, body, kind, now);
        _done.Clear();
    }

    /// <summary>The main service runs again. Phones that couldn't be told meanwhile hear that it is over. Only the first call counts,
    /// because <paramref name="body"/> says when that was.</summary>
    public void Over(string body)
    {
        if (_news is { Over: false } news) _news = news with { Body = body, Over = true };
    }

    /// <summary>Tries to send what is waiting. Phones that couldn't be told yet are tried again the next time.</summary>
    public async Task StepAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (_news is not { } news) return;
        if (now - news.At > PhoneLink.NewsLife) { _news = null; return; }
        // The file can be in use for a moment.
        if (_load() is not { } data) throw new IOException("The connected phones couldn't be read.");
        Exception? failed = null;
        if (data is { PcId: { } pc, PcToken: { } token })
            foreach (var phone in data.Phones.Where(p => p.Push is not null && !_done.Contains(p.Id)))
            {
                try
                {
                    // One that is over says from when to when itself.
                    var body = news.Over ? news.Body : LateNews.Dated(news.Body, news.At, now);
                    var alert = new { title = news.Title, body, pc, tag = $"{pc}-{WaitingNews.TagFor(news.Kind)}", open = "activity" };
                    await _relay.PushAsync(pc, token, phone.Push!.Endpoint, PhoneLink.Sealed(alert, phone.Push), ct);
                    _done.Add(phone.Id);
                }
                // This phone can't be told, now or later. The main service takes its address off the list.
                catch (Exception ex) when (ex is CryptographicException or FormatException or RelayException { Code: "gone" or "bad endpoint" }) { _done.Add(phone.Id); }
                catch (Exception ex) when (!ct.IsCancellationRequested) { failed = ex; }
            }
        if (failed is not null) throw new HttpRequestException("Not every phone could be told.", failed);
        if (_news == news) _news = null;
    }
}
