namespace SmtpLite;

/// <summary>
/// An RFC 5321 mailbox: local-part@domain.
/// Parsing is deliberately strict about shape (exactly one '@', no empty
/// parts, no spaces) but permissive about characters, matching what real
/// SMTP servers accept on the wire. Quoted local-parts are supported.
/// </summary>
public sealed record EmailAddress(string LocalPart, string Domain)
{
    public override string ToString() => $"{LocalPart}@{Domain}";

    public static bool TryParse(string input, out EmailAddress? address)
    {
        address = null;
        if (string.IsNullOrWhiteSpace(input)) return false;

        input = input.Trim();
        if (input.StartsWith('<') && input.EndsWith('>') && input.Length >= 2)
            input = input[1..^1].Trim();

        // Empty reverse-path "<>" (bounce address) is handled by the caller.
        var at = input.LastIndexOf('@');
        if (at <= 0 || at == input.Length - 1) return false;
        if (input.IndexOf('@') != at) return false;

        var local = input[..at];
        var domain = input[(at + 1)..];

        if (local.Length == 0 || domain.Length == 0) return false;
        if (domain.Contains(' ')) return false;
        if (domain.StartsWith('.') || domain.EndsWith('.') || domain.Contains("..")) return false;
        if (!domain.Contains('.') && domain.Length < 2) return false;

        // A quoted local-part may contain '@' and spaces; re-check by scanning.
        if (local.StartsWith('"'))
        {
            if (!local.EndsWith('"') || local.Length < 2) return false;
        }
        else
        {
            if (local.Contains(' ')) return false;
            foreach (var c in local)
            {
                if (!(char.IsLetterOrDigit(c) || "!#$%&'*+-/=?^_`{|}~.".Contains(c))) return false;
            }
            if (local.StartsWith('.') || local.EndsWith('.') || local.Contains("..")) return false;
        }

        foreach (var c in domain)
        {
            if (!(char.IsLetterOrDigit(c) || c == '-' || c == '.')) return false;
        }

        address = new EmailAddress(local, domain.ToLowerInvariant());
        return true;
    }

    /// <summary>Parses a MAIL FROM / RCPT TO path, tolerating trailing parameters.</summary>
    public static bool TryParsePath(string input, out EmailAddress? address)
    {
        address = null;
        if (string.IsNullOrWhiteSpace(input)) return false;
        input = input.Trim();

        // "<>" is the null reverse-path used by bounces; not a real address.
        if (input == "<>") return false;

        // Path may carry ESMTP parameters after the closing '>' (e.g. SIZE=1234).
        var close = input.IndexOf('>');
        if (close >= 0) input = input[..(close + 1)];

        return TryParse(input, out address);
    }
}
