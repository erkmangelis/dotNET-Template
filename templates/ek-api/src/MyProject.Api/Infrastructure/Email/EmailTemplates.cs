using Microsoft.Extensions.Options;

namespace MyProject.Api.Infrastructure.Email;

/// <summary>
/// The account messages the app sends. Each one is rendered by <see cref="EmailLayout"/> into a
/// plain-text and an HTML body from the same parts, with every value HTML-encoded. Add an account
/// message as a new method here; a feature's own messages go in a class of its own that uses the
/// same layout.
/// </summary>
internal sealed class EmailTemplates(IOptions<EmailOptions> options)
{
    private string AppName => options.Value.FromName;

    public EmailMessage ConfirmEmail(string to, string link) => Render(
        to,
        subject: $"Confirm your email for {AppName}",
        paragraphs: ["Confirm your email address to finish creating your account.", "If you did not sign up, ignore this email."],
        action: ("Confirm email", link));

    public EmailMessage ResetPasswordLink(string to, string link) => Render(
        to,
        subject: $"Reset your {AppName} password",
        paragraphs: ["Someone asked to reset the password for this account.", "If it was not you, ignore this email; your password stays the same."],
        action: ("Reset password", link));

    public EmailMessage ResetPasswordCode(string to, string code) => Render(
        to,
        subject: $"Your {AppName} password reset code",
        paragraphs: [$"Your password reset code is {code}.", "If you did not ask for it, ignore this email; your password stays the same."],
        action: null);

    /// <summary>An account an admin made: the person chooses a password with the code.</summary>
    public EmailMessage AccountAdded(string to, string code) => Render(
        to,
        subject: $"Your {AppName} account is ready",
        paragraphs: [$"An admin added you to {AppName} with this email address. Choose your password with this code: {code}", "If you did not expect it, ignore this email; nobody can sign in until a password is chosen."],
        action: null);

#if (UseTenancy)
    /// <summary>An invitation to an organization. The token is pasted into the app, which accepts it for the signed-in account.</summary>
    public EmailMessage Invitation(string to, string organization, string token) => Render(
        to,
        subject: $"You are invited to join {organization} on {AppName}",
        paragraphs: [$"You are invited to join {organization} on {AppName}. Sign in with this email address and use this invitation code to join: {token}", "The code works for 7 days. If you did not expect it, ignore this email."],
        action: null);

#endif
#if (UseNotifications && UseIdentity)
    /// <summary>A notification sent by email: its title as the subject, and a link when it has one.</summary>
    public EmailMessage Notification(string to, string title, string body, string? link) => Render(
        to,
        subject: title,
        paragraphs: [body, $"You get this email because of your {AppName} notification settings."],
        action: link is null ? null : ("Open", link));

#endif
    private EmailMessage Render(string to, string subject, string[] paragraphs, (string Label, string Url)? action) =>
        EmailLayout.Render(to, AppName, new EmailContent(subject, paragraphs, action));
}
