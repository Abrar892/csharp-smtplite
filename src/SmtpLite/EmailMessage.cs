using System.Security.Cryptography;
using System.Text;

namespace SmtpLite;

/// <summary>
/// One delivered message: the envelope (sender + recipients) plus the raw
/// RFC 5322 message data exactly as the client sent it (after dot-unstuffing
/// and CRLF normalisation). The Id is a content hash, so identical replays
/// of the same message collapse to one file.
/// </summary>
public sealed class EmailMessage
{
    public required string Id { get; init; }
    public required EmailAddress? From { get; init; }
    public required IReadOnlyList<EmailAddress> To { get; init; }
    public required string Data { get; init; }
    public required DateTimeOffset ReceivedAt { get; init; }

    public int SizeBytes => Encoding.UTF8.GetByteCount(Data);

    /// <summary>The Subject header, if present, for listings and search.</summary>
    public string? Subject => Header("Subject");

    /// <summary>First From: header line, for display (may differ from the envelope).</summary>
    public string? HeaderFrom => Header("From");

    public string? Header(string name)
    {
        using var reader = new StringReader(Data);
        string? line;
        var prefix = name + ":";
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length == 0) break; // end of headers
            if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return line[prefix.Length..].Trim();
        }
        return null;
    }

    public static string ComputeId(EmailAddress? from, IReadOnlyList<EmailAddress> to, string data)
    {
        var raw = $"{from}|{string.Join(",", to)}|{data}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }
}
