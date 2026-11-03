using System.Text;
using System.Text.Json;
using Json.Schema;

namespace Adapter;

/// <summary>
/// The commands this component takes, one JSON Schema (2020-12) each under Schemas/&lt;name&gt;/&lt;version&gt;/schema.json, in
/// the shape of Windlet.Api's catalogue: x-source, x-scope (who may send it: platform, tenant, admin) and x-sender: person
/// where only the signed-in person sends it. The edge validates and gates on the same shape before a command is queued; the
/// Worker validates again here, so a payload that reaches the stream is one the schema allowed, whatever queued it.
/// </summary>
public sealed class SchemaCatalogue
{
    private readonly Dictionary<string, JsonSchema> _schemas;

    private SchemaCatalogue(Dictionary<string, JsonSchema> schemas) => _schemas = schemas;

    /// <summary>The schema ids ("name/version") the catalogue holds.</summary>
    public IReadOnlyCollection<string> Ids => _schemas.Keys;

    public bool Has(string dataSchema) => _schemas.ContainsKey(dataSchema);

    /// <summary>Loads every Schemas/&lt;name&gt;/&lt;version&gt;/schema.json under the root; the root the host ships beside its binaries by default.</summary>
    public static SchemaCatalogue FromDirectory(string? root = null)
    {
        root ??= Path.Combine(AppContext.BaseDirectory, "Schemas");
        var schemas = new Dictionary<string, JsonSchema>(StringComparer.Ordinal);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"No schema catalogue at '{root}'");
        foreach (var file in Directory.EnumerateFiles(root, "schema.json", SearchOption.AllDirectories))
        {
            var version = Path.GetFileName(Path.GetDirectoryName(file)!);
            var name = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(file)!)!);
            // FromText, not FromFile: a file-backed schema registers its URI globally, and a second catalogue would be refused.
            schemas[$"{name}/{version}"] = JsonSchema.FromText(File.ReadAllText(file));
        }
        return new SchemaCatalogue(schemas);
    }

    /// <summary>
    /// Null when the payload is what the schema allows; otherwise every refusal, one per line, naming the field (the same text
    /// the edge answers in a 400). An unknown schema is nobody's refusal here: the mapper lookup says so.
    /// </summary>
    public string? Validate(string dataSchema, string payload)
    {
        if (!_schemas.TryGetValue(dataSchema, out var schema)) return null;
        JsonElement element;
        try
        {
            element = JsonDocument.Parse(payload).RootElement;
        }
        catch (JsonException e)
        {
            return $"the payload is not JSON: {e.Message}";
        }
        var result = schema.Evaluate(element, new EvaluationOptions { OutputFormat = OutputFormat.List, RequireFormatValidation = true });
        if (result.IsValid) return null;

        var errors = new StringBuilder();
        if (result.Details is { Count: > 0 })
            foreach (var detail in result.Details.Where(d => !d.IsValid && d.Errors is { Count: > 0 }))
                foreach (var error in detail.Errors!)
                    errors.AppendLine($"{detail.InstanceLocation} {error.Key}: {error.Value}");
        if (result.Errors is { Count: > 0 })
            foreach (var error in result.Errors)
                errors.AppendLine($"{error.Key}: {error.Value}");
        return errors.Length > 0 ? errors.ToString().TrimEnd() : "the payload is not what the schema allows";
    }
}
