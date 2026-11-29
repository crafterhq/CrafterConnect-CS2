using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Crafter.Connectors.Core
{
    /// <summary>Connector settings shared by every game (docs/architecture/game-connectors.md section 6).</summary>
    public sealed class ConnectorSettings
    {
        public const string DefaultApiUrl = "https://api.crafter.net.tr";

        public string ApiUrl { get; set; } = DefaultApiUrl;
        public string ServerToken { get; set; } = "";
        public int PollIntervalSeconds { get; set; } = 10;
        public bool OnlineOnly { get; set; } = true;
        public int CommandDelayMs { get; set; } = 250;
        public bool Debug { get; set; }

        public string NormalizedApiUrl =>
            string.IsNullOrWhiteSpace(ApiUrl) ? DefaultApiUrl : ApiUrl.Trim().TrimEnd('/');

        public int EffectivePollSeconds => PollIntervalSeconds < 5 ? 5 : PollIntervalSeconds;

        public int EffectiveCommandDelayMs => CommandDelayMs < 0 ? 0 : CommandDelayMs;

        /// <summary>A token pasted in the config wins over the one saved by the connect command.</summary>
        public static string ResolveToken(string? configured, string? saved) =>
            string.IsNullOrWhiteSpace(configured) ? saved ?? "" : configured!.Trim();
    }

    /// <summary>A player currently on the game server.</summary>
    public sealed class OnlinePlayer
    {
        /// <summary>SteamID64 for Steam games, otherwise null.</summary>
        public string? SteamId64 { get; set; }

        /// <summary>Live in-game name.</summary>
        public string Name { get; set; } = "";

        /// <summary>Game-specific slot / user id (CS2 #userid), otherwise null.</summary>
        public string? UserId { get; set; }
    }

    /// <summary>Server facts sent on connect.</summary>
    public sealed class ServerInfo
    {
        public string? Name { get; set; }
        public string? Host { get; set; }
        public int Port { get; set; }
        public string? GameVersion { get; set; }
        public int MaxPlayers { get; set; }
    }

    public sealed class CommandIdentity
    {
        [JsonPropertyName("type")]
        public string? Type { get; set; }

        [JsonPropertyName("value")]
        public string? Value { get; set; }
    }

    /// <summary>One queued delivery from GET /plugin/v2/commands.</summary>
    public sealed class PendingCommand
    {
        [JsonPropertyName("commandId")]
        public string CommandId { get; set; } = "";

        [JsonPropertyName("command")]
        public string Command { get; set; } = "";

        [JsonPropertyName("player")]
        public string? Player { get; set; }

        [JsonPropertyName("identity")]
        public CommandIdentity? Identity { get; set; }

        [JsonPropertyName("requireOnline")]
        public bool? RequireOnline { get; set; }

        /// <summary>Bridge connector action (#412); not supported by these connectors.</summary>
        [JsonPropertyName("connector")]
        public object? Connector { get; set; }
    }

    internal sealed class PollResponse
    {
        [JsonPropertyName("commands")]
        public List<PendingCommand>? Commands { get; set; }
    }

    internal sealed class ConnectResponse
    {
        [JsonPropertyName("serverId")]
        public string? ServerId { get; set; }

        [JsonPropertyName("serverToken")]
        public string? ServerToken { get; set; }

        [JsonPropertyName("identityType")]
        public string? IdentityType { get; set; }

        [JsonPropertyName("store")]
        public StoreInfo? Store { get; set; }
    }

    internal sealed class StoreInfo
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    internal sealed class ErrorResponse
    {
        [JsonPropertyName("type")]
        public string? Type { get; set; }
    }

    public sealed class Ack
    {
        [JsonPropertyName("commandId")]
        public string CommandId { get; set; } = "";

        [JsonPropertyName("status")]
        public string Status { get; set; } = "executed";
    }

    public sealed class Nack
    {
        [JsonPropertyName("commandId")]
        public string CommandId { get; set; } = "";

        [JsonPropertyName("reason")]
        public string Reason { get; set; } = "";
    }

    /// <summary>Result of a successful connect.</summary>
    public sealed class ConnectResult
    {
        public string ServerId { get; set; } = "";
        public string ServerToken { get; set; } = "";
        public string? StoreName { get; set; }
    }

    /// <summary>Standard nack reasons (protocol section 4.5).</summary>
    public static class NackReasons
    {
        public const string PlayerIdentityInvalid = "player_identity_invalid";
        public const string UnsafeVariable = "unsafe_variable";
        public const string CommandFailed = "command_failed";
        public const string ConnectorUnsupported = "connector_unsupported";
        public const string UnknownVariable = "unknown_variable";
    }
}
