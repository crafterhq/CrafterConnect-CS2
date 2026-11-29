# Crafter Connector for Counter-Strike 2 (CounterStrikeSharp)

Delivers Crafter store purchases to a CS2 server. Protocol: backend `docs/architecture/game-connectors.md`.

## Requirements

- CS2 dedicated server with [Metamod:Source](https://www.sourcemm.net/) and
  [CounterStrikeSharp](https://docs.cssharp.dev/) installed.
- Outbound HTTPS to the Crafter API.

## Install

1. Build `src/CrafterConnector.csproj` (or take `CrafterConnector.dll` from the CI artifact of this repository).
2. Copy `CrafterConnector.dll` to `game/csgo/addons/counterstrikesharp/plugins/CrafterConnector/`.
3. Start the server once. The config `game/csgo/addons/counterstrikesharp/configs/plugins/CrafterConnector/CrafterConnector.json`
   is created.
4. In the Crafter panel open *Servers → Connect server*, choose Counter-Strike 2 and copy the link code.
5. On the **server console** (not in game) run:

   ```
   css_crafter_connect K7QM-4XPD
   ```

   The token is saved to `plugins/CrafterConnector/data/state.json`. Keep that file private.
6. `css_crafter_status` shows whether the server is linked.

**Hibernation:** an empty CS2 server stops running frames (`sv_hibernate_when_empty 1`), so commands wait until someone
joins. Set `sv_hibernate_when_empty 0` if purchases for player-less commands must run on an empty server.

## Config

| Key | Default | Meaning |
| --- | --- | --- |
| `apiUrl` | `https://api.crafter.net.tr` | Crafter API base URL |
| `serverToken` | empty | Optional: paste a token instead of running the connect command (wins over the saved one) |
| `pollIntervalSeconds` | `10` | Seconds between polls (min 5) |
| `onlineOnly` | `true` | Deliver only to players who are on the server |
| `commandDelayMs` | `250` | Pause between commands |
| `debug` | `false` | Verbose logs |

## Product commands

Commands run on the server console. Variables filled by the connector:

| Variable | Value |
| --- | --- |
| `{steamid64}` / `{player_id}` | Buyer's SteamID64 (from Steam sign-in on the store) |
| `{player_name}` | Live in-game name (waits until the player is online) |
| `{username}` | Live name if online, otherwise the identity |
| `{userid}` | Player slot (`#userid` targets) |

Example: `css_addvip {steamid64} 30` (the command your VIP plugin exposes). The backend placeholders `%steam_id%` and
`%username%` also work.

Only ranks, VIP, reserved slots, tags and other non-item perks may be sold for CS2 (Valve rules). Never sell skins,
knives, gloves, agents, stickers, weapon paints, inventory items, cases or keys.

## Logs

Logs start with `[Crafter]` and show only the first 8 characters of the token.

## Manual smoke test (dev)

Run before a release, on a throwaway server. Needs a dev store with the CS2 flag on and a Steam account linked to the
buyer account.

1. **Server.** SteamCMD, anonymous: `app_update 730 validate` (CS2 dedicated server, ~60 GB disk, 4 GB RAM is
   enough for an empty test server). Install Metamod:Source 2.x and the CounterStrikeSharp *with runtime* build,
   start with `+map de_dust2 -dedicated -port 27015`. `meta list` shows CounterStrikeSharp.
2. **Plugin.** Copy `CrafterConnector.dll` from the CI artifact (`connectors/cs2/`) to
   `addons/counterstrikesharp/plugins/CrafterConnector/`. Expect in the console:
   `[Crafter] Not linked yet. Create a link code in the Crafter panel and run the connect command.`
3. **Config.** In `configs/plugins/CrafterConnector/CrafterConnector.json` set `"apiUrl": "https://dev-api.crafter.net.tr"`,
   `"debug": true`, then `css_plugins reload CrafterConnector`.
4. **Link.** dev-app.crafter.net.tr → the store → *Servers → Connect server* → Counter-Strike 2 → copy the code.
   On the server console: `css_crafter_connect <CODE>`. Expect `[Crafter] Linked to store "<store>" (token cct_xxxx…)`
   and `[Crafter] Delivery started (token cct_xxxx…, poll every 10s, online-only True)`. The server shows as
   online in the panel within ~30 s. `data/state.json` exists; the full token appears nowhere in the console log.
5. **Product.** Create a test product (kind `vip`) on that server with the command `say crafter test {steamid64}`.
6. **Purchase.** Join the server with the Steam account, buy the product on the dev storefront (test payment).
   Within ~10 s: `[Crafter] 1 command(s) received.`, the `say` line with your SteamID64, `[Crafter] Delivered cmd_…`.
   The order shows as delivered in the panel.
7. **Online-only.** Leave the server, buy again: nothing runs. Join: it runs within one poll.
8. **Exactly once.** `css_plugins reload CrafterConnector` right after a delivery: the command does not run again.
9. **Revoke.** Delete the server in the panel: one `[Crafter] The server token was revoked …` line, polling stops.
10. **Hibernation.** With `sv_hibernate_when_empty 1` and nobody online, a player-less command waits until someone
    joins (no error, no nack).
