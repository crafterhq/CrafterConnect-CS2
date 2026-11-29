using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using Crafter.Connectors.Core;
using Microsoft.Extensions.Logging;

namespace Crafter.Connectors.Cs2
{
    /// <summary>configs/plugins/CrafterConnector/CrafterConnector.json (protocol section 6).</summary>
    public sealed class CrafterConfig : BasePluginConfig
    {
        [JsonPropertyName("apiUrl")]
        public string ApiUrl { get; set; } = ConnectorSettings.DefaultApiUrl;

        /// <summary>Optional: paste a token here instead of running css_crafter_connect.</summary>
        [JsonPropertyName("serverToken")]
        public string ServerToken { get; set; } = "";

        [JsonPropertyName("pollIntervalSeconds")]
        public int PollIntervalSeconds { get; set; } = 10;

        [JsonPropertyName("onlineOnly")]
        public bool OnlineOnly { get; set; } = true;

        [JsonPropertyName("commandDelayMs")]
        public int CommandDelayMs { get; set; } = 250;

        [JsonPropertyName("debug")]
        public bool Debug { get; set; }
    }

    /// <summary>Token written by css_crafter_connect (data/state.json, never logged).</summary>
    internal sealed class SavedState
    {
        [JsonPropertyName("serverId")]
        public string? ServerId { get; set; }

        [JsonPropertyName("serverToken")]
        public string? ServerToken { get; set; }
    }

    public sealed class CrafterConnectorPlugin : BasePlugin, IPluginConfig<CrafterConfig>, IGameAdapter
    {
        public const string Version = "1.0.0";

        public override string ModuleName => "Crafter Connector";
        public override string ModuleVersion => Version;
        public override string ModuleAuthor => "Crafter";
        public override string ModuleDescription => "Delivers Crafter store purchases to this CS2 server";

        public CrafterConfig Config { get; set; } = new CrafterConfig();

        private DeliveryService? _delivery;
        private SavedState _state = new SavedState();

        // IGameAdapter
        public string Game => "cs2";
        public string Platform => "counterstrikesharp";
        public string PluginVersion => Version;
        public string DataDirectory => Path.Combine(ModuleDirectory, "data");
        private string StatePath => Path.Combine(DataDirectory, "state.json");

        public void OnConfigParsed(CrafterConfig config)
        {
            Config = config;
        }

        public override void Load(bool hotReload)
        {
            Directory.CreateDirectory(DataDirectory);
            _state = ReadState();
            _delivery = new DeliveryService(this, CurrentSettings);
            _delivery.Start();
        }

        public override void Unload(bool hotReload)
        {
            _delivery?.Dispose();
            _delivery = null;
        }

        private ConnectorSettings CurrentSettings() => new ConnectorSettings
        {
            ApiUrl = Config.ApiUrl,
            // A token pasted in the config wins over the saved one
            ServerToken = string.IsNullOrWhiteSpace(Config.ServerToken) ? _state.ServerToken ?? "" : Config.ServerToken.Trim(),
            PollIntervalSeconds = Config.PollIntervalSeconds,
            OnlineOnly = Config.OnlineOnly,
            CommandDelayMs = Config.CommandDelayMs,
            Debug = Config.Debug,
        };

        private SavedState ReadState()
        {
            try
            {
                return File.Exists(StatePath)
                    ? JsonSerializer.Deserialize<SavedState>(File.ReadAllText(StatePath)) ?? new SavedState()
                    : new SavedState();
            }
            catch (Exception error)
            {
                LogWarning($"[Crafter] Could not read data/state.json ({error.GetType().Name}); link the server again.");
                return new SavedState();
            }
        }

        [ConsoleCommand("css_crafter_connect", "Link this server to a Crafter store: css_crafter_connect <CODE>")]
        [CommandHelper(minArgs: 1, usage: "<CODE>", whoCanExecute: CommandUsage.SERVER_ONLY)]
        public void OnConnectCommand(CCSPlayerController? player, CommandInfo command)
        {
            var code = command.GetArg(1);
            var delivery = _delivery;
            if (delivery == null) return;
            command.ReplyToCommand("[Crafter] Linking…");
            Task.Run(async () =>
            {
                try
                {
                    var result = await delivery.ConnectAsync(code).ConfigureAwait(false);
                    LogInfo($"[Crafter] Server linked (server id {result.ServerId}).");
                }
                catch (ConnectFailedException error)
                {
                    LogError($"[Crafter] Link failed: {error.ErrorType}. Create a new code in the Crafter panel and try again.");
                }
                catch (Exception error)
                {
                    LogError($"[Crafter] Link failed: {error.GetType().Name}: {error.Message}");
                }
            });
        }

