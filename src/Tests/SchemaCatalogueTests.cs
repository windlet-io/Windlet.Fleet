using System.Text.Json;
using System.Text.Json.Nodes;
using Adapter;
using Microsoft.Extensions.Logging.Abstractions;
using Tests.Fakes;

namespace Tests;

/// <summary>
/// The command catalogue (Adapter/Schemas): one schema per command the Worker maps, in the shape of Windlet.Api's, that
/// every payload sample satisfies and that the Worker refuses a payload by name against.
/// </summary>
public class SchemaCatalogueTests
{
        private static readonly string SchemasRoot = Path.Combine(AppContext.BaseDirectory, "Schemas");
    private static readonly string SamplesRoot = Path.Combine(AppContext.BaseDirectory, "PayloadSamples");

    private static IEnumerable<string> SchemaFiles => Directory.EnumerateFiles(SchemasRoot, "schema.json", SearchOption.AllDirectories);
    private static string SchemaIdOf(string file) =>
        $"{Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(file)!)!)}/{Path.GetFileName(Path.GetDirectoryName(file)!)}";

    private static IEnumerable<string> MapperSchemaIds =>
        typeof(Worker).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && t.Namespace == "Adapter.Mappers")
            .Select(t => t.GetProperty("Schema")!.GetValue(Activator.CreateInstance(t))!.ToString()!);

    [Test]
    public void Every_mapper_has_a_schema_and_every_schema_a_mapper()
    {
        var schemas = SchemaFiles.Select(SchemaIdOf).Order().ToList();
        var mappers = MapperSchemaIds.Order().ToList();
        Assert.That(schemas, Is.EqualTo(mappers), "a command exists only when it has a schema, and a schema only for a command the Worker handles");
        Assert.That(schemas, Has.Count.EqualTo(3));
        Assert.That(SchemaCatalogue.FromDirectory().Ids.Order(), Is.EqualTo(schemas));
    }

    [Test]
    public void Every_schema_is_in_the_shape_of_the_api_catalogue()
    {
        foreach (var file in SchemaFiles)
        {
            var schema = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            var id = SchemaIdOf(file);
            Assert.Multiple(() =>
            {
                Assert.That(schema["$schema"]?.GetValue<string>(), Is.EqualTo("https://json-schema.org/draft/2020-12/schema"), id);
                Assert.That(schema["title"]?.GetValue<string>(), Is.Not.Empty, $"{id}: a title, the command's type");
                Assert.That(schema["description"]?.GetValue<string>(), Does.Contain("Produces:"), $"{id}: a description an agent can act on, naming the events");
                Assert.That(schema["type"]?.GetValue<string>(), Is.EqualTo("object"), id);
                Assert.That(schema["additionalProperties"]?.GetValue<bool>(), Is.False, $"{id}: nothing unnamed goes through");
                Assert.That(schema["required"]?.AsArray(), Is.Not.Empty, id);
                Assert.That(schema["x-source"]?.GetValue<string>(), Is.EqualTo("fleet"), id);
                Assert.That(schema["x-scope"]?.GetValue<string>(), Is.EqualTo("platform"), $"{id}: market-pm's, through the edge");
            });
            var mapperType = typeof(Worker).Assembly.GetTypes().Single(t => t.Namespace == "Adapter.Mappers" && t.Name == schema["title"]!.GetValue<string>() + "Mapper");
            Assert.That(mapperType.GetProperty("Schema")!.GetValue(Activator.CreateInstance(mapperType))!.ToString(), Is.EqualTo(id), "the title is the command the mapper maps");
        }
    }

    [Test]
    public void Every_payload_sample_is_what_its_schema_allows()
    {
        var catalogue = SchemaCatalogue.FromDirectory();
        var samples = Directory.EnumerateFiles(SamplesRoot, "*.json").ToList();
        Assert.That(samples, Has.Count.EqualTo(3));
        Assert.Multiple(() =>
        {
            foreach (var sample in samples)
            {
                var envelope = JsonNode.Parse(File.ReadAllText(sample))!.AsObject();
                var schema = envelope["dataSchema"]!.GetValue<string>();
                Assert.That(catalogue.Has(schema), Is.True, $"{Path.GetFileName(sample)}: {schema} is not in the catalogue");
                var data = envelope["data"]!.AsObject();
                data.Remove(Sender.IdField);
                data.Remove(Sender.KindField);
                Assert.That(catalogue.Validate(schema, data.ToJsonString()), Is.Null, $"{Path.GetFileName(sample)}, its sender lifted as the Worker lifts it");
            }
        });
    }

    [Test]
    public void A_payload_the_schema_refuses_is_refused_by_name_and_nothing_is_stored()
    {
        var fleet = new FleetHarness();

        var refusal = Assert.Throws<ArgumentException>(() => fleet.Send("rent-machine", new Dictionary<string, dynamic?> { ["DiskBytes"] = null }))!;

        Assert.That(refusal.Message, Does.Contain("rent-machine/1.0").And.Contain("DiskBytes"));
        Assert.That(fleet.Store.EventStore, Is.Empty);
        Assert.That(fleet.Provider.Rents, Is.Empty);
    }

    [Test]
    public void A_refusal_never_repeats_the_startup_script()
    {
        var fleet = new FleetHarness();
        var script = "the-one-time-enrolment" + new string('x', 65536);

        var refusal = Assert.Throws<ArgumentException>(() => fleet.Send("rent-machine", new Dictionary<string, dynamic?> { ["StartupScript"] = script }))!;

        Assert.That(refusal.Message, Does.Contain("StartupScript").And.Not.Contain("the-one-time-enrolment"));
    }

    [Test]
    public void What_the_aggregate_would_take_unchecked_the_schema_refuses_first_by_name()
    {
        var catalogue = SchemaCatalogue.FromDirectory();
        var cases = new (string Sample, string Field, object Value)[]
        {
            ("rent-machine", "CorrelationId", "not-a-uuid"), ("rent-machine", "Order", "not-a-uuid"), ("rent-machine", "TenantId", "  "),
            ("rent-machine", "Provider", "Some Provider"), ("rent-machine", "Provider", "fake\n"), ("rent-machine", "MachineType", "a type"),
            ("rent-machine", "DiskBytes", 0), ("rent-machine", "StartupScript", ""),
            ("release-machine", "CorrelationId", "not-a-uuid"), ("release-machine", "Reason", "because"),
            ("reconcile-machines", "CorrelationId", "not-a-uuid"),
        };
        Assert.Multiple(() =>
        {
            foreach (var (sample, field, value) in cases)
            {
                var request = Helpers.BuildCloudRequest($"./PayloadSamples/{sample}.json", new Dictionary<string, dynamic?> { [field] = value }, DateTime.UnixEpoch);
                var refusal = catalogue.Validate($"{sample}/1.0", request.Data.ToString()!);
                Assert.That(refusal, Does.Contain(field), $"{sample}.{field} = '{value}'");
            }
        });
    }

    [Test]
    public void A_message_without_a_schema_or_a_source_is_refused_by_name()
    {
        var sut = new Worker(new InMemoryDomainRepository(), new WorkerOptions(), NullLogger.Instance, SchemaCatalogue.FromDirectory());
        var noSchema = Helpers.BuildCloudRequest("./PayloadSamples/release-machine.json");
        noSchema.DataSchema = null!;
        Assert.That(Assert.Throws<ArgumentException>(() => sut.Process(noSchema))!.Message, Does.Contain("DataSchema"));
        var noSource = Helpers.BuildCloudRequest("./PayloadSamples/release-machine.json");
        noSource.Source = null!;
        Assert.That(Assert.Throws<ArgumentException>(() => sut.Process(noSource))!.Message, Does.Contain("Source"));
    }

    [Test]
    public void A_schema_the_catalogue_does_not_hold_is_the_mappers_refusal_not_the_catalogues()
    {
        var catalogue = SchemaCatalogue.FromDirectory();
        Assert.That(catalogue.Validate("run-job/1.0", JsonSerializer.Serialize(new { Image = "x" })), Is.Null, "an unknown schema validates nothing");
        var sut = new Worker(new InMemoryDomainRepository(), new WorkerOptions(), NullLogger.Instance, catalogue);
        var markets = Helpers.BuildCloudRequest("./PayloadSamples/release-machine.json");
        markets.DataSchema = new Uri("run-job/1.0", UriKind.RelativeOrAbsolute);
        Assert.That(Assert.Throws<Exception>(() => sut.Process(markets))!.Message, Does.Contain("can't find a mapper"), "an order's command is the market's");
    }
}
