namespace SmtpLite;

/// <summary>
/// The line-oriented transport a session talks over. The engine never sees
/// a socket: tests drive it with an in-memory fake, the server wraps a
/// TcpClient stream. Lines are exchanged without the trailing CRLF.
/// </summary>
public interface ISmtpTransport
{
    /// <summary>Reads one line, or null on clean EOF.</summary>
    Task<string?> ReadLineAsync(CancellationToken ct);
    Task WriteLineAsync(string line, CancellationToken ct);
    Task WriteDataAsync(string data, CancellationToken ct);
}

/// <summary>
/// The RFC 5321 session state machine: EHLO/HELO → MAIL FROM → RCPT TO →
/// DATA → (repeat MAIL for the next message) → QUIT. It knows nothing about
/// sockets and never touches the disk; delivery is delegated to a callback
/// so the server can plug in its spool store and relay policy.
/// </summary>
public sealed class SmtpSession
{
    private enum State { Greeting, Greeted, MailFrom, RcptTo, Data }

    private readonly SmtpConfig _config;
    private readonly Func<EmailAddress?, IReadOnlyList<EmailAddress>, string, Task<bool>> _deliver;
    private State _state = State.Greeting;
    private string? _heloName;
    private EmailAddress? _reversePath;
    private bool _reversePathIsNull;
    private readonly List<EmailAddress> _recipients = new();

    public SmtpSession(
        SmtpConfig config,
        Func<EmailAddress?, IReadOnlyList<EmailAddress>, string, Task<bool>> deliver)
    {
        _config = config;
        _deliver = deliver;
    }

    public string Greeting => $"220 {_config.Hostname} SmtpLite ready";

