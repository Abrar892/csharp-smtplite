using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SmtpLite;

/// <summary>
/// A line transport over a TCP stream. Reads are line-buffered so a single
/// Read can serve many commands; lines end in CRLF (a bare LF is tolerated).
/// A null line means the peer closed the connection.
/// </summary>
public sealed class TcpSmtpTransport : ISmtpTransport, IDisposable
{
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;

    public TcpSmtpTransport(Stream stream)
    {
        _reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        _writer = new StreamWriter(stream, Encoding.UTF8, bufferSize: 4096, leaveOpen: true)
        {
            NewLine = "\r\n",
            AutoFlush = true,
        };
    }

    public async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        try
        {
            return await _reader.ReadLineAsync(ct);
        }
        catch (IOException)
        {
            return null;
        }
    }

    public Task WriteLineAsync(string line, CancellationToken ct) => _writer.WriteLineAsync(line.AsMemory(), ct);

    public Task WriteDataAsync(string data, CancellationToken ct) => _writer.WriteAsync(data.AsMemory(), ct);

    public void Dispose()
    {
        _reader.Dispose();
        _writer.Dispose();
    }
}

/// <summary>
/// Listens for SMTP connections and runs one <see cref="SmtpSession"/> per
/// client on the thread pool. Each accepted message is stored once per
/// recipient mailbox; relay policy comes from the config. Stops cleanly on
/// cancellation: the listener closes and in-flight sessions finish their
/// current command.
/// </summary>
public sealed class SmtpServer
{
    private readonly SmtpConfig _config;
    private readonly MailboxStore _store;
    private TcpListener? _listener;
    private int _activeConnections;

    public SmtpServer(SmtpConfig config, MailboxStore store)
    {
        _config = config;
        _store = store;
    }

    public int ActiveConnections => _activeConnections;
    public int Port => _listener is null ? _config.Port : ((IPEndPoint)_listener.LocalEndpoint).Port;

    public async Task RunAsync(CancellationToken ct)
    {
        _listener = new TcpListener(IPAddress.Any, _config.Port);
        _listener.Start();
        Console.WriteLine($"smtplite listening on 0.0.0.0:{Port} (spool: {Path.GetFullPath(_config.SpoolDirectory)})");

        try
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }

                if (Interlocked.Increment(ref _activeConnections) > _config.MaxConnections)
                {
                    Interlocked.Decrement(ref _activeConnections);
                    client.Close();
                    continue;
                }

                _ = HandleClientAsync(client, ct).ContinueWith(t =>
                {
                    Interlocked.Decrement(ref _activeConnections);
                    if (t.IsFaulted) Console.Error.WriteLine($"session error: {t.Exception?.InnerException?.Message}");
                }, CancellationToken.None);
            }
        }
        finally
        {
            _listener.Stop();
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        client.ReceiveTimeout = (int)_config.CommandTimeout.TotalMilliseconds;
        client.SendTimeout = (int)_config.CommandTimeout.TotalMilliseconds;
        await using var stream = client.GetStream();
        using var transport = new TcpSmtpTransport(stream);

        var session = new SmtpSession(_config, DeliverAsync);
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        sessionCts.CancelAfter(_config.CommandTimeout);
        await session.RunAsync(transport, sessionCts.Token);
    }

    private Task<bool> DeliverAsync(EmailAddress? from, IReadOnlyList<EmailAddress> to, string data)
    {
        try
        {
            foreach (var recipient in to)
                _store.Save(from, recipient, data);
            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"delivery failed: {ex.Message}");
            return Task.FromResult(false);
        }
    }
}
