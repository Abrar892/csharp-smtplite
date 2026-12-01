using System.Net.Sockets;
using System.Text;

namespace SmtpLite;

/// <summary>
/// A minimal SMTP client: just enough to deliver one message to a server
/// and report the reply codes. Used by `smtplite send` and handy for
/// smoke-testing a running server by hand. No TLS, no auth.
/// </summary>
public sealed class SmtpClient
{
    public async Task<(bool Ok, string Detail)> SendAsync(
        string host, int port, EmailAddress? from, IReadOnlyList<EmailAddress> to,
        string data, CancellationToken ct = default)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(host, port, ct);
        await using var stream = client.GetStream();
        using var transport = new TcpSmtpTransport(stream);

        var greeting = await transport.ReadLineAsync(ct);
        if (greeting is null || !greeting.StartsWith("220"))
            return (false, $"bad greeting: {greeting}");

        async Task<string?> Command(string line)
        {
            await transport.WriteLineAsync(line, ct);
            return await transport.ReadLineAsync(ct);
        }

        var ehlo = await Command("EHLO smtplite-client");
        if (ehlo is null || !ehlo.StartsWith("250"))
            return (false, $"EHLO rejected: {ehlo}");

        var mail = await Command($"MAIL FROM:<{(from is null ? "" : from.ToString())}>");
        if (mail is null || !mail.StartsWith("250"))
            return (false, $"MAIL FROM rejected: {mail}");

        foreach (var recipient in to)
        {
            var rcpt = await Command($"RCPT TO:<{recipient}>");
            if (rcpt is null || !rcpt.StartsWith("250"))
                return (false, $"RCPT TO <{recipient}> rejected: {rcpt}");
        }

        var dataReply = await Command("DATA");
        if (dataReply is null || !dataReply.StartsWith("354"))
            return (false, $"DATA rejected: {dataReply}");

        // Dot-stuff lines that start with a dot, then terminate with ".".
        var body = new StringBuilder();
        foreach (var rawLine in data.Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine.StartsWith('.') ? "." + rawLine : rawLine;
            body.Append(line).Append("\r\n");
        }
        body.Append(".\r\n");
        await transport.WriteDataAsync(body.ToString(), ct);

        var accepted = await transport.ReadLineAsync(ct);
        if (accepted is null || !accepted.StartsWith("250"))
            return (false, $"message not accepted: {accepted}");

        await Command("QUIT");
        return (true, accepted);
    }
}
