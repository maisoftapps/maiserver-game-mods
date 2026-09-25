# Test plugins

Never packed, never published, never on a customer's server. They exist to
break a game on purpose on a throwaway test server, so the host's safety nets
can be proven live.

- `valheim/BootBreaker`: reads `BepInEx/config/bootbreaker.mode` at load,
  before the world loads. `crash` kills the process (Wings sees the server go
  offline while starting); `hang` never returns (Wings keeps saying starting).
  Anything else, or no file, does nothing. Used to test the monorepo's boot
  watchdog (`packages/core-api/src/boot-watchdog.ts`).

Build: `cd test-plugins/valheim/BootBreaker && dotnet build -c Release -o out`
(DOTNET_ROOT as in the root README; `refs/valheim` filled by `tools/fetch-refs`).
