using System.Text.Json;

namespace SmtpLite;

/// <summary>
/// Maildir-style spool on disk. Layout:
///   spool/&lt;domain&gt;/&lt;local&gt;/&lt;id&gt;.eml   — raw message data
///   spool/&lt;domain&gt;/&lt;local&gt;/&lt;id&gt;.json  — envelope metadata
/// Writes are atomic (temp file + rename) and a message is only visible
/// once both files are in place, so a crashed delivery never leaves a
/// half-written message behind. One message is stored per recipient mailbox.
/// </summary>
public sealed class MailboxStore
{
    private readonly string _root;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public MailboxStore(string rootDirectory)
    {
        _root = rootDirectory;
    }

    public string Root => _root;

    public EmailMessage Save(EmailAddress? from, EmailAddress to, string data, DateTimeOffset? receivedAt = null)
    {
        var id = EmailMessage.ComputeId(from, new[] { to }, data);
        var dir = MailboxDirectory(to);
        Directory.CreateDirectory(dir);

        var message = new EmailMessage
        {
            Id = id,
            From = from,
            To = new[] { to },
            Data = data,
            ReceivedAt = receivedAt ?? DateTimeOffset.UtcNow,
        };

        var emlPath = Path.Combine(dir, id + ".eml");
        var metaPath = Path.Combine(dir, id + ".json");

        // Atomic write: temp file in the same directory, then rename.
        var tmpEml = emlPath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(tmpEml, data);
        File.Move(tmpEml, emlPath, overwrite: true);

        var meta = new MessageMeta(id, from?.ToString(), new[] { to.ToString() }, message.ReceivedAt);
        var tmpMeta = metaPath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(tmpMeta, JsonSerializer.Serialize(meta, JsonOptions));
        File.Move(tmpMeta, metaPath, overwrite: true);

        return message;
    }

    public IReadOnlyList<EmailMessage> List(EmailAddress mailbox)
    {
        var dir = MailboxDirectory(mailbox);
        if (!Directory.Exists(dir)) return Array.Empty<EmailMessage>();

        var messages = new List<EmailMessage>();
        foreach (var metaPath in Directory.EnumerateFiles(dir, "*.json"))
        {
            var message = Load(metaPath);
            if (message is not null) messages.Add(message);
        }
        return messages.OrderByDescending(m => m.ReceivedAt).ToList();
    }

    public IReadOnlyList<EmailMessage> ListAll()
    {
        var messages = new List<EmailMessage>();
        if (!Directory.Exists(_root)) return messages;
        foreach (var metaPath in Directory.EnumerateFiles(_root, "*.json", SearchOption.AllDirectories))
        {
            var message = Load(metaPath);
            if (message is not null) messages.Add(message);
        }
        return messages.OrderByDescending(m => m.ReceivedAt).ToList();
    }

    public EmailMessage? Get(string id)
    {
        if (!Directory.Exists(_root)) return null;
        foreach (var metaPath in Directory.EnumerateFiles(_root, "*.json", SearchOption.AllDirectories))
        {
            if (Path.GetFileNameWithoutExtension(metaPath).Equals(id, StringComparison.OrdinalIgnoreCase))
                return Load(metaPath);
        }
        return null;
    }

    public bool Delete(string id)
    {
        if (!Directory.Exists(_root)) return false;
        foreach (var metaPath in Directory.EnumerateFiles(_root, "*.json", SearchOption.AllDirectories))
        {
            if (!Path.GetFileNameWithoutExtension(metaPath).Equals(id, StringComparison.OrdinalIgnoreCase))
                continue;
            var emlPath = Path.ChangeExtension(metaPath, ".eml");
            if (File.Exists(emlPath)) File.Delete(emlPath);
            File.Delete(metaPath);
            return true;
        }
        return false;
    }

    public IReadOnlyList<EmailMessage> Search(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return ListAll();
        var needle = query.Trim();
        return ListAll().Where(m =>
            (m.Subject?.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false) ||
            (m.HeaderFrom?.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false) ||
            (m.From?.ToString().Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false) ||
            m.To.Any(t => t.ToString().Contains(needle, StringComparison.OrdinalIgnoreCase)) ||
            m.Data.Contains(needle, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public (int Messages, long Bytes, int Mailboxes) Stats()
    {
        var all = ListAll();
        // A mailbox is a leaf directory holding message files (domain folders
        // themselves are not mailboxes).
        var mailboxes = Directory.Exists(_root)
            ? Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories)
                .Count(d => Directory.EnumerateFiles(d, "*.json").Any())
            : 0;
        return (all.Count, all.Sum(m => (long)m.SizeBytes), mailboxes);
    }

    private EmailMessage? Load(string metaPath)
    {
        try
        {
            var meta = JsonSerializer.Deserialize<MessageMeta>(File.ReadAllText(metaPath));
            if (meta is null) return null;
            var emlPath = Path.ChangeExtension(metaPath, ".eml");
            if (!File.Exists(emlPath)) return null;
            var data = File.ReadAllText(emlPath);
            var to = meta.To.Select(t => EmailAddress.TryParse(t, out var a) ? a! : null)
                            .Where(a => a is not null).Cast<EmailAddress>().ToList();
            EmailAddress? from = null;
            if (meta.From is not null) EmailAddress.TryParse(meta.From, out from);
            return new EmailMessage
            {
                Id = meta.Id,
                From = from,
                To = to,
                Data = data,
                ReceivedAt = meta.ReceivedAt,
            };
        }
        catch
        {
            // A torn or hand-edited file must not take the whole listing down.
            return null;
        }
    }

    private string MailboxDirectory(EmailAddress mailbox) =>
        Path.Combine(_root, Sanitize(mailbox.Domain), Sanitize(mailbox.LocalPart));

    private static string Sanitize(string segment)
    {
        // Keep the spool layout safe from ".." and odd characters in addresses.
        var safe = new string(segment.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray());
        return string.IsNullOrEmpty(safe) ? "_" : safe;
    }

    private sealed record MessageMeta(string Id, string? From, string[] To, DateTimeOffset ReceivedAt);
}
