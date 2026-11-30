# Pinggy binding experiment — excluded from the application

The user rejected a hard 60-minute relay cutoff. Pinggy Free therefore does not satisfy the selected product requirements. This project is an isolated, unselected binding experiment. The application, solution and release package do not reference it, and no Pinggy binary is bundled here.

`PinggyNative.cs` and `PinggyRelayProvider.cs` compiled successfully before being moved out of production Core. The C# binding's native metadata/export smoke check succeeded, but its configuration, connection, cancellation and shutdown path has **not** been exercised against a live tunnel. No C# public session was started after the user rejected the cap.

A separate, earlier Node SDK probe used one anonymous session and relayed 64-, 1024- and 1200-byte datagrams from each of two ordinary UDP sockets; the local echo server observed two distinct peer identities. That is data-plane evidence for the managed service, not runtime validation of this C# implementation or the original game. The raw Node probe has `passed=false` because it queried `isActive()` after `stop()` had discarded the SDK's active object; its six datagram comparisons succeeded. Post-stop external non-forwarding was not tested.

The experimental binding pins official libpinggy 0.3.2 Windows x64 `pinggy.dll` SHA256:

`62910e8b2b94d969cbe19eb1cc29f32742834b4f72e6c5fa5eee7506de5e8bd2`

This DLL from the official libpinggy Windows MT release is byte-identical to the DLL in the Node SDK 0.5.4 native package. The library reports version `0.3.2` and commit `6b8804bc2162929c223eb266b18e400c8687f5f8`. C references are `uint32`, native booleans are `uint8`, callback URL counts are `int16`, and the ABI uses Cdecl with UTF-8 strings.

Official sources:

- [libpinggy 0.3.2 release](https://github.com/Pinggy-io/libpinggy/releases/tag/v0.3.2), [C header](https://github.com/Pinggy-io/libpinggy/blob/v0.3.2/src/sdk/pinggy.h), [Apache-2.0 license](https://github.com/Pinggy-io/libpinggy/blob/v0.3.2/LICENSE).
- [Node SDK 0.5.4 release](https://github.com/Pinggy-io/sdk-nodejs/releases/tag/0.5.4), [Node wrapper MIT license](https://github.com/Pinggy-io/sdk-nodejs/blob/main/LICENSE).
- [UDP usage](https://pinggy.io/docs/udp_tunnels/), [pricing and free-session timeout FAQ](https://pinggy.io/), [long-running Pro-token usage](https://pinggy.io/docs/guides/long_running_tunnels/).
- [Service terms](https://pinggy.io/terms_of_service/): client redistribution and service/customer-account rights are separate from the source licenses. Full static dependency notice verification is unfinished; no release distribution is approved by this experiment.

Original downloads, source hashes and sanitized runtime evidence are retained under `RES/research/pokemon-party-companion/{sources/pinggy-2026-12-01,evidence/pinggy-udp-2026-12-01}` outside this Git repository. See `docs/pinggy-integration.md` for the evidence boundary.
