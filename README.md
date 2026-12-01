# SmtpLite — a small SMTP server in C\#

A zero-dependency SMTP server (RFC 5321) you can run on your laptop to catch
mail from apps under development — the local equivalent of pointing your code
at a real mail server, without sending anything to the internet.

Start it, point any SMTP client at `localhost:2525`, and every message lands
in a Maildir-style spool you can browse from the CLI. No TLS, no auth, no
relay to the outside world: this is a development mailbox, not a production
mail server.

## Quick start

```bash
dotnet run --project src/SmtpLite -- serve
```

In another terminal, send a test message with the built-in client:

```bash
dotnet run --project src/SmtpLite -- send \
  --to dev@example.com --from app@example.com \
  --subject "Welcome" --body "Hello from SmtpLite."
```

Then look at what arrived:

```bash
dotnet run --project src/SmtpLite -- list
dotnet run --project src/SmtpLite -- show <id>
```

## Commands

| Command | What it does |
| --- | --- |
| `serve [--port N] [--hostname H] [--spool DIR] [--max-size BYTES] [--domains a.com,b.com]` | Start the server (default port 2525, spool `./spool`) |
| `list [--spool DIR] [--mailbox a@b.com] [--json]` | List stored messages, newest first |
| `show <id> [--spool DIR]` | Print a message's envelope and raw data |
| `search <query> [--spool DIR] [--json]` | Search subject, sender, recipients, and body |
| `delete <id> [--spool DIR]` | Delete a message |
| `stats [--spool DIR] [--json]` | Message / byte / mailbox counts |
| `send --to a@b.com [--to ...] [--from x@y.com] [--subject S] [--body TEXT \| --file PATH] [--host H] [--port N]` | Deliver one message via SMTP |

## Protocol support

- Commands: `EHLO` / `HELO`, `MAIL FROM`, `RCPT TO`, `DATA`, `RSET`, `NOOP`, `VRFY`, `HELP`, `QUIT`
- Replies: `220` greeting, `250` OK, `221` bye, `354` data prompt, `452` too many recipients, `500`/`501` syntax errors, `502` for `STARTTLS`/`AUTH` (not implemented), `503` bad sequence, `550` relay denied, `552` message too large
- `EHLO` advertises `SIZE` (the configured cap) and `8BITMIME`
- DATA dot-unstuffing, CRLF normalisation, and the null reverse-path `MAIL FROM:<>` used by bounces
- Relay policy: `--domains` restricts accepted recipients to those domains (plus an allow-list for individual addresses); with no `--domains` the server accepts mail for any domain — fine on localhost, do not expose it to a network

## Design decisions

1. **The session state machine never sees a socket.** `SmtpSession` talks to an `ISmtpTransport` (one line in, one line out). The TCP transport is a thin wrapper, and the tests drive the whole protocol — including DATA, size limits, and relay rules — through an in-memory fake. That is why the protocol has 12 tests and zero of them need a network.
2. **One message file per recipient mailbox.** The spool is `spool/<domain>/<local>/<id>.eml` plus a small `.json` envelope file. A message is only visible once both files are renamed into place, so a crash mid-delivery never leaves a half-written message. The id is a SHA-256 of envelope + content, so an identical replay collapses to one file.
3. **Delivery is a callback, not a store dependency.** The session hands the envelope and data to a `Func` the server supplies. The server's version stores per recipient; a test's version records the call. Nothing in the protocol engine knows about the disk.
4. **No dependencies at all.** The server, the client, and the tests use only the .NET base class library (xUnit for tests). There is nothing to configure and nothing to go stale.

## Project layout

```
src/SmtpLite/
  Program.cs        CLI dispatch (serve / list / show / search / delete / stats / send)
  SmtpSession.cs    RFC 5321 state machine + ISmtpTransport seam
  SmtpServer.cs     concurrent TCP listener + TcpSmtpTransport
  SmtpClient.cs     minimal SMTP client used by `send`
  MailboxStore.cs   Maildir-style spool: atomic save, list, search, delete, stats
  EmailAddress.cs   strict address + path parsing (incl. quoted local-parts)
  EmailMessage.cs   envelope + raw data, content-hash id, header lookup
  SmtpConfig.cs     hostname, port, size cap, relay policy
tests/SmtpLite.Tests/
  EmailAddressTests.cs   SmtpSessionTests.cs
  MailboxStoreTests.cs   ServerTests.cs   (loopback tests, env-gated)
```

## Running the tests

```bash
dotnet build
```

`dotnet test` needs a working vstest host, which some sandboxes block; if it
hangs, run the tests through a reflection harness that invokes every `[Fact]`
directly (see `tests/` — the harness lives outside the repo). The three
`ServerTests` open real loopback TCP connections and are skipped unless
`SMTP_E2E=1` is set:

```bash
SMTP_E2E=1 dotnet test
```

32 tests: 10 address parsing, 12 session/protocol, 7 store, 3 end-to-end
(2 of the 3 also exercise the `send` client, including 5 concurrent clients).

## Requirements

- .NET 8 SDK
