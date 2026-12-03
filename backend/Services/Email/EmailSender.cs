using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Journal.Services.Email;

public record EmailMessage(string To, string Subject, string Text, string Html, string? UnsubscribeUrl = null);

public interface IEmailSender
{
    /// <summary>True once the server owner has set an SMTP host and a from-address.</summary>
    bool IsConfigured { get; }
    Task SendAsync(EmailMessage message, CancellationToken ct = default);
}

/// <summary>
/// Sends email through the SMTP server in configuration: Smtp:Host, Smtp:Port,
/// Smtp:Username, Smtp:Password, Smtp:From, Smtp:Security (starttls | ssl | none).
/// Smtp:AllowInvalidCertificate=true accepts any server certificate (a
/// self-signed home mail server). Off by default: without the check, anyone
/// between the app and the mail server could pose as it and read the SMTP
/// password and the emails.
/// </summary>
public class SmtpEmailSender(IConfiguration config, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    private string? Get(string key) => string.IsNullOrWhiteSpace(config[key]) ? null : config[key]!.Trim();

    public bool IsConfigured => Get("Smtp:Host") is not null && Get("Smtp:From") is not null;

    public async Task SendAsync(EmailMessage m, CancellationToken ct = default)
    {
        if (!IsConfigured) throw new InvalidOperationException("Email isn't set up on the server (SMTP_HOST / SMTP_FROM).");

        var message = new MimeMessage();
        var from = MailboxAddress.Parse(Get("Smtp:From")!);
        if (string.IsNullOrEmpty(from.Name)) from.Name = config["App:Name"] ?? "Journal";
        message.From.Add(from);
        message.To.Add(MailboxAddress.Parse(m.To));
        message.Subject = m.Subject;
        if (m.UnsubscribeUrl is not null)
        {
            // One-click unsubscribe (RFC 8058): mail apps show an "Unsubscribe" button that POSTs here.
            message.Headers.Add("List-Unsubscribe", $"<{m.UnsubscribeUrl}>");
            message.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        }
        message.Headers.Add("Auto-Submitted", "auto-generated");
        message.Body = new BodyBuilder { TextBody = m.Text, HtmlBody = m.Html }.ToMessageBody();

        var security = (Get("Smtp:Security") ?? "starttls").ToLowerInvariant() switch
        {
            "ssl" or "tls" => SecureSocketOptions.SslOnConnect,
            "none" => SecureSocketOptions.None,
            _ => SecureSocketOptions.StartTls,
        };
        var port = int.TryParse(Get("Smtp:Port"), out var p) ? p : security == SecureSocketOptions.SslOnConnect ? 465 : 587;

        using var client = new SmtpClient { Timeout = 30_000 };
        if (config.GetValue<bool>("Smtp:AllowInvalidCertificate"))
            client.ServerCertificateValidationCallback = (_, _, _, errors) =>
            {
                if (errors != System.Net.Security.SslPolicyErrors.None)
                    logger.LogDebug("Accepting SMTP server certificate despite {Errors} (Smtp:AllowInvalidCertificate)", errors);
                return true;
            };
        await client.ConnectAsync(Get("Smtp:Host") ?? throw new InvalidOperationException("Smtp:Host isn't set."), port, security, ct);
        if (Get("Smtp:Username") is string user)
            await client.AuthenticateAsync(user, Get("Smtp:Password") ?? "", ct);
        await client.SendAsync(message, ct);
        await client.DisconnectAsync(true, ct);
        logger.LogInformation("Sent \"{Subject}\" email", m.Subject);
    }
}
