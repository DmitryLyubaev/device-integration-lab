using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeviceLab.Server.Feed;

/// <summary>Every frame the server sends. The JSON "type" field names the subtype.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Hello), "hello")]
[JsonDerivedType(typeof(Reset), "reset")]
[JsonDerivedType(typeof(Replay), "replay")]
[JsonDerivedType(typeof(Reading), "reading")]
[JsonDerivedType(typeof(Live), "live")]
[JsonDerivedType(typeof(Gap), "gap")]
public abstract record ServerMessage;

/// <summary>First frame on every connection.</summary>
public sealed record Hello(string StreamId, long OldestSeq, long LatestSeq) : ServerMessage;

/// <summary>The browser's stream belongs to an earlier server run; it must start again.</summary>
public sealed record Reset(string StreamId) : ServerMessage;

/// <summary>The readings that follow, up to the next <see cref="Live"/>, are history.</summary>
public sealed record Replay(long FromSeq, long ToSeq) : ServerMessage;

public sealed record Reading(string DeviceId, long Seq, double X, double Y, DateTimeOffset T) : ServerMessage;

/// <summary>Everything after this marker is a live reading.</summary>
public sealed record Live(long AfterSeq) : ServerMessage;

/// <summary>Readings in this range are older than the replay window and cannot be sent.</summary>
public sealed record Gap(long MissingFrom, long MissingTo) : ServerMessage;

/// <summary>The browser's first frame: <c>{"type":"resume","deviceId":"reader-01","streamId":"…","lastSeq":10}</c>.</summary>
public sealed record Resume(string DeviceId, string? StreamId, long? LastSeq);

public static class FeedJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        AllowOutOfOrderMetadataProperties = true,
    };

    public static string Serialize(ServerMessage message) => JsonSerializer.Serialize(message, Options);

    public static ServerMessage Deserialize(string json)
        => JsonSerializer.Deserialize<ServerMessage>(json, Options)
           ?? throw new JsonException("Empty server message.");

    /// <summary>Returns null unless the text is a well-formed resume frame.</summary>
    public static Resume? TryParseResume(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "resume") return null;
            if (!root.TryGetProperty("deviceId", out var device) || device.ValueKind != JsonValueKind.String) return null;
            var deviceId = device.GetString();
            if (string.IsNullOrWhiteSpace(deviceId)) return null;

            string? streamId = null;
            if (root.TryGetProperty("streamId", out var stream))
            {
                if (stream.ValueKind == JsonValueKind.String) streamId = stream.GetString();
                else if (stream.ValueKind != JsonValueKind.Null) return null;
            }

            long? lastSeq = null;
            if (root.TryGetProperty("lastSeq", out var last))
            {
                if (last.ValueKind == JsonValueKind.Number && last.TryGetInt64(out var value) && value >= 0) lastSeq = value;
                else if (last.ValueKind != JsonValueKind.Null) return null;
            }

            return new Resume(deviceId, streamId, lastSeq);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
