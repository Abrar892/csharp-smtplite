namespace SmtpLite;

/// <summary>
/// Server configuration. Defaults describe a local development server:
/// listens on localhost:2525, accepts mail for any domain, 10 MB cap.
/// </summary>
public sealed class SmtpConfig
{
    public string Hostname { get; init; } = "localhost";
    public int Port { get; init; } = 2525;
    public string SpoolDirectory { get; init; } = "spool";
    public long MaxMessageSizeBytes { get; init; } = 10 * 1024 * 1024;
    public int MaxRecipients { get; init; } = 100;
    public int MaxConnections { get; init; } = 50;
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Relay policy. Empty means "accept mail for any domain" (open relay
    /// for local development only). Otherwise only these domains are accepted.
    /// </summary>
    public IReadOnlyList<string> LocalDomains { get; init; } = Array.Empty<string>();

    /// <summary>Full addresses that are always accepted, regardless of LocalDomains.</summary>
    public IReadOnlyList<string> AllowList { get; init; } = Array.Empty<string>();

    public bool IsLocalRecipient(EmailAddress address)
    {
        if (AllowList.Any(a => string.Equals(a, address.ToString(), StringComparison.OrdinalIgnoreCase)))
            return true;
        if (LocalDomains.Count == 0) return true;
        return LocalDomains.Any(d => string.Equals(d, address.Domain, StringComparison.OrdinalIgnoreCase));
    }
}
