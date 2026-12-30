using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;

namespace Acme.Notes.Api.Infrastructure.Email;

/// <summary>What one email says, in parts. <see cref="EmailLayout"/> turns it into text and HTML.</summary>
/// <param name="Subject">The subject line.</param>
/// <param name="Paragraphs">The body, one paragraph each.</param>
/// <param name="Action">One button and its link, or none. The text body repeats the link.</param>
/// <param name="Details">Label and value rows shown as a table under the body (a booking's time, a ticket's number).</param>
/// <param name="Footer">A last line in small print: why the person gets this email.</param>
internal sealed record EmailContent(
    string Subject,
    IReadOnlyList<string> Paragraphs,
    (string Label, string Url)? Action = null,
    IReadOnlyList<(string Label, string Value)>? Details = null,
    string? Footer = null);

/// <summary>
/// The one layout every email uses: a header with the app's name, the paragraphs, an optional
/// button, an optional table of details and a footer. Every value is HTML-encoded here, so a
/// message is built from plain strings and never from HTML. Build the app's own messages with it
/// (a class like <see cref="EmailTemplates"/> per feature) instead of writing HTML by hand.
/// </summary>
internal static class EmailLayout
{
    public static EmailMessage Render(string to, string appName, EmailContent content)
    {
        var html = HtmlEncoder.Default;
        var text = new StringBuilder();
        var body = new StringBuilder();

        foreach (var paragraph in content.Paragraphs)
        {
            text.Append(paragraph).Append("\n\n");
            body.Append(CultureInfo.InvariantCulture, $"""<p style="margin: 0 0 16px">{html.Encode(paragraph)}</p>""");
        }

        if (content.Details is { Count: > 0 } details)
        {
            body.Append("""<table role="presentation" style="border-collapse: collapse; margin: 0 0 16px; width: 100%">""");
            foreach (var (label, value) in details)
            {
                text.Append(label).Append(": ").Append(value).Append('\n');
                body.Append(CultureInfo.InvariantCulture, $"""<tr><td style="padding: 6px 12px 6px 0; color: #555; white-space: nowrap; vertical-align: top">{html.Encode(label)}</td><td style="padding: 6px 0">{html.Encode(value)}</td></tr>""");
            }

            body.Append("</table>");
            text.Append('\n');
        }

        if (content.Action is { } action)
        {
            text.Append(action.Label).Append(": ").Append(action.Url).Append("\n\n");
            body.Append(CultureInfo.InvariantCulture, $"""<p style="margin: 8px 0 24px"><a href="{html.Encode(action.Url)}" style="background: #1f2937; color: #ffffff; padding: 10px 18px; border-radius: 6px; text-decoration: none; display: inline-block">{html.Encode(action.Label)}</a></p>""");
        }

        if (content.Footer is { } footer)
        {
            text.Append("-- \n").Append(footer).Append('\n');
            body.Append(CultureInfo.InvariantCulture, $"""<p style="margin: 24px 0 0; color: #777; font-size: 12px">{html.Encode(footer)}</p>""");
        }

        var htmlBody = $"""
            <!doctype html>
            <html>
            <body style="margin: 0; padding: 24px; background: #f5f5f5; font-family: sans-serif; line-height: 1.5; color: #111">
            <div style="max-width: 560px; margin: 0 auto; background: #ffffff; border-radius: 8px; padding: 24px">
            <p style="margin: 0 0 24px; font-weight: bold; font-size: 18px">{html.Encode(appName)}</p>
            {body}
            </div>
            </body>
            </html>
            """;

        return new EmailMessage(to, content.Subject, text.ToString().TrimEnd() + "\n", htmlBody);
    }
}
