using System.Net;
using System.Net.Mail;

namespace Ordahh.Api.Services;

public record EmailMessage(string To, string Subject, string HtmlBody, string TextBody);

public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default);
}

// Used when Email:Smtp:Host is not configured (local development): nothing is sent,
// the whole message, including its links, is written to the log instead.
public class LogEmailSender : IEmailSender
{
    private readonly ILogger<LogEmailSender> _logger;

    public LogEmailSender(ILogger<LogEmailSender> logger) => _logger = logger;

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        _logger.LogWarning(
            "EMAIL NOT SENT (no SMTP configured)\nTo: {To}\nSubject: {Subject}\n\n{Body}",
            message.To, message.Subject, message.TextBody);
        return Task.CompletedTask;
    }
}

public class SmtpEmailSender : IEmailSender
{
    private readonly IConfiguration _config;

    public SmtpEmailSender(IConfiguration config) => _config = config;

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        var host = _config["Email:Smtp:Host"]
            ?? throw new InvalidOperationException("Email:Smtp:Host is not set.");
        var from = _config["Email:From"]
            ?? throw new InvalidOperationException("Email:From is not set.");

        using var client = new SmtpClient(host, _config.GetValue("Email:Smtp:Port", 587))
        {
            EnableSsl = _config.GetValue("Email:Smtp:UseSsl", true),
        };

        var user = _config["Email:Smtp:User"];
        if (!string.IsNullOrEmpty(user))
            client.Credentials = new NetworkCredential(user, _config["Email:Smtp:Password"]);

        using var mail = new MailMessage
        {
            From = new MailAddress(from, _config["Email:FromName"] ?? "Ordahh"),
            Subject = message.Subject,
            Body = message.TextBody,
            IsBodyHtml = false,
        };
        mail.To.Add(message.To);
        mail.AlternateViews.Add(
            AlternateView.CreateAlternateViewFromString(message.HtmlBody, null, "text/html"));

        await client.SendMailAsync(mail, cancellationToken);
    }
}