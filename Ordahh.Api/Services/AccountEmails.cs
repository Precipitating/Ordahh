using System.Net;

namespace Ordahh.Api.Services;

public static class AccountEmails
{
    private const string Brand = "Ordahh";

    public static EmailMessage VerifyEmail(string to, string name, string link) =>
        WithLink(to, "Confirm your email address", name,
            "Thanks for creating an account. Please confirm your email address.",
            "Confirm email address", link,
            "This link works for 24 hours. If you did not create an account, you can ignore this email.");

    public static EmailMessage ConfirmNewEmail(string to, string name, string link) =>
        WithLink(to, "Confirm your new email address", name,
            "You asked to use this address for your account. Confirm it to finish the change.",
            "Confirm new email", link,
            "This link works for 24 hours. If you did not ask for this, you can ignore this email and nothing will change.");

    public static EmailMessage ResetPassword(string to, string name, string link) =>
        WithLink(to, "Reset your password", name,
            "We received a request to reset your password.",
            "Choose a new password", link,
            "This link works for 1 hour and can be used once. If you did not ask for this, you can ignore this email.");

    public static EmailMessage PasswordChanged(string to, string name) =>
        Notice(to, "Your password was changed", name,
            "The password for your account was just changed. If this was you, there is nothing to do. " +
            "If it was not, reset your password straight away using \"Forgot password\" on the sign-in page.");

    public static EmailMessage EmailChanged(string oldEmail, string name, string newEmail) =>
        Notice(oldEmail, "Your email address was changed", name,
            $"The email address on your account was changed to {newEmail}. " +
            "If this was not you, reset your password straight away and contact us.");

    private static EmailMessage WithLink(
        string to, string subject, string name, string intro, string button, string link, string footer)
    {
        var text = $"Hi {name},\n\n{intro}\n\n{button}:\n{link}\n\n{footer}\n\n{Brand}";

        var html = $"""
            <div style="font-family:Arial,sans-serif;max-width:480px;margin:0 auto;color:#1f2328;line-height:1.5">
              <h2 style="margin:0 0 16px">{Brand}</h2>
              <p>Hi {Enc(name)},</p>
              <p>{Enc(intro)}</p>
              <p><a href="{Enc(link)}" style="display:inline-block;padding:12px 20px;background:#c2410c;color:#ffffff;text-decoration:none;border-radius:8px;font-weight:bold">{Enc(button)}</a></p>
              <p style="color:#6b6560;font-size:13px">If the button does not work, copy this link into your browser:<br>{Enc(link)}</p>
              <p style="color:#6b6560;font-size:13px">{Enc(footer)}</p>
            </div>
            """;

        return new EmailMessage(to, subject, html, text);
    }

    private static EmailMessage Notice(string to, string subject, string name, string body)
    {
        var text = $"Hi {name},\n\n{body}\n\n{Brand}";

        var html = $"""
            <div style="font-family:Arial,sans-serif;max-width:480px;margin:0 auto;color:#1f2328;line-height:1.5">
              <h2 style="margin:0 0 16px">{Brand}</h2>
              <p>Hi {Enc(name)},</p>
              <p>{Enc(body)}</p>
            </div>
            """;

        return new EmailMessage(to, subject, html, text);
    }

    private static string Enc(string value) => WebUtility.HtmlEncode(value);
}