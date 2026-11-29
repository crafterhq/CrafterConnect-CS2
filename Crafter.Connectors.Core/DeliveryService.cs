using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Crafter.Connectors.Core
{
    /// <summary>
    /// The game thread did not run the work in time (for example a hibernating CS2 server). Not a delivery failure:
    /// the command is not acked and is handed out again later.
    /// </summary>
    public sealed class GameBusyException : Exception
    {
        public GameBusyException() : base("The game thread is not available right now") { }
    }

    /// <summary>What a game platform provides to the shared delivery loop.</summary>
    public interface IGameAdapter
    {
        /// <summary>Catalog game id (rust, cs2, unturned, …).</summary>
        string Game { get; }

        /// <summary>Catalog platform id (counterstrikesharp, openmod, …).</summary>
        string Platform { get; }

        string PluginVersion { get; }

        /// <summary>Folder for the executed-command journal and the saved token.</summary>
        string DataDirectory { get; }

        /// <summary>Players online now; implementations switch to the game thread when needed.</summary>
        Task<IReadOnlyList<OnlinePlayer>> GetOnlinePlayersAsync();

        /// <summary>Runs one console command on the game thread; throws when the game rejects it.</summary>
        Task ExecuteAsync(string command);

        Task<ServerInfo> GetServerInfoAsync();

        /// <summary>Stores a new token (and server id) so it survives restarts.</summary>
        void SaveToken(string serverToken, string serverId);

        void LogInfo(string message);
        void LogWarning(string message);
        void LogError(string message);
    }

    /// <summary>
    /// The protocol loop shared by C# connectors: hello, heartbeat every 30 s, poll every N seconds, run commands with
    /// {variables}, ack / nack with a local journal for exactly-once execution (docs/architecture/game-connectors.md).
    /// </summary>
    public sealed class DeliveryService : IDisposable
    {
        private static readonly TimeSpan HeartbeatEvery = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);

        private readonly IGameAdapter _game;
        private readonly Func<ConnectorSettings> _settings;
        private readonly CrafterApiClient _api;
        private readonly ExecutedJournal _journal;
        private readonly List<Ack> _pendingAcks = new List<Ack>();
        private readonly List<Nack> _pendingNacks = new List<Nack>();
        private readonly object _ackLock = new object();

        private CancellationTokenSource? _cts;
        private Task? _loop;
        private DateTime _lastHeartbeat = DateTime.MinValue;
        private bool _helloSent;
        private TimeSpan _backoff = TimeSpan.Zero;
        private volatile bool _revoked;

        public DeliveryService(IGameAdapter game, Func<ConnectorSettings> settings)
            : this(game, settings, null)
        {
        }

        /// <summary>Sends API requests through <paramref name="handler"/> (tests pass a fake API); null = the default.</summary>
        public DeliveryService(IGameAdapter game, Func<ConnectorSettings> settings, HttpMessageHandler? handler)
        {
            _game = game;
            _settings = settings;
            _api = new CrafterApiClient(settings, UserAgent(game), handler);
            _journal = new ExecutedJournal(game.DataDirectory);
        }

        public static string UserAgent(IGameAdapter game) =>
            $"CrafterConnector/{game.PluginVersion} ({game.Game}; {game.Platform})";

        /// <summary>Retry delay after a failed cycle: 5 s, doubling, at most 5 min (protocol section 4.5).</summary>
        public static TimeSpan NextBackoff(TimeSpan current) =>
            current <= TimeSpan.Zero
                ? TimeSpan.FromSeconds(5)
                : TimeSpan.FromTicks(Math.Min(current.Ticks * 2, MaxBackoff.Ticks));

        public bool IsRunning => _loop != null && !_loop.IsCompleted;

        /// <summary>First 8 characters of the token, the only part that may be logged.</summary>
        public static string TokenPrefix(string? token) =>
            string.IsNullOrEmpty(token) ? "(none)" : token!.Substring(0, Math.Min(8, token.Length)) + "…";

        public void Start()
        {
            Stop();
            var settings = _settings();
            if (string.IsNullOrWhiteSpace(settings.ServerToken))
            {
                _game.LogWarning("[Crafter] Not linked yet. Create a link code in the Crafter panel and run the connect command.");
                return;
            }
            _revoked = false;
            _helloSent = false;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _loop = Task.Run(() => RunAsync(token));
            _game.LogInfo($"[Crafter] Delivery started (token {TokenPrefix(settings.ServerToken)}, poll every {settings.EffectivePollSeconds}s, online-only {settings.OnlineOnly}).");
        }

        public void Stop()
        {
            var cts = _cts;
            _cts = null;
            if (cts == null) return;
            cts.Cancel();
            try
            {
                _loop?.Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
                // cancelled
            }
            cts.Dispose();
            _loop = null;
        }

        public void Dispose()
        {
            Stop();
            _api.Dispose();
        }

        /// <summary>Registers this server with a link code and starts delivering.</summary>
        public async Task<ConnectResult> ConnectAsync(string code)
        {
            var info = await _game.GetServerInfoAsync().ConfigureAwait(false);
            var result = await _api
                .ConnectAsync(code.Trim(), _game.Game, _game.Platform, _game.PluginVersion, info, CancellationToken.None)
                .ConfigureAwait(false);
            _game.SaveToken(result.ServerToken, result.ServerId);
            _game.LogInfo($"[Crafter] Linked to store \"{result.StoreName ?? "?"}\" (token {TokenPrefix(result.ServerToken)}).");
            Start();
            return result;
        }

        private async Task RunAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested && !_revoked)
            {
                var delay = TimeSpan.FromSeconds(_settings().EffectivePollSeconds);
                try
                {
                    await CycleAsync(token).ConfigureAwait(false);
                    _backoff = TimeSpan.Zero;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (TokenRevokedException)
                {
                    _revoked = true;
                    _game.LogError("[Crafter] The server token was revoked (server removed or reconnected). Run the connect command with a new link code.");
                    return;
                }
                catch (Exception error) when (error is RateLimitedException || error is HttpRequestException || error is TaskCanceledException)
                {
                    _backoff = NextBackoff(_backoff);
                    delay = _backoff > delay ? _backoff : delay;
                    _game.LogWarning($"[Crafter] API unreachable ({error.GetType().Name}); retrying in {(int)delay.TotalSeconds}s.");
                }
                catch (GameBusyException)
                {
                    // Acks collected before the game thread stalled are sent on the next cycle
                    if (_settings().Debug) _game.LogInfo("[Crafter] Game thread busy; trying again next cycle.");
                }
                catch (Exception error)
                {
                    _game.LogError($"[Crafter] Delivery cycle failed: {error.GetType().Name}: {error.Message}");
                }
                try
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        /// <summary>One delivery cycle: events, pending acks, poll, run, ack. Public so tests can drive it step by step.</summary>
        public async Task CycleAsync(CancellationToken token)
        {
            var settings = _settings();
            var online = await _game.GetOnlinePlayersAsync().ConfigureAwait(false);

            if (!_helloSent || DateTime.UtcNow - _lastHeartbeat >= HeartbeatEvery)
            {
                var info = await _game.GetServerInfoAsync().ConfigureAwait(false);
                var events = new List<KeyValuePair<string, object>>();
                if (!_helloSent)
                {
                    events.Add(new KeyValuePair<string, object>("hello", new Dictionary<string, object?>
                    {
                        ["platform"] = _game.Platform,
                        ["version"] = _game.PluginVersion,
                        ["protocol"] = 2,
                        ["gameVersion"] = info.GameVersion,
                        ["capabilities"] = Array.Empty<string>(),
                    }));
                }
                events.Add(new KeyValuePair<string, object>("heartbeat", new Dictionary<string, object>
                {
                    ["online"] = online.Count,
                    ["maxPlayers"] = info.MaxPlayers,
                }));
                await _api.SendEventsAsync(events, token).ConfigureAwait(false);
                _helloSent = true;
                _lastHeartbeat = DateTime.UtcNow;
            }

            // Acks from the previous cycle that could not be sent go first
            await FlushAcksAsync(token).ConfigureAwait(false);

            IReadOnlyCollection<string>? filter = null;
            if (settings.OnlineOnly)
                filter = online.Select(IdentityOf).Where(id => !string.IsNullOrEmpty(id)).Select(id => id!).ToList();
            var commands = await _api.PollAsync(filter, token).ConfigureAwait(false);
            if (commands.Count == 0) return;
            if (settings.Debug) _game.LogInfo($"[Crafter] {commands.Count} command(s) received.");

            foreach (var command in commands)
            {
                token.ThrowIfCancellationRequested();
                await HandleAsync(command, online, settings).ConfigureAwait(false);
            }
            await FlushAcksAsync(token).ConfigureAwait(false);
        }

        /// <summary>The identity sent in players=: SteamID64 on Steam games, otherwise the in-game name.</summary>
        private static string? IdentityOf(OnlinePlayer player) =>
            !string.IsNullOrEmpty(player.SteamId64) ? player.SteamId64 : player.Name;

        private static OnlinePlayer? FindOnline(PendingCommand command, IReadOnlyList<OnlinePlayer> online)
        {
            var id = command.Identity?.Value ?? command.Player;
            if (string.IsNullOrEmpty(id)) return null;
            return online.FirstOrDefault(p => p.SteamId64 == id)
                ?? online.FirstOrDefault(p => string.Equals(p.Name, id, StringComparison.OrdinalIgnoreCase));
        }

        private async Task HandleAsync(PendingCommand command, IReadOnlyList<OnlinePlayer> online, ConnectorSettings settings)
        {
            if (string.IsNullOrEmpty(command.CommandId)) return;
            if (command.Connector != null)
            {
                Nack(command.CommandId, NackReasons.ConnectorUnsupported);
                return;
            }
            if (_journal.Contains(command.CommandId))
            {
                // Ran before but the ack was lost: ack again, never run twice
                Ack(command.CommandId);
                return;
            }
            if (command.Identity?.Type == "steam64" && !CommandTemplate.IsValidSteamId64(command.Identity.Value))
            {
                Nack(command.CommandId, NackReasons.PlayerIdentityInvalid);
                return;
            }

            var player = FindOnline(command, online);
            var hasPlayer = !string.IsNullOrEmpty(command.Identity?.Value ?? command.Player);
            var needsOnline = hasPlayer && (command.RequireOnline == true || settings.OnlineOnly
                || CommandTemplate.Uses(command.Command, CommandTemplate.OnlineVariables));
            if (needsOnline && player == null)
            {
                // Not an error: no ack, the backend hands it out again after the ack timeout
                if (settings.Debug) _game.LogInfo($"[Crafter] {command.CommandId} waits for the player to come online.");
                return;
            }

            var rendered = CommandTemplate.Render(command.Command, CommandTemplate.Values(command, player), out var failure);
            if (rendered == null)
            {
                Nack(command.CommandId, failure ?? NackReasons.UnsafeVariable);
                _game.LogWarning($"[Crafter] {command.CommandId} rejected ({failure}).");
                return;
            }

            try
            {
                await _game.ExecuteAsync(rendered).ConfigureAwait(false);
            }
            catch (GameBusyException)
            {
                throw;
            }
            catch (Exception error)
            {
                Nack(command.CommandId, NackReasons.CommandFailed);
                _game.LogWarning($"[Crafter] {command.CommandId} failed: {error.GetType().Name}.");
                return;
            }
            _journal.Add(command.CommandId);
            Ack(command.CommandId);
            _game.LogInfo($"[Crafter] Delivered {command.CommandId}.");
            if (settings.EffectiveCommandDelayMs > 0)
                await Task.Delay(settings.EffectiveCommandDelayMs).ConfigureAwait(false);
        }

        private void Ack(string commandId)
        {
            lock (_ackLock) _pendingAcks.Add(new Ack { CommandId = commandId, Status = "executed" });
        }

        private void Nack(string commandId, string reason)
        {
            lock (_ackLock) _pendingNacks.Add(new Nack { CommandId = commandId, Reason = reason });
        }

        private async Task FlushAcksAsync(CancellationToken token)
        {
            List<Ack> acks;
            List<Nack> nacks;
            lock (_ackLock)
            {
                acks = _pendingAcks.Take(200).ToList();
                nacks = _pendingNacks.Take(200).ToList();
            }
            if (acks.Count == 0 && nacks.Count == 0) return;
            await _api.SendAcksAsync(acks, nacks, token).ConfigureAwait(false);
            lock (_ackLock)
            {
                _pendingAcks.RemoveRange(0, acks.Count);
                _pendingNacks.RemoveRange(0, nacks.Count);
            }
        }
    }
}
