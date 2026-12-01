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
    }

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"unknown command: {command}");
        PrintUsage();
        return 2;
    }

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
}
