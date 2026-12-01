using System.Net.Sockets;

namespace SmtpLite.Tests;

public sealed class ServerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "smtplite-server-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly CancellationTokenSource _cts = new();

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static bool E2EEnabled()
    {
        // Loopback TCP is blocked in some sandboxes; the end-to-end tests
        // only run when SMTP_E2E=1 is set explicitly.
        if (Environment.GetEnvironmentVariable("SMTP_E2E") == "1") return true;
        Console.WriteLine("SKIP (env-gated): set SMTP_E2E=1 to run loopback TCP tests.");
        return false;
    }

    private async Task<SmtpServer> StartServerAsync()
    {
        var config = new SmtpConfig { Hostname = "localhost", Port = 0, SpoolDirectory = _dir };
        var server = new SmtpServer(config, new MailboxStore(_dir));
        _ = server.RunAsync(_cts.Token);
        for (var i = 0; i < 100 && server.Port == 0; i++)
            await Task.Delay(10);
        Assert.True(server.Port > 0, "server did not start listening");
        return server;
    }

    [Fact]
    public async Task EndToEndDeliveryOverTcp()
    {
        if (!E2EEnabled()) return;
        var server = await StartServerAsync();
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", server.Port);
        await using var stream = client.GetStream();
        using var transport = new TcpSmtpTransport(stream);

        Assert.StartsWith("220", await transport.ReadLineAsync(CancellationToken.None));
        await transport.WriteLineAsync("EHLO tester", CancellationToken.None);
        Assert.StartsWith("250", await transport.ReadLineAsync(CancellationToken.None));
        await transport.WriteLineAsync("MAIL FROM:<sender@example.com>", CancellationToken.None);
        Assert.StartsWith("250", await transport.ReadLineAsync(CancellationToken.None));
        await transport.WriteLineAsync("RCPT TO:<receiver@example.com>", CancellationToken.None);
        Assert.StartsWith("250", await transport.ReadLineAsync(CancellationToken.None));
        await transport.WriteLineAsync("DATA", CancellationToken.None);
        Assert.StartsWith("354", await transport.ReadLineAsync(CancellationToken.None));
        await transport.WriteDataAsync("Subject: E2E\r\n\r\nDelivered over TCP.\r\n.\r\n", CancellationToken.None);
        Assert.StartsWith("250", await transport.ReadLineAsync(CancellationToken.None));
        await transport.WriteLineAsync("QUIT", CancellationToken.None);
        Assert.StartsWith("221", await transport.ReadLineAsync(CancellationToken.None));

        var store = new MailboxStore(_dir);
        var messages = store.List(EmailAddress.TryParse("receiver@example.com", out var a) ? a! : throw new InvalidOperationException());
        Assert.Single(messages);
        Assert.Equal("E2E", messages[0].Subject);
    }

    [Fact]
    public async Task SmtpClientSendRoundTrip()
    {
        if (!E2EEnabled()) return;
        var server = await StartServerAsync();
        var from = EmailAddress.TryParse("sender@example.com", out var f) ? f! : throw new InvalidOperationException();
        var to = EmailAddress.TryParse("receiver@example.com", out var t) ? t! : throw new InvalidOperationException();

        var (ok, detail) = await new SmtpClient().SendAsync("127.0.0.1", server.Port, from, new[] { to },
            "Subject: ViaClient\r\n\r\nHello from the client.\r\n");
        Assert.True(ok, detail);

        var store = new MailboxStore(_dir);
        Assert.Single(store.List(to));
    }

    [Fact]
    public async Task TwoClientsDeliverConcurrently()
    {
        if (!E2EEnabled()) return;
        var server = await StartServerAsync();
        var tasks = Enumerable.Range(0, 5).Select(async i =>
        {
            var from = EmailAddress.TryParse($"sender{i}@example.com", out var f) ? f! : throw new InvalidOperationException();
            var to = EmailAddress.TryParse("receiver@example.com", out var t) ? t! : throw new InvalidOperationException();
            var (ok, detail) = await new SmtpClient().SendAsync("127.0.0.1", server.Port, from, new[] { to },
                $"Subject: Msg {i}\r\n\r\nBody {i}.\r\n");
            Assert.True(ok, detail);
        });
        await Task.WhenAll(tasks);

        var store = new MailboxStore(_dir);
        Assert.Equal(5, store.List(EmailAddress.TryParse("receiver@example.com", out var a) ? a! : throw new InvalidOperationException()).Count);
    }
}
