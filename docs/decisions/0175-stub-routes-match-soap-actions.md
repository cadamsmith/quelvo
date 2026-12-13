# 0175: HTTP stub routes can match a SOAP action

Date: 2026-12-10

## Context

ADR 0174 brought WCF clients into scope. While replaying, an app's calls to the services it uses go to the HTTP stub
(ADR 0053), which answers from the first route whose method and path match. A WCF client (or an ASMX one) posts
every operation of a service to the same address, so a route could answer only one way for all of them. A page that
calls two operations of one service would get the wrong answer for one, and replay would report a false difference.

The operation is in the request:

- SOAP 1.1 (`basicHttpBinding`): the `SOAPAction` header, usually quoted (`"urn:x/IService/Op"`). It may be `""`.
- SOAP 1.2 (`wsHttpBinding`): the `action` parameter of the `Content-Type` (`application/soap+xml; action="..."`).

The owner chose to teach the stub to tell operations apart (ADR 0174's alignment round), over one answer per address.

## Decision

- **A route may have `"soapAction"`.** It then matches only a call that names that action, compared exactly, without
  quotes. A route without it matches any call, as before, so existing stubs files keep working.
- **The action comes from the `SOAPAction` header, or else from the `Content-Type`'s `action` parameter.** An empty
  action counts as none.
- **A call's description gets `(SOAPAction <action>)`** when it names one. Two operations at one address are then two
  different calls when the legacy and migrated apps' calls are compared, and an unmatched call says which operation
  it was.
- **Not in this change:** matching on the SOAP body, and comparing envelopes as XML. Bodies still compare as text after
  line endings are made `\n` (ADR 0053). A WCF client on .NET 10 may write an envelope differently from .NET
  Framework's; that is unmeasured, since no eval app is replayed with a SOAP service yet.

## Consequences

- One stubs file can answer every operation of a service. Order still matters: list routes with a `soapAction`
  before a catch-all route for the same path.
- Calls with an action log as `POST /path (SOAPAction urn:...)`. Calls without one log exactly as before.
- Tests: parsing the field, the action from the header (quoted or not) and from the content type, and a stub answering
  two operations at one address and logging a third as unmatched. `Quelvo.Replay.Tests`: 385 passed.
