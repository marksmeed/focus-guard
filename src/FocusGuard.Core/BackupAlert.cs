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
    private (string Title, string Body, DateTimeOffset At)? _news;

    /// <param name="load">Reads the connected phones, which the main service keeps.</param>
    public BackupAlert(PhoneRelay relay, Func<PhoneLinkData?> load)
    {
        _relay = relay;
        _load = load;
    }

    public bool Waiting => _news is not null;

    /// <summary>Sent at the next <see cref="StepAsync"/>, in place of any that is still waiting.</summary>
    public void Tell(string title, string body, DateTimeOffset now)
    {
        _news = (title, body, now);
        _done.Clear();
    }

    /// <summary>Tries to send what is waiting. Phones that couldn't be told yet are tried again the next time.</summary>
    public async Task StepAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (_news is not { } news) return;
        if (now - news.At > PhoneLink.NewsLife || _load() is not { PcId: { } pc, PcToken: { } token } data) { _news = null; return; }
        Exception? failed = null;
        foreach (var phone in data.Phones.Where(p => p.Push is not null && !_done.Contains(p.Id)))
        {
            try
            {
                var alert = new { title = news.Title, body = LateNews.Dated(news.Body, news.At, now), pc, tag = $"{pc}-news-{PhoneSnapshots.AppId(news.Title)}", open = "activity" };
                await _relay.PushAsync(pc, token, phone.Push!.Endpoint, PhoneLink.Sealed(alert, phone.Push), ct);
                _done.Add(phone.Id);
            }
            catch (RelayException ex) when (ex.Code == "gone") { _done.Add(phone.Id); } // The main service takes its address off the list.
            catch (Exception ex) when (ex is RelayException or HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested)) { failed = ex; }
        }
        if (failed is null) _news = null;
        else throw new HttpRequestException("Not every phone could be told", failed);
    }
}
