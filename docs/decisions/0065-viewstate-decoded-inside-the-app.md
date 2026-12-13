# 0065: Web Forms ViewState is decrypted inside the legacy app by the recorder; viewstate-reader stays plumbing that decodes plain bytes

Date: 2026-12-04

## Context

#112 proposed reading Web Forms ViewState with [viewstate-reader](https://github.com/cadamsmith/viewstate-reader),
a separate MIT library that decodes the `ObjectStateFormatter` token stream as data, without deserializing it. Its
first test on real pages failed: all five pages captured from the Larkspur app (cadamsmith/quelvo-corpus#41) carry
encrypted ViewState. Larkspur sets `httpRuntime targetFramework="4.8"` and the eShop Web Forms app sets `4.6.1`.
Either puts ASP.NET in its 4.5 crypto mode, where ViewState is always encrypted and signed, whatever
`ViewStateEncryptionMode` says. Neither sets a `machineKey`, so the keys are generated on each machine. Most Web
Forms apps still running will be the same.

There are two ways to get readable ViewState:

1. **Offline, with the app's `machineKey`.** The library implements ASP.NET 4.5 decryption and is given the key.
2. **Inside the app.** The recorder already runs in the legacy app's pipeline, where ASP.NET has the keys and
   decrypts ViewState itself.

## Decision

- **Quelvo decrypts inside the app (way 2).** The recorder reads ViewState after ASP.NET has decrypted it and hands
  the plain bytes to viewstate-reader's decoder. No `machineKey` is ever asked for, copied or stored. A `machineKey`
  lets whoever holds it forge ViewState, which can run code on the client's server, so holding one is a liability
  ADR 0061's recording rules shouldn't take on. This also works when the keys are generated per machine, the default.
- **viewstate-reader is plumbing for Quelvo,** decided by the owner. It stays a decoder of unencrypted bytes. Offline
  decryption with a supplied key isn't planned.
- **It's Milestone 2 work.** Decrypting in the recorder means reading System.Web internals by reflection (the
  ViewState protection purpose isn't public), which is Recorder work under ADR 0063, not the M1 sell-ready subset
  (ADR 0059). Nothing is built until Milestone 2 (#3) picks it up.

## Consequences

- #112's plan stands, with step 3 (scrubbing inside ViewState) and step 4 (replay on decoded ViewState) depending
  on the recorder decrypting first. Step 2 (a scan rule) needs a recorded session, not a page saved from a browser.
- Reflection on System.Web internals is fragile in general, but .NET Framework 4.8 no longer changes. The recorder
  must still fail safe: when it can't decrypt, it treats ViewState as it does today (ADR 0023) and traces why.
- The token table in viewstate-reader is still unchecked against a real app. The first check comes from the first
  decrypted ViewState the recorder produces on a corpus app.
- The decrypted state is the client's data: the recorder scrubs it before it is written, like any other input.
