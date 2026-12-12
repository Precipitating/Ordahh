using Ordahh.Api.Services;
using System.Text.RegularExpressions;

public class FakeEmailSender : IEmailSender
{
    private readonly List<EmailMessage> _sent = new();

    public IReadOnlyList<EmailMessage> Sent
    {
        get { lock (_sent) return _sent.ToList(); }
    }

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        lock (_sent) _sent.Add(message);
        return Task.CompletedTask;
    }

    // the token inside the newest email sent to this address
    public string TokenFor(string to)
    {
        var message = Sent.Last(m => m.To == to);
        return Regex.Match(message.TextBody, @"token=([A-Za-z0-9_\-]+)").Groups[1].Value;
    }
}