using System.Text.Json;
using System.Text.Json.Nodes;
using CloudEventData;
using Evento;

namespace Adapter;

/// <summary>
/// Who sent a command (behavioralstate/spec#149): the edge writes it on every command's payload from the credential
/// (<c>SenderId</c>, <c>SenderKind</c>: person, agent, node, admin or system), and no schema declares it. The Worker lifts it
/// off the payload before the schema reads it and records it in the command's metadata, which every event of that command
/// carries: <c>sender-id</c> and <c>sender-kind</c>, the one record of who did it, never an event's field. A command that
/// names none (one put on the queue by the testbed or a component itself) records none; one that names a sender the edge
/// never writes (a kind outside the five, an id that is no text or longer than 256, either without the other) is refused by
/// the field's name, as a schema refuses, and recorded as nothing. An agent's command also names the key it was sent with
/// (behavioralstate/spec#311): <c>SenderKey</c>, the key's id on its account, and <c>SenderKeyLabel</c>, who it was issued to,
/// recorded as <c>sender-key</c> and <c>sender-key-label</c>, so what an agent did reads by its key even once the key is revoked.
/// Either without the other, or on a sender that is not an agent, is refused by the field's name.
/// </summary>
public static class Sender
{
    public const string IdField = "SenderId";
    public const string KindField = "SenderKind";
    public const string IdKey = "sender-id";
    public const string KindKey = "sender-kind";
    public const string KeyField = "SenderKey";
    public const string KeyLabelField = "SenderKeyLabel";
    public const string KeyKey = "sender-key";
    public const string KeyLabelKey = "sender-key-label";
    public const int IdMaxLength = 256;
    public static readonly string[] Kinds = ["person", "agent", "node", "admin", "system"];

    public static (string? Id, string? Kind, string? Key, string? KeyLabel) Lift(CloudEventRequest request)
    {
        JsonObject? data;
        try
        {
            data = request.Data?.ToString() is { } text ? JsonNode.Parse(text) as JsonObject : null;
        }
        catch (JsonException)
        {
            return (null, null, null, null);
        }
        if (data is null || (!data.ContainsKey(IdField) && !data.ContainsKey(KindField) && !data.ContainsKey(KeyField) && !data.ContainsKey(KeyLabelField))) return (null, null, null, null);
        var id = Text(data, IdField);
        var kind = Text(data, KindField);
        if (id is null || id.Trim().Length == 0 || id.Length > IdMaxLength)
            throw Refused(request, $"{IdField} must be the sender's id as the edge read it, text of 1 to {IdMaxLength} characters");
        if (kind is null || !Kinds.Contains(kind))
            throw Refused(request, $"{KindField} must be one of {string.Join(", ", Kinds)}");
        string? key = null, label = null;
        if (data.ContainsKey(KeyField) || data.ContainsKey(KeyLabelField))
        {
            key = Text(data, KeyField);
            label = Text(data, KeyLabelField);
            if (kind != "agent")
                throw Refused(request, $"{KeyField} is named only on an agent's command, as the edge writes it for the key that sent it");
            if (key is null || key.Trim().Length == 0 || key.Length > IdMaxLength)
                throw Refused(request, $"{KeyField} must be the key's id as the edge read it, text of 1 to {IdMaxLength} characters");
            if (label is null || label.Length > IdMaxLength)
                throw Refused(request, $"{KeyLabelField} must be the key's label as the edge read it, text of at most {IdMaxLength} characters");
        }
        var sender = ((string?)id, (string?)kind, key, label);
        data.Remove(IdField);
        data.Remove(KindField);
        data.Remove(KeyField);
        data.Remove(KeyLabelField);
        request.Data = data.ToJsonString();
        return sender;
    }

    public static void Record(Message command, (string? Id, string? Kind, string? Key, string? KeyLabel) sender)
    {
        if (sender.Id is null || sender.Kind is null || command.Metadata is null) return;
        command.Metadata[IdKey] = sender.Id;
        command.Metadata[KindKey] = sender.Kind;
        if (sender.Key is null || sender.KeyLabel is null) return;
        command.Metadata[KeyKey] = sender.Key;
        command.Metadata[KeyLabelKey] = sender.KeyLabel;
    }

    private static string? Text(JsonObject data, string name) =>
        data[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static ArgumentException Refused(CloudEventRequest request, string why) =>
        new($"'{request.DataSchema}' refused the sender of CloudRequest '{request.Id}': {why}");
}
