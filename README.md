# CrafterConnect for Counter-Strike 2

Crafter store connector for Counter-Strike 2 (CounterStrikeSharp). It delivers purchases from your [Crafter](https://crafter.net.tr) store to
your game server in real time over WebSocket (automatic HTTP long-poll fallback), with online-only delivery and
exactly-once command execution.

**Requires:** CS2 server with Metamod:Source and CounterStrikeSharp.

## Install

Download the files from [GitHub Releases](https://github.com/crafterhq/CrafterConnect-CS2/releases/latest):

| File | Where it goes |
| :-- | :-- |
| `crafter-connector-cs2-1.1.0.zip` | unzip into the server's `game/csgo/` folder (creates `addons/counterstrikesharp/plugins/CrafterConnector/CrafterConnector.dll`) |

## Connect

1. In the Crafter panel open **Servers → Connect server**, choose Counter-Strike 2 and copy the link code (`XXXX-XXXX`, valid
   15 minutes, single use).
2. Run on the **server console** (not in game):

   ```
   css_crafter_connect XXXX-XXXX
   ```

3. `css_crafter_status` shows whether the server is linked and which transport it uses. The server token is stored locally;
   keep that file private.

Config file: `game/csgo/addons/counterstrikesharp/configs/plugins/CrafterConnector/CrafterConnector.json`. Every key is described under *Config* below.

## Links

- Documentation: https://docs.crafter.net.tr/en/guide/game-servers/cs2
- Support and store: https://crafter.net.tr
- Releases: https://github.com/crafterhq/CrafterConnect-CS2/releases
- Changelog: [CHANGELOG.md](CHANGELOG.md)
- License: [MIT](LICENSE)

---

Delivers Crafter store purchases to a CS2 server. Protocol: Crafter game connector protocol 3.

## Requirements

- CS2 dedicated server with [Metamod:Source](https://www.sourcemm.net/) and
  [CounterStrikeSharp](https://docs.cssharp.dev/) installed.
- Outbound HTTPS and WebSocket (wss, port 443) to the Crafter API. Without WebSocket the connector still works over
  HTTP long-poll.

## Install in detail

1. Build `src/CrafterConnector.csproj` (or take `CrafterConnector.dll` from the latest GitHub release).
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
| `transport` | `auto` | `auto`: WebSocket with automatic HTTP long-poll fallback; `http`: HTTP long-poll only |
| `pollIntervalSeconds` | `10` | HTTP mode: pause after a failed or busy cycle (min 5); long polls run back to back |
| `onlineOnly` | `true` | Deliver only to players who are on the server |
| `commandDelayMs` | `250` | Pause between commands |
| `debug` | `false` | Verbose logs |

## Transport

The connector talks to Crafter over **WebSocket protocol 3** (protocol 3)
and falls back to **HTTP long-poll** by itself:

- Start: WebSocket to `wss://<api>/website/plugin/wss?protocol=3` with the token in the `Authorization` header (never
  in the URL). Purchases are pushed the moment they are paid; acks, player joins/quits and a ping every 25 s go over
  the same socket. The backend can ask the server for its player list, a player's online state and the server status.
- Reconnect: backoff 1 s, 2 s, 4 s … 60 s with jitter, reset after a minute of uptime. Close codes from the backend
  are honoured (4003 store unavailable → 5 min, 4009 another process uses the same token → warning, ≥ 60 s, …).
- Fallback: after 3 failed handshakes in a row (proxy or firewall without WebSocket support) or close 4004 it switches
  to `GET /plugin/v2/commands?wait=25` long-poll and tries the WebSocket again every 5 min (30 min after 4004). When the
  WebSocket is back the current long poll finishes and HTTP stops. Nothing is lost or run twice in the switch: the
  executed-command journal and the in-flight set skip duplicates, unconfirmed acks are resent.
- Revocation (close 4001 or HTTP 401) stops both transports with one log line; run the connect command again.
- `transport: http` (config) skips the WebSocket entirely.

The status command shows the transport in use, e.g. `transport: websocket (session ws_…)` or
`transport: http long-poll (WebSocket retry in 4 min)`.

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