        [ConsoleCommand("css_crafter_status", "Show the Crafter connector status")]
        [CommandHelper(whoCanExecute: CommandUsage.SERVER_ONLY)]
        public void OnStatusCommand(CCSPlayerController? player, CommandInfo command)
        {
            var settings = CurrentSettings();
            command.ReplyToCommand(
                $"[Crafter] v{Version}, linked: {!string.IsNullOrWhiteSpace(settings.ServerToken)} " +
                $"(token {DeliveryService.TokenPrefix(settings.ServerToken)}), running: {_delivery?.IsRunning == true}");
        }

        public void SaveToken(string serverToken, string serverId)
        {
            _state = new SavedState { ServerId = serverId, ServerToken = serverToken };
            Directory.CreateDirectory(DataDirectory);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(_state));
            if (!string.IsNullOrWhiteSpace(Config.ServerToken))
                LogWarning("[Crafter] serverToken in the config overrides the new link; clear it in CrafterConnector.json.");
        }

        /// <summary>
        /// Runs <paramref name="work"/> on the game thread. A hibernating server (sv_hibernate_when_empty 1) runs no
        /// frames: after the timeout the work is abandoned (it will never run late, so a command cannot run twice) and
        /// GameBusyException tells the loop to retry next cycle.
        /// </summary>
        private static async Task<T> OnGameThread<T>(Func<T> work)
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var state = 0; // 0 queued, 1 running, 2 abandoned
            Server.NextFrame(() =>
            {
                if (Interlocked.CompareExchange(ref state, 1, 0) != 0) return;
                try
                {
                    done.SetResult(work());
                }
                catch (Exception error)
                {
                    done.SetException(error);
                }
            });
            var finished = await Task.WhenAny(done.Task, Task.Delay(GameThreadTimeout)).ConfigureAwait(false);
            if (finished != done.Task && Interlocked.CompareExchange(ref state, 2, 0) == 0)
                throw new GameBusyException();
            return await done.Task.ConfigureAwait(false);
        }

        private static readonly TimeSpan GameThreadTimeout = TimeSpan.FromSeconds(10);

        public Task<IReadOnlyList<OnlinePlayer>> GetOnlinePlayersAsync() =>
            OnGameThread<IReadOnlyList<OnlinePlayer>>(() => Utilities.GetPlayers()
                .Where(p => p != null && p.IsValid && !p.IsBot && !p.IsHLTV && p.SteamID != 0)
                .Select(p => new OnlinePlayer
                {
                    SteamId64 = p.SteamID.ToString(),
                    Name = p.PlayerName ?? "",
                    UserId = p.UserId?.ToString(),
                })
                .ToList());

        public Task ExecuteAsync(string command) =>
            OnGameThread<bool>(() =>
            {
                Server.ExecuteCommand(command);
                return true;
            });

        private ServerInfo? _lastInfo;

        public async Task<ServerInfo> GetServerInfoAsync()
        {
            try
            {
                _lastInfo = await OnGameThread(() => new ServerInfo
                {
                    Name = ConVar.Find("hostname")?.StringValue,
                    Host = ConVar.Find("ip")?.StringValue,
                    Port = ConVar.Find("hostport")?.GetPrimitiveValue<int>() ?? 27015,
                    GameVersion = null,
                    MaxPlayers = Server.MaxPlayers,
                }).ConfigureAwait(false);
            }
            catch (GameBusyException) when (_lastInfo != null)
            {
                // Hibernating: report the last known facts
            }
            return _lastInfo ?? throw new GameBusyException();
        }

        public void LogInfo(string message) => Logger.LogInformation("{Message}", message);
        public void LogWarning(string message) => Logger.LogWarning("{Message}", message);
        public void LogError(string message) => Logger.LogError("{Message}", message);
    }
}
