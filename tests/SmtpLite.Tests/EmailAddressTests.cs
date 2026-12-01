namespace SmtpLite.Tests;

public sealed class EmailAddressTests
{
    [Fact]
    public void ParsesSimpleAddress()
    {
        Assert.True(EmailAddress.TryParse("alice@example.com", out var a));
        Assert.Equal("alice", a!.LocalPart);
        Assert.Equal("example.com", a.Domain);
    }

    [Fact]
    public void ParsesAngleBracketPath()
    {
        Assert.True(EmailAddress.TryParse("<bob@mail.example.org>", out var a));
        Assert.Equal("bob@mail.example.org", a!.ToString());
    }

    [Fact]
    public void DomainIsLowercased()
    {
        Assert.True(EmailAddress.TryParse("Alice@EXAMPLE.COM", out var a));
        Assert.Equal("example.com", a!.Domain);
    }

    [Fact]
    public void RejectsMissingAt()
    {
        Assert.False(EmailAddress.TryParse("alice.example.com", out _));
    }

    [Fact]
    public void RejectsEmptyLocalOrDomain()
    {
        Assert.False(EmailAddress.TryParse("@example.com", out _));
        Assert.False(EmailAddress.TryParse("alice@", out _));
        Assert.False(EmailAddress.TryParse("", out _));
    }

    [Fact]
    public void RejectsDoubleAtAndSpaces()
    {
        Assert.False(EmailAddress.TryParse("a@b@c.com", out _));
        Assert.False(EmailAddress.TryParse("alice @example.com", out _));
    }

    [Fact]
    public void RejectsLeadingOrTrailingDotInDomain()
    {
        Assert.False(EmailAddress.TryParse("alice@.example.com", out _));
        Assert.False(EmailAddress.TryParse("alice@example.com.", out _));
    }

    [Fact]
    public void TryParsePathStripsEsmtpParameters()
    {
        Assert.True(EmailAddress.TryParsePath("<alice@example.com> SIZE=1234", out var a));
        Assert.Equal("alice@example.com", a!.ToString());
    }

    [Fact]
    public void TryParsePathRejectsNullReversePath()
    {
        Assert.False(EmailAddress.TryParsePath("<>", out _));
    }

    [Fact]
    public void AcceptsQuotedLocalPart()
    {
        Assert.True(EmailAddress.TryParse("\"john doe\"@example.com", out var a));
        // The quoted form is kept verbatim so ToString() round-trips on the wire.
        Assert.Equal("\"john doe\"", a!.LocalPart);
        Assert.Equal("\"john doe\"@example.com", a.ToString());
    }
}
