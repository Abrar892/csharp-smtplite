namespace SmtpLite.Tests;

public sealed class MailboxStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly MailboxStore _store;

    public MailboxStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "smtplite-tests-" + Guid.NewGuid().ToString("N")[..8]);
        _store = new MailboxStore(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static EmailAddress Addr(string s) =>
        EmailAddress.TryParse(s, out var a) ? a! : throw new InvalidOperationException(s);

    [Fact]
    public void SaveAndListRoundTrips()
    {
        var alice = Addr("alice@example.com");
        _store.Save(Addr("bob@example.com"), alice, "Subject: Hi\r\n\r\nHello Alice.\r\n");
        var messages = _store.List(alice);
        Assert.Single(messages);
        Assert.Equal("Hi", messages[0].Subject);
        Assert.Equal("bob@example.com", messages[0].From!.ToString());
        Assert.Contains("Hello Alice.", messages[0].Data);
    }

    [Fact]
    public void SameContentSameIdIsIdempotent()
    {
        var alice = Addr("alice@example.com");
        var first = _store.Save(Addr("bob@example.com"), alice, "Subject: Hi\r\n\r\nHello.\r\n");
        var second = _store.Save(Addr("bob@example.com"), alice, "Subject: Hi\r\n\r\nHello.\r\n");
        Assert.Equal(first.Id, second.Id);
        Assert.Single(_store.List(alice));
    }

    [Fact]
    public void GetAndDeleteById()
    {
        var alice = Addr("alice@example.com");
        var saved = _store.Save(Addr("bob@example.com"), alice, "Subject: X\r\n\r\nBody.\r\n");
        Assert.NotNull(_store.Get(saved.Id));
        Assert.True(_store.Delete(saved.Id));
        Assert.Null(_store.Get(saved.Id));
        Assert.False(_store.Delete(saved.Id));
    }

    [Fact]
    public void SearchMatchesSubjectSenderAndBody()
    {
        var alice = Addr("alice@example.com");
        _store.Save(Addr("bob@example.com"), alice, "Subject: Invoice #42\r\n\r\nPlease pay.\r\n");
        _store.Save(Addr("carol@example.com"), alice, "Subject: Lunch\r\n\r\nTacos?\r\n");

        Assert.Single(_store.Search("invoice"));
        Assert.Single(_store.Search("carol"));
        Assert.Single(_store.Search("tacos"));
        Assert.Empty(_store.Search("nothing-matches-this"));
    }

    [Fact]
    public void StatsCountsMessagesAndMailboxes()
    {
        _store.Save(Addr("a@x.com"), Addr("alice@example.com"), "Subject: 1\r\n\r\nA\r\n");
        _store.Save(Addr("a@x.com"), Addr("alice@example.com"), "Subject: 2\r\n\r\nB\r\n");
        _store.Save(Addr("a@x.com"), Addr("dave@other.com"), "Subject: 3\r\n\r\nC\r\n");
        var (messages, bytes, mailboxes) = _store.Stats();
        Assert.Equal(3, messages);
        Assert.Equal(2, mailboxes);
        Assert.True(bytes > 0);
    }

    [Fact]
    public void CorruptMetaFileDoesNotBreakListing()
    {
        var alice = Addr("alice@example.com");
        _store.Save(Addr("bob@example.com"), alice, "Subject: Good\r\n\r\nOK\r\n");
        var dir = Path.Combine(_dir, "example.com", "alice");
        File.WriteAllText(Path.Combine(dir, "deadbeef.json"), "{not json");
        var messages = _store.List(alice);
        Assert.Single(messages);
    }

    [Fact]
    public void NullSenderIsStored()
    {
        var alice = Addr("alice@example.com");
        var saved = _store.Save(null, alice, "Subject: Bounce\r\n\r\nUndeliverable.\r\n");
        Assert.Null(_store.Get(saved.Id)!.From);
    }
}