    public async Task RunAsync(ISmtpTransport transport, CancellationToken ct)
    {
        await transport.WriteLineAsync(Greeting, ct);
        _state = State.Greeting;

        while (!ct.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = await transport.ReadLineAsync(ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (line is null) return; // client closed the connection

            var (quit, response) = await HandleCommandAsync(line, transport, ct);
            if (response is not null) await transport.WriteLineAsync(response, ct);
            if (quit) return;
        }
    }

    /// <summary>
    /// Handles one command line. Returns (quit, reply). A null reply means
    /// the command already wrote its own response (DATA's 354 + delivery).
    /// </summary>
    internal async Task<(bool Quit, string? Reply)> HandleCommandAsync(
        string line, ISmtpTransport transport, CancellationToken ct)
    {
        if (line.Length == 0) return (false, "500 Syntax error: empty command");

        var space = line.IndexOf(' ');
        var verb = (space < 0 ? line : line[..space]).ToUpperInvariant();
        var args = space < 0 ? "" : line[(space + 1)..].Trim();

        return verb switch
        {
            "EHLO" => HandleEhlo(args, extended: true),
            "HELO" => HandleEhlo(args, extended: false),
            "MAIL" => HandleMail(args),
            "RCPT" => HandleRcpt(args),
            "DATA" => await HandleDataAsync(transport, ct),
            "RSET" => HandleRset(),
            "NOOP" => (false, "250 OK"),
            "VRFY" => HandleVrfy(args),
            "HELP" => (false, "214-Commands: EHLO HELO MAIL RCPT DATA RSET NOOP VRFY HELP QUIT\r\n214 End of HELP"),
            "QUIT" => (true, $"221 {_config.Hostname} closing connection"),
            "STARTTLS" => (false, "502 TLS not supported"),
            "AUTH" => (false, "502 Authentication not supported"),
            _ => (false, "500 Syntax error: command unrecognized"),
        };
    }

    private (bool, string?) HandleEhlo(string args, bool extended)
    {
        if (string.IsNullOrWhiteSpace(args)) return (false, "501 Syntax error: domain required");
        _heloName = args.Split(' ')[0];
        ResetEnvelope();
        _state = State.Greeted;
        if (!extended) return (false, $"250 {_config.Hostname}");
        var maxSize = _config.MaxMessageSizeBytes;
        return (false,
            $"250-{_config.Hostname} greets {_heloName}\r\n" +
            $"250-SIZE {maxSize}\r\n" +
            "250-8BITMIME\r\n" +
            "250 HELP");
    }

    private (bool, string?) HandleMail(string args)
    {
        if (_state is not (State.Greeted or State.MailFrom or State.RcptTo))
            return (false, "503 Bad sequence of commands: send EHLO first");
        if (_state == State.RcptTo) ResetEnvelope(); // new message after a completed one

        if (!args.StartsWith("FROM:", StringComparison.OrdinalIgnoreCase))
            return (false, "501 Syntax error: expected MAIL FROM:<address>");

        var path = args[5..].Trim();
        if (path == "<>")
        {
            _reversePath = null;
            _reversePathIsNull = true;
        }
        else if (EmailAddress.TryParsePath(path, out var from))
        {
            _reversePath = from;
            _reversePathIsNull = false;
        }
        else
        {
            return (false, "501 Syntax error: invalid reverse-path");
        }

        _state = State.MailFrom;
        return (false, "250 OK");
    }

    private (bool, string?) HandleRcpt(string args)
    {
        if (_state is not (State.MailFrom or State.RcptTo))
            return (false, "503 Bad sequence of commands: send MAIL FROM first");
        if (_recipients.Count >= _config.MaxRecipients)
            return (false, "452 Too many recipients");

        if (!args.StartsWith("TO:", StringComparison.OrdinalIgnoreCase))
            return (false, "501 Syntax error: expected RCPT TO:<address>");
        if (!EmailAddress.TryParsePath(args[3..].Trim(), out var to) || to is null)
            return (false, "501 Syntax error: invalid forward-path");

        if (!_config.IsLocalRecipient(to))
            return (false, $"550 Relay denied: {_config.Hostname} does not relay for {to.Domain}");

        _recipients.Add(to);
        _state = State.RcptTo;
        return (false, "250 OK");
    }

    private async Task<(bool, string?)> HandleDataAsync(ISmtpTransport transport, CancellationToken ct)
    {
        if (_state != State.RcptTo || _recipients.Count == 0)
            return (false, "503 Bad sequence of commands: need a recipient first");

        await transport.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>", ct);

        var data = new System.Text.StringBuilder();
        long bytes = 0;
        while (true)
        {
            var line = await transport.ReadLineAsync(ct);
            if (line is null) return (true, null); // client vanished mid-DATA
            if (line == ".") break;

            // Dot-unstuffing: a line starting with ".." loses one dot.
            if (line.StartsWith("..")) line = line[1..];

            data.Append(line).Append("\r\n");
            bytes += System.Text.Encoding.UTF8.GetByteCount(line) + 2;
            if (bytes > _config.MaxMessageSizeBytes)
            {
                // Drain to the terminator so the client is not left mid-stream.
                while (await transport.ReadLineAsync(ct) is string rest && rest != ".") { }
                ResetEnvelope();
                _state = State.Greeted;
                await transport.WriteLineAsync("552 Message too large", ct);
                return (false, null);
            }
        }

        _state = State.Data;
        // Snapshot the envelope: ResetEnvelope clears _recipients right after
        // delivery, and the callback must not see its list emptied under it.
        var ok = await _deliver(_reversePathIsNull ? null : _reversePath, _recipients.ToList(), data.ToString());
        ResetEnvelope();
        _state = State.Greeted;
        await transport.WriteLineAsync(ok ? "250 OK: message accepted" : "451 Requested action aborted: local error", ct);
        return (false, null);
    }

    private (bool, string?) HandleRset()
    {
        ResetEnvelope();
        _state = _heloName is null ? State.Greeting : State.Greeted;
        return (false, "250 OK");
    }

    private (bool, string?) HandleVrfy(string args)
    {
        if (!EmailAddress.TryParse(args, out var address) || address is null)
            return (false, "501 Syntax error: expected an address");
        return _config.IsLocalRecipient(address)
            ? (false, $"250 {address}")
            : (false, "550 User not local");
    }

    private void ResetEnvelope()
    {
        _reversePath = null;
        _reversePathIsNull = false;
        _recipients.Clear();
    }
}
