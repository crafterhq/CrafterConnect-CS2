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
