namespace SmtpLite.Tests;

/// <summary>In-memory transport: the test is the client, the session is the server.</summary>
internal sealed class FakeTransport : ISmtpTransport
{
    private readonly Queue<string> _clientLines;
    public List<string> ServerReplies { get; } = new();

    public FakeTransport(IEnumerable<string> clientLines) => _clientLines = new Queue<string>(clientLines);

    public Task<string?> ReadLineAsync(CancellationToken ct) =>
        Task.FromResult<string?>(_clientLines.Count > 0 ? _clientLines.Dequeue() : null);

    public Task WriteLineAsync(string line, CancellationToken ct)
    {
        ServerReplies.Add(line);
        return Task.CompletedTask;
    }

    public Task WriteDataAsync(string data, CancellationToken ct)
    {
        ServerReplies.Add(data);
        return Task.CompletedTask;
    }
}

public sealed class SmtpSessionTests
{
    private static (SmtpSession Session, List<(EmailAddress? From, IReadOnlyList<EmailAddress> To, string Data)> Delivered)
        CreateSession(SmtpConfig? config = null)
    {
        var delivered = new List<(EmailAddress?, IReadOnlyList<EmailAddress>, string)>();
        var session = new SmtpSession(config ?? new SmtpConfig(), (from, to, data) =>
        {
            delivered.Add((from, to, data));
            return Task.FromResult(true);
        });
        return (session, delivered);
    }

    private static async Task<FakeTransport> RunAsync(SmtpSession session, params string[] commands)
    {
        var transport = new FakeTransport(commands);
        await session.RunAsync(transport, CancellationToken.None);
        return transport;
    }

    [Fact]
    public async Task GreetsThenAcceptsFullTransaction()
    {
        var (session, delivered) = CreateSession();
        var transport = await RunAsync(session,
            "EHLO client.example.com",
            "MAIL FROM:<alice@example.com>",
            "RCPT TO:<bob@example.com>",
            "DATA",
            "Subject: Hello",
            "",
            "Hi Bob.",
            ".",
            "QUIT");

        Assert.Equal("220 localhost SmtpLite ready", transport.ServerReplies[0]);
        Assert.Contains("250 OK: message accepted", transport.ServerReplies);
        Assert.Contains("221 localhost closing connection", transport.ServerReplies);
        Assert.Single(delivered);
        Assert.Equal("alice@example.com", delivered[0].From!.ToString());
        Assert.Equal("bob@example.com", delivered[0].To[0].ToString());
        Assert.Contains("Subject: Hello", delivered[0].Data);
    }

    [Fact]
    public async Task MailBeforeEhloIsBadSequence()
    {
        var (session, _) = CreateSession();
        var transport = await RunAsync(session, "MAIL FROM:<a@b.com>", "QUIT");
        Assert.Contains("503 Bad sequence of commands: send EHLO first", transport.ServerReplies);
    }

    [Fact]
    public async Task DataWithoutRecipientIsBadSequence()
    {
        var (session, _) = CreateSession();
        var transport = await RunAsync(session, "EHLO x", "MAIL FROM:<a@b.com>", "DATA", "QUIT");
        Assert.Contains("503 Bad sequence of commands: need a recipient first", transport.ServerReplies);
    }

    [Fact]
    public async Task RelayDeniedForForeignDomain()
    {
        var config = new SmtpConfig { LocalDomains = new[] { "example.com" } };
        var (session, delivered) = CreateSession(config);
        var transport = await RunAsync(session,
            "EHLO x",
            "MAIL FROM:<a@example.com>",
            "RCPT TO:<victim@elsewhere.com>",
            "QUIT");
        Assert.Contains("550 Relay denied: localhost does not relay for elsewhere.com", transport.ServerReplies);
        Assert.Empty(delivered);
    }

    [Fact]
    public async Task AllowListOverridesDomainPolicy()
    {
        var config = new SmtpConfig
        {
            LocalDomains = new[] { "example.com" },
            AllowList = new[] { "friend@elsewhere.com" },
        };
        var (session, delivered) = CreateSession(config);
        var transport = await RunAsync(session,
            "EHLO x",
            "MAIL FROM:<a@example.com>",
            "RCPT TO:<friend@elsewhere.com>",
            "DATA",
            "hi",
            ".",
            "QUIT");
        Assert.Contains("250 OK: message accepted", transport.ServerReplies);
        Assert.Single(delivered);
    }

    [Fact]
    public async Task DotStuffingIsUndone()
    {
        var (session, delivered) = CreateSession();
        await RunAsync(session,
            "EHLO x",
            "MAIL FROM:<a@b.com>",
            "RCPT TO:<c@d.com>",
            "DATA",
            "..leading dot stays",
            ".single dot line",
            ".",
            "QUIT");
        Assert.Contains(".leading dot stays\r\n", delivered[0].Data);
        Assert.DoesNotContain("..leading", delivered[0].Data);
    }

    [Fact]
    public async Task OversizeMessageIsRejectedWith552()
    {
        var config = new SmtpConfig { MaxMessageSizeBytes = 20 };
        var (session, delivered) = CreateSession(config);
        var transport = await RunAsync(session,
            "EHLO x",
            "MAIL FROM:<a@b.com>",
            "RCPT TO:<c@d.com>",
            "DATA",
            "this line is definitely longer than twenty bytes",
            ".",
            "QUIT");
        Assert.Contains("552 Message too large", transport.ServerReplies);
        Assert.Empty(delivered);
    }

    [Fact]
    public async Task RsetClearsEnvelopeAndAllowsNewMail()
    {
        var (session, delivered) = CreateSession();
        var transport = await RunAsync(session,
            "EHLO x",
            "MAIL FROM:<a@b.com>",
            "RCPT TO:<c@d.com>",
            "RSET",
            "MAIL FROM:<a@b.com>",
            "RCPT TO:<e@f.com>",
            "DATA",
            "second try",
            ".",
            "QUIT");
        Assert.Contains("250 OK", transport.ServerReplies);
        Assert.Single(delivered);
        Assert.Equal("e@f.com", delivered[0].To[0].ToString());
    }

    [Fact]
    public async Task NullReversePathIsAccepted()
    {
        var (session, delivered) = CreateSession();
        await RunAsync(session,
            "EHLO x",
            "MAIL FROM:<>",
            "RCPT TO:<c@d.com>",
            "DATA",
            "bounce",
            ".",
            "QUIT");
        Assert.Single(delivered);
        Assert.Null(delivered[0].From);
    }

    [Fact]
    public async Task UnknownCommandGets500()
    {
        var (session, _) = CreateSession();
        var transport = await RunAsync(session, "EHLO x", "FROBNICATE", "QUIT");
        Assert.Contains("500 Syntax error: command unrecognized", transport.ServerReplies);
    }

    [Fact]
    public async Task TooManyRecipientsGets452()
    {
        var config = new SmtpConfig { MaxRecipients = 2 };
        var (session, _) = CreateSession(config);
        var transport = await RunAsync(session,
            "EHLO x",
            "MAIL FROM:<a@b.com>",
            "RCPT TO:<one@b.com>",
            "RCPT TO:<two@b.com>",
            "RCPT TO:<three@b.com>",
            "QUIT");
        Assert.Contains("452 Too many recipients", transport.ServerReplies);
    }

    [Fact]
    public async Task EhloWithoutDomainGets501()
    {
        var (session, _) = CreateSession();
        var transport = await RunAsync(session, "EHLO", "QUIT");
        Assert.Contains("501 Syntax error: domain required", transport.ServerReplies);
    }
}
