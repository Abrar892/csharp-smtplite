using System.Text.Json;

namespace SmtpLite;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return 0;
        }

        return args[0] switch
        {
            "serve" => await ServeAsync(args[1..]),
            "list" => List(args[1..]),
            "show" => Show(args[1..]),
            "search" => Search(args[1..]),
            "delete" => Delete(args[1..]),
            "stats" => Stats(args[1..]),
            "send" => await SendAsync(args[1..]),
            _ => UnknownCommand(args[0]),
        };
    }

    private static void PrintUsage()
    {
        Console.WriteLine("smtplite — a small SMTP server (RFC 5321)");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  smtplite serve [--port N] [--hostname H] [--spool DIR]");
        Console.WriteLine("                 [--max-size BYTES] [--domains a.com,b.com]");
        Console.WriteLine("  smtplite list [--spool DIR] [--mailbox a@b.com] [--json]");
        Console.WriteLine("  smtplite show <id> [--spool DIR]");
        Console.WriteLine("  smtplite search <query> [--spool DIR] [--json]");
        Console.WriteLine("  smtplite delete <id> [--spool DIR]");
        Console.WriteLine("  smtplite stats [--spool DIR] [--json]");
        Console.WriteLine("  smtplite send --to a@b.com [--to c@d.com] [--from x@y.com]");
        Console.WriteLine("                [--subject S] [--body TEXT | --file PATH]");
        Console.WriteLine("                [--host H] [--port N]");
    }

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"unknown command: {command}");
        PrintUsage();
        return 2;
    }

    // ----- serve -----

    private static async Task<int> ServeAsync(string[] args)
    {
        var opts = ParseOptions(args);
        var config = new SmtpConfig
        {
            Hostname = opts.GetValueOrDefault("--hostname", "localhost"),
            Port = int.TryParse(opts.GetValueOrDefault("--port", "2525"), out var p) ? p : 2525,
            SpoolDirectory = opts.GetValueOrDefault("--spool", "spool"),
            MaxMessageSizeBytes = long.TryParse(opts.GetValueOrDefault("--max-size", (10 * 1024 * 1024).ToString()), out var m) ? m : 10 * 1024 * 1024,
            LocalDomains = opts.TryGetValue("--domains", out var d)
                ? d.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : Array.Empty<string>(),
        };

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        var server = new SmtpServer(config, new MailboxStore(config.SpoolDirectory));
        await server.RunAsync(cts.Token);
        return 0;
    }

    // ----- mailbox commands -----

    private static MailboxStore Store(string[] args) =>
        new(ParseOptions(args).GetValueOrDefault("--spool", "spool"));

    private static int List(string[] args)
    {
        var opts = ParseOptions(args);
        var positional = Positional(args);
        var store = Store(args);
        IReadOnlyList<EmailMessage> messages;

        var mailboxArg = opts.TryGetValue("--mailbox", out var mb) ? mb : positional.FirstOrDefault();
        if (mailboxArg is not null)
        {
            if (!EmailAddress.TryParse(mailboxArg, out var mailbox) || mailbox is null)
            {
                Console.Error.WriteLine($"invalid mailbox: {mailboxArg}");
                return 2;
            }
            messages = store.List(mailbox);
        }
        else
        {
            messages = store.ListAll();
        }

        if (opts.ContainsKey("--json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(messages.Select(Summary), new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        if (messages.Count == 0)
        {
            Console.WriteLine("No messages in the spool.");
            return 0;
        }

        Console.WriteLine($"{"ID",-18} {"RECEIVED",-22} {"FROM",-28} SUBJECT");
        foreach (var m in messages)
            Console.WriteLine($"{m.Id,-18} {m.ReceivedAt:yyyy-MM-dd HH:mm:ss zzz,-22} {(m.From?.ToString() ?? "<>"),-28} {m.Subject ?? "(no subject)"}");
        Console.WriteLine($"{messages.Count} message(s).");
        return 0;
    }

    private static int Show(string[] args)
    {
        var positional = Positional(args);
        if (positional.Count == 0)
        {
            Console.Error.WriteLine("usage: smtplite show <id>");
            return 2;
        }
        var message = Store(args).Get(positional[0]);
        if (message is null)
        {
            Console.Error.WriteLine($"no message with id {positional[0]}");
            return 1;
        }
        Console.WriteLine($"Id:       {message.Id}");
        Console.WriteLine($"From:     {message.From?.ToString() ?? "<>"}");
        Console.WriteLine($"To:       {string.Join(", ", message.To)}");
        Console.WriteLine($"Received: {message.ReceivedAt:yyyy-MM-dd HH:mm:ss zzz}");
        Console.WriteLine($"Size:     {message.SizeBytes} bytes");
        Console.WriteLine(new string('-', 60));
        Console.Write(message.Data);
        if (!message.Data.EndsWith('\n')) Console.WriteLine();
        return 0;
    }

    private static int Search(string[] args)
    {
        var positional = Positional(args);
        if (positional.Count == 0)
        {
            Console.Error.WriteLine("usage: smtplite search <query>");
            return 2;
        }
        var opts = ParseOptions(args);
        var messages = Store(args).Search(string.Join(' ', positional));

        if (opts.ContainsKey("--json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(messages.Select(Summary), new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        if (messages.Count == 0)
        {
            Console.WriteLine("No matches.");
            return 0;
        }
        foreach (var m in messages)
            Console.WriteLine($"{m.Id}  {m.ReceivedAt:yyyy-MM-dd HH:mm}  {(m.From?.ToString() ?? "<>"),-28} {m.Subject ?? "(no subject)"}");
        Console.WriteLine($"{messages.Count} match(es).");
        return 0;
    }

    private static int Delete(string[] args)
    {
        var positional = Positional(args);
        if (positional.Count == 0)
        {
            Console.Error.WriteLine("usage: smtplite delete <id>");
            return 2;
        }
        var deleted = Store(args).Delete(positional[0]);
        Console.WriteLine(deleted ? $"Deleted {positional[0]}." : $"No message with id {positional[0]}.");
        return deleted ? 0 : 1;
    }

    private static int Stats(string[] args)
    {
        var opts = ParseOptions(args);
        var (messages, bytes, mailboxes) = Store(args).Stats();
        if (opts.ContainsKey("--json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(new { messages, bytes, mailboxes }));
            return 0;
        }
        Console.WriteLine($"Messages: {messages}");
        Console.WriteLine($"Bytes:    {bytes}");
        Console.WriteLine($"Mailboxes: {mailboxes}");
        return 0;
    }

    // ----- send -----

    private static async Task<int> SendAsync(string[] args)
    {
        var opts = ParseOptions(args);
        // ParseOptions keeps only the last --to; collect all of them explicitly.
        var tos = new List<string>();
        for (var i = 0; i < args.Length - 1; i++)
            if (args[i] == "--to") tos.Add(args[i + 1]);

        if (tos.Count == 0)
        {
            Console.Error.WriteLine("usage: smtplite send --to a@b.com [--from x@y.com] [--subject S] [--body TEXT|--file PATH]");
            return 2;
        }

        var recipients = new List<EmailAddress>();
        foreach (var t in tos)
        {
            if (!EmailAddress.TryParse(t, out var addr) || addr is null)
            {
                Console.Error.WriteLine($"invalid recipient: {t}");
                return 2;
            }
            recipients.Add(addr);
        }

        EmailAddress? from = null;
        if (opts.TryGetValue("--from", out var fromRaw) && !EmailAddress.TryParse(fromRaw, out from))
        {
            Console.Error.WriteLine($"invalid sender: {fromRaw}");
            return 2;
        }

        string body;
        if (opts.TryGetValue("--file", out var file))
        {
            if (!File.Exists(file))
            {
                Console.Error.WriteLine($"no such file: {file}");
                return 2;
            }
            body = File.ReadAllText(file);
        }
        else
        {
            var subject = opts.GetValueOrDefault("--subject", "(no subject)");
            var text = opts.GetValueOrDefault("--body", "");
            body = $"From: {(from?.ToString() ?? "smtplite@localhost")}\r\n" +
                   $"To: {string.Join(", ", recipients)}\r\n" +
                   $"Subject: {subject}\r\n" +
                   $"Date: {DateTimeOffset.UtcNow:R}\r\n" +
                   "\r\n" + text.Replace("\n", "\r\n") + "\r\n";
        }

        var host = opts.GetValueOrDefault("--host", "localhost");
        var port = int.TryParse(opts.GetValueOrDefault("--port", "2525"), out var p) ? p : 2525;

        var (ok, detail) = await new SmtpClient().SendAsync(host, port, from, recipients, body);
        Console.WriteLine(ok ? $"Sent: {detail}" : $"Failed: {detail}");
        return ok ? 0 : 1;
    }

    // ----- helpers -----

    internal static Dictionary<string, string> ParseOptions(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) continue;
            var key = args[i];
            var value = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "true";
            options[key] = value;
        }
        return options;
    }

    private static List<string> Positional(string[] args)
    {
        var positional = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--"))
            {
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) i++;
                continue;
            }
            positional.Add(args[i]);
        }
        return positional;
    }

    private static object Summary(EmailMessage m) => new
    {
        m.Id,
        from = m.From?.ToString(),
        to = m.To.Select(t => t.ToString()).ToArray(),
        m.Subject,
        receivedAt = m.ReceivedAt,
        sizeBytes = m.SizeBytes,
    };
}
