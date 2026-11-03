using System.Net;
using System.Text;
using System.Text.Json;
using Domain.Services;
using Host;
using Microsoft.Extensions.Logging;
using NUnit.Framework;

namespace Tests;

/// <summary>The adapter on a fake wire that holds what Verda would: what it asks for, and how Verda's answers read in Windlet's words.</summary>
[TestFixture]
public class VerdaProvisionerTests
{
    private const string Prefix = "windlet-test-m-";
    private const string Id = "7c1d2e3f-4a5b-4c6d-8e7f-9a0b1c2d3e4f";
    private const string Name = Prefix + Id;
    private const string Script = "#!/bin/sh\necho the-one-time-enrolment";
    private const string ClientSecret = "the-client-secret";
    private static readonly Offer Fin1 = new("1A100.22V", "FIN-01", "A100", 1, 80L << 30, 120L << 30, 50L << 30, long.MaxValue, 2m, "EUR", true);

    private sealed class Wire : HttpMessageHandler
    {
        public List<(string Method, string Path, string Body)> Asked { get; } = [];
        public List<Dictionary<string, object?>> Instances { get; } = [];
        public List<Dictionary<string, object?>> Volumes { get; } = [];
        public List<Dictionary<string, object?>> Scripts { get; } = [];
        public int Tokens { get; private set; }
        public int ExpiresIn { get; set; } = 3600;
        public bool RefuseToken { get; set; }
        public (HttpStatusCode Status, string Body)? CreateAnswers { get; set; }
        public (HttpStatusCode Status, string Body)? InstanceDeleteAnswers { get; set; }
        public Exception? CreateThrows { get; set; }
        public int UnauthorizedOnce { get; set; }
        /// <summary>How many lists of the volumes a deleted machine's disk still shows on before it goes.</summary>
        public int VolumeLingers { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(token);
            var path = request.RequestUri!.AbsolutePath.Replace("/v1", string.Empty);
            Asked.Add((request.Method.Method, request.RequestUri.PathAndQuery.Replace("/v1", string.Empty), body));
            if (path == "/oauth2/token")
            {
                Tokens++;
                return RefuseToken ? Answer(HttpStatusCode.Unauthorized, """{"code":"unauthorized_request","message":"no"}""")
                    : Answer(HttpStatusCode.OK, $$"""{"access_token":"t{{Tokens}}","expires_in":{{ExpiresIn}},"refresh_token":"r","scope":"cloud","token_type":"Bearer"}""");
            }
            if (UnauthorizedOnce > 0)
            {
                UnauthorizedOnce--;
                return Answer(HttpStatusCode.Unauthorized, """{"code":"unauthorized_request","message":"expired"}""");
            }
            return (request.Method.Method, path) switch
            {
                ("GET", "/instance-types") => Answer(HttpStatusCode.OK, TypesJson),
                ("GET", "/instance-availability") => Answer(HttpStatusCode.OK, """[{"location_code":"FIN-01","availabilities":["1A100.22V"]},{"location_code":"FIN-03","availabilities":[]}]"""),
                ("GET", "/instances") => Json(Instances),
                ("POST", "/instances") => Create(body),
                ("PUT", "/instances") => DeleteInstance(body),
                ("GET", "/volumes") => ListVolumes(),
                ("PUT", "/volumes") => DeleteVolume(body),
                ("GET", "/scripts") => Json(Scripts),
                ("POST", "/scripts") => MakeScript(body),
                ("DELETE", _) when path.StartsWith("/scripts/") => DeleteScript(path["/scripts/".Length..]),
                ("GET", _) when path.StartsWith("/instances/") => ReadInstance(path["/instances/".Length..]),
                _ => Answer(HttpStatusCode.NotImplemented, "{}")
            };
        }

        private HttpResponseMessage Create(string body)
        {
            if (CreateThrows is not null) throw CreateThrows;
            if (CreateAnswers is { } answer) return Answer(answer.Status, answer.Body);
            using var doc = JsonDocument.Parse(body);
            var name = doc.RootElement.GetProperty("hostname").GetString()!;
            var id = $"instance-{Instances.Count + 1}";
            var volume = $"volume-{Instances.Count + 1}";
            Instances.Add(new() { ["id"] = id, ["hostname"] = name, ["status"] = "ordered", ["location"] = doc.RootElement.GetProperty("location_code").GetString(), ["os_volume_id"] = volume, ["created_at"] = "2026-11-03T20:00:00.000Z" });
            Volumes.Add(new() { ["id"] = volume, ["name"] = doc.RootElement.GetProperty("os_volume").GetProperty("name").GetString(), ["status"] = "attached", ["instance_id"] = id, ["created_at"] = "2026-11-03T20:00:00.000Z" });
            return Answer(HttpStatusCode.Accepted, id);
        }

        private HttpResponseMessage DeleteInstance(string body)
        {
            if (InstanceDeleteAnswers is { } answer) return Answer(answer.Status, answer.Body);
            using var doc = JsonDocument.Parse(body);
            var id = doc.RootElement.GetProperty("id").GetString();
            Instances.RemoveAll(i => (string?)i["id"] == id);
            foreach (var volume in doc.RootElement.GetProperty("volume_ids").EnumerateArray().Select(v => v.GetString()))
            {
                if (VolumeLingers == 0) Volumes.RemoveAll(v => (string?)v["id"] == volume);
            }
            return Answer(HttpStatusCode.Accepted, $$"""[{"instanceId":"{{id}}","action":"delete","status":"success"}]""");
        }

        private HttpResponseMessage ListVolumes()
        {
            if (VolumeLingers > 0 && --VolumeLingers == 0) Volumes.RemoveAll(v => v["instance_id"] is not null);
            return Json(Volumes);
        }

        private HttpResponseMessage DeleteVolume(string body)
        {
            using var doc = JsonDocument.Parse(body);
            var id = doc.RootElement.GetProperty("id").GetString();
            Volumes.RemoveAll(v => (string?)v["id"] == id);
            return Answer(HttpStatusCode.Accepted, "");
        }

        private HttpResponseMessage MakeScript(string body)
        {
            using var doc = JsonDocument.Parse(body);
            var id = $"script-{Scripts.Count + 1}";
            Scripts.Add(new() { ["id"] = id, ["name"] = doc.RootElement.GetProperty("name").GetString(), ["script"] = doc.RootElement.GetProperty("script").GetString(), ["created_at"] = "2026-11-03T20:00:00.000Z" });
            return Answer(HttpStatusCode.Created, id);
        }

        private HttpResponseMessage DeleteScript(string id)
        {
            Scripts.RemoveAll(s => (string?)s["id"] == id);
            return Answer(HttpStatusCode.OK, "");
        }

        private HttpResponseMessage ReadInstance(string id) =>
            Instances.FirstOrDefault(i => (string?)i["id"] == id) is { } instance ? Answer(HttpStatusCode.OK, JsonSerializer.Serialize(instance)) : Answer(HttpStatusCode.NotFound, """{"code":"not_found","message":"no"}""");

        private static HttpResponseMessage Json(object rows) => Answer(HttpStatusCode.OK, JsonSerializer.Serialize(rows));
        private static HttpResponseMessage Answer(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        private const string TypesJson = """
            [{"instance_type":"1A100.22V","model":"A100","gpu":{"number_of_gpus":1},"gpu_memory":{"size_in_gigabytes":80},"memory":{"size_in_gigabytes":120},"price_per_hour":"2.0320","currency":"eur","supported_os":["ubuntu-22.04","24.04.cuda13.0.docker"]},
             {"instance_type":"1OLD.4V","model":"Old","gpu":{"number_of_gpus":1},"gpu_memory":{"size_in_gigabytes":8},"memory":{"size_in_gigabytes":8},"price_per_hour":"0.1000","currency":"eur","supported_os":["ubuntu-20.04"]},
             {"instance_type":"CPU.4V.16G","model":"CPU","gpu":{"number_of_gpus":0},"gpu_memory":{"size_in_gigabytes":0},"memory":{"size_in_gigabytes":16},"price_per_hour":"0.0300","currency":"eur","supported_os":["24.04.cuda13.0.docker"]}]
            """;
    }

    private sealed class Lines : ILogger<VerdaProvisioner>
    {
        public List<string> Written { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Written.Add(formatter(state, exception));
    }

    private Wire _wire = null!;
    private Lines _log = null!;
    private VerdaProvisioner _verda = null!;

    [SetUp]
    public void Setup()
    {
        _wire = new Wire();
        _log = new Lines();
        _verda = new VerdaProvisioner(new HttpClient(_wire), new VerdaOptions("https://verda.test/v1", "the-client-id", ClientSecret, ["24.04.cuda13.0.docker"], null, Prefix), _log, TimeSpan.Zero);
    }

    [TearDown]
    public void TearDown() => _wire.Dispose();

    private (string Method, string Path, string Body) Created => _wire.Asked.Single(a => a is { Method: "POST", Path: "/instances" });

    [Test]
    public void Only_a_card_a_node_can_run_on_is_offered_at_each_location_said_available_where_it_is()
    {
        var offers = _verda.Offers();

        Assert.That(offers.Select(o => (o.Type, o.Location, o.Available)), Is.EqualTo(new[] { ("1A100.22V", "FIN-01", true), ("1A100.22V", "FIN-03", false) }));
        var offer = offers[0];
        Assert.That((offer.GpuModel, offer.GpuCount, offer.GpuMemoryBytes, offer.HostMemoryBytes, offer.PricePerHour, offer.Currency), Is.EqualTo(("A100", 1, 80L << 30, 120L << 30, 2.032m, "EUR")));
        Assert.That(_wire.Asked.Any(a => a.Path.Contains("is_spot=false")), "availability is on-demand's");
    }

    [Test]
    public void A_rent_asks_on_demand_under_the_machines_name_with_its_disk_rounded_up_and_its_script_by_id()
    {
        var answer = _verda.Rent(Fin1, Name, Script, (100L << 30) + 1);

        Assert.That((answer.ProviderMachineId, answer.Location, answer.Refusal), Is.EqualTo(("instance-1", "FIN-01", (string?)null)));
        using var sent = JsonDocument.Parse(Created.Body);
        var root = sent.RootElement;
        Assert.That(root.GetProperty("hostname").GetString(), Is.EqualTo(Name));
        Assert.That(root.GetProperty("instance_type").GetString(), Is.EqualTo("1A100.22V"));
        Assert.That(root.GetProperty("image").GetString(), Is.EqualTo("24.04.cuda13.0.docker"));
        Assert.That(root.GetProperty("location_code").GetString(), Is.EqualTo("FIN-01"));
        Assert.That(root.GetProperty("is_spot").GetBoolean(), Is.False);
        Assert.That(root.GetProperty("os_volume").GetProperty("name").GetString(), Is.EqualTo(Name + "-os"));
        Assert.That(root.GetProperty("os_volume").GetProperty("size").GetInt64(), Is.EqualTo(101));
        Assert.That(root.GetProperty("startup_script_id").GetString(), Is.EqualTo("script-1"));
        Assert.That(Created.Body, Does.Not.Contain("the-one-time-enrolment"));
    }

    [Test]
    public void A_machine_already_under_the_name_is_adopted_where_it_is_and_nothing_is_made()
    {
        _verda.Rent(Fin1, Name, Script, 100L << 30);

        var again = _verda.Rent(Fin1 with { Location = "FIN-03" }, Name, Script, 100L << 30);

        Assert.That((again.ProviderMachineId, again.Location), Is.EqualTo(("instance-1", "FIN-01")));
        Assert.That(_wire.Asked.Count(a => a is { Method: "POST", Path: "/instances" }), Is.EqualTo(1));
        Assert.That(_wire.Scripts, Has.Count.EqualTo(1));
    }

    [Test]
    public void A_machine_being_deleted_under_the_name_is_not_adopted()
    {
        _verda.Rent(Fin1, Name, Script, 100L << 30);
        _wire.Instances[0]["status"] = "deleting";

        var again = _verda.Rent(Fin1, Name, Script, 100L << 30);

        Assert.That(again.ProviderMachineId, Is.EqualTo("instance-2"));
    }

    [TestCase("No capacity available")]
    [TestCase("Not enough resources to deploy a 1 GPU instance type 1V100.4V in FIN-01")]
    public void No_capacity_is_refused_as_that_and_the_script_goes(string words)
    {
        _wire.CreateAnswers = (HttpStatusCode.ServiceUnavailable, $$"""{"code":"service_unavailable","message":"{{words}}"}""");

        var answer = _verda.Rent(Fin1, Name, Script, 100L << 30);

        Assert.That(answer.Refusal, Is.EqualTo(RentRefusals.NoCapacity));
        Assert.That(_wire.Scripts, Is.Empty);
    }

    [TestCase(HttpStatusCode.BadRequest, "invalid_request", "bad volume size")]
    [TestCase(HttpStatusCode.PaymentRequired, "insufficient_funds", "top up")]
    public void A_refusal_for_good_is_in_windlets_word_and_the_providers_stay_in_the_log(HttpStatusCode status, string code, string words)
    {
        _wire.CreateAnswers = (status, $$"""{"code":"{{code}}","message":"{{words}}"}""");

        var answer = _verda.Rent(Fin1, Name, Script, 100L << 30);

        Assert.That(answer.Refusal, Is.EqualTo(RentRefusals.Refused));
        Assert.That(_log.Written, Has.Some.Contain(words));
        Assert.That(_wire.Scripts, Is.Empty);
    }

    [TestCase(HttpStatusCode.InternalServerError, "server_error", "boom")]
    [TestCase(HttpStatusCode.ServiceUnavailable, "service_unavailable", "maintenance")]
    [TestCase(HttpStatusCode.TooManyRequests, "", "slow down")]
    [TestCase(HttpStatusCode.Forbidden, "forbidden_action", "no")]
    public void What_decided_nothing_throws_undecided_and_keeps_the_script_for_the_retry(HttpStatusCode status, string code, string words)
    {
        _wire.CreateAnswers = (status, $$"""{"code":"{{code}}","message":"{{words}}"}""");

        Assert.Throws<ProviderUndecidedException>(() => _verda.Rent(Fin1, Name, Script, 100L << 30));

        Assert.That(_wire.Scripts, Has.Count.EqualTo(1));
    }

    [Test]
    public void A_create_that_times_out_is_undecided_and_its_retry_adopts_what_it_made()
    {
        _wire.CreateThrows = new TaskCanceledException("a timeout");
        Assert.Throws<ProviderUndecidedException>(() => _verda.Rent(Fin1, Name, Script, 100L << 30));
        Assert.That(_wire.Scripts, Has.Count.EqualTo(1));

        // Verda made it after all.
        _wire.CreateThrows = null;
        _wire.Instances.Add(new() { ["id"] = "late", ["hostname"] = Name, ["status"] = "ordered", ["location"] = "FIN-01", ["os_volume_id"] = "v", ["created_at"] = "2026-11-03T20:00:00.000Z" });

        Assert.That(_verda.Rent(Fin1, Name, Script, 100L << 30).ProviderMachineId, Is.EqualTo("late"));
        Assert.That(_wire.Asked.Count(a => a is { Method: "POST", Path: "/scripts" }), Is.EqualTo(1));
    }

    [Test]
    public void A_retry_after_a_create_that_made_nothing_uses_the_same_script()
    {
        _wire.CreateThrows = new HttpRequestException("reset");
        Assert.Throws<ProviderUndecidedException>(() => _verda.Rent(Fin1, Name, Script, 100L << 30));
        _wire.CreateThrows = null;

        _verda.Rent(Fin1, Name, Script, 100L << 30);

        Assert.That(_wire.Scripts, Has.Count.EqualTo(1));
    }

    [Test]
    public void An_id_that_cannot_be_read_is_undecided()
    {
        _wire.CreateAnswers = (HttpStatusCode.Accepted, "");

        Assert.Throws<ProviderUndecidedException>(() => _verda.Rent(Fin1, Name, Script, 100L << 30));
    }

    [Test]
    public void A_type_no_image_of_ours_fits_is_refused_and_nothing_is_made()
    {
        var answer = _verda.Rent(Fin1 with { Type = "1OLD.4V" }, Name, Script, 100L << 30);

        Assert.That(answer.Refusal, Is.EqualTo(RentRefusals.Refused));
        Assert.That(_wire.Asked.Any(a => a is { Method: "POST" } && a.Path != "/oauth2/token"), Is.False);
    }

    [TestCase("ordered", MachineState.Renting)]
    [TestCase("new", MachineState.Renting)]
    [TestCase("validating", MachineState.Renting)]
    [TestCase("provisioning", MachineState.Booting)]
    [TestCase("offline", MachineState.Booting)]
    [TestCase("unknown", MachineState.Booting)]
    [TestCase("running", MachineState.Up)]
    [TestCase("error", MachineState.Failed)]
    [TestCase("no_capacity", MachineState.Failed)]
    [TestCase("installation_failed", MachineState.Failed)]
    [TestCase("deleting", MachineState.Gone)]
    [TestCase("discontinued", MachineState.Gone)]
    [TestCase("notfound", MachineState.Gone)]
    public void A_status_reads_in_windlets_words(string status, MachineState state)
    {
        _verda.Rent(Fin1, Name, Script, 100L << 30);
        _wire.Instances[0]["status"] = status;

        Assert.That(_verda.Read(new ProviderMachine("instance-1", Name, DateTime.UtcNow)), Is.EqualTo(state));
    }

    [Test]
    public void A_machine_verda_does_not_know_reads_gone()
    {
        Assert.That(_verda.Read(new ProviderMachine("nothing", Name, DateTime.UtcNow)), Is.EqualTo(MachineState.Gone));
    }

    [Test]
    public void A_release_takes_the_machine_its_disk_by_id_and_its_script()
    {
        _verda.Rent(Fin1, Name, Script, 100L << 30);

        var left = _verda.Release(new ProviderMachine("instance-1", Name, DateTime.UtcNow));

        Assert.That(left, Is.Empty);
        Assert.That((_wire.Instances.Count, _wire.Volumes.Count, _wire.Scripts.Count), Is.EqualTo((0, 0, 0)));
        using var sent = JsonDocument.Parse(_wire.Asked.Single(a => a is { Method: "PUT", Path: "/instances" }).Body);
        Assert.That(sent.RootElement.GetProperty("action").GetString(), Is.EqualTo("delete"));
        Assert.That(sent.RootElement.GetProperty("volume_ids")[0].GetString(), Is.EqualTo("volume-1"));
        Assert.That(sent.RootElement.GetProperty("delete_permanently").GetBoolean(), Is.True);
    }

    [Test]
    public void A_release_of_what_is_already_gone_answers_nothing_left()
    {
        Assert.That(_verda.Release(new ProviderMachine("instance-1", Name, DateTime.UtcNow)), Is.Empty);
        Assert.That(_wire.Asked.Any(a => a.Method is "PUT" or "DELETE"), Is.False);
    }

    [Test]
    public void A_disk_that_takes_a_moment_to_go_with_its_machine_is_waited_for()
    {
        _verda.Rent(Fin1, Name, Script, 100L << 30);
        _wire.VolumeLingers = 3;

        Assert.That(_verda.Release(new ProviderMachine("instance-1", Name, DateTime.UtcNow)), Is.Empty);
    }

    [Test]
    public void A_disk_that_does_not_go_is_named_and_the_script_still_goes()
    {
        _verda.Rent(Fin1, Name, Script, 100L << 30);
        _wire.VolumeLingers = 1000;

        var left = _verda.Release(new ProviderMachine("instance-1", Name, DateTime.UtcNow));

        Assert.That(left.Single(), Does.Contain("disk").And.Contain(Name));
        Assert.That(_wire.Scripts, Is.Empty);
    }

    [TestCase(HttpStatusCode.InternalServerError, "{}")]
    [TestCase((HttpStatusCode)207, """[{"instanceId":"instance-1","action":"delete","status":"error","error":"still starting","statusCode":400}]""")]
    public void A_machine_that_would_not_go_is_named_and_the_rest_still_tried(HttpStatusCode status, string body)
    {
        _verda.Rent(Fin1, Name, Script, 100L << 30);
        _wire.InstanceDeleteAnswers = (status, body);

        var left = _verda.Release(new ProviderMachine("instance-1", Name, DateTime.UtcNow));

        Assert.That(left, Has.Some.Contain("machine " + Name));
        Assert.That(_wire.Asked.Count(a => a is { Method: "PUT", Path: "/instances" }), Is.EqualTo(3), "retried");
        Assert.That(_wire.Scripts, Is.Empty);
    }

    [Test]
    public void Another_machine_under_the_name_keeps_the_disk_and_script_that_are_its_own()
    {
        _verda.Rent(Fin1, Name, Script, 100L << 30);
        _wire.Instances.Add(new() { ["id"] = "made-again", ["hostname"] = Name, ["status"] = "running", ["location"] = "FIN-01", ["os_volume_id"] = "other", ["created_at"] = "2026-11-03T20:00:00.000Z" });
        _wire.Volumes.Add(new() { ["id"] = "other", ["name"] = Name + "-os", ["status"] = "attached", ["instance_id"] = "made-again", ["created_at"] = "2026-11-03T20:00:00.000Z" });

        var left = _verda.Release(new ProviderMachine("made-again", Name, DateTime.UtcNow));

        Assert.That(left, Is.Empty);
        Assert.That(_wire.Instances.Select(i => i["id"]), Is.EqualTo(new[] { "instance-1" }));
        Assert.That(_wire.Volumes.Select(v => v["id"]), Is.EqualTo(new[] { "volume-1" }));
        Assert.That(_wire.Scripts, Has.Count.EqualTo(1));
    }

    [Test]
    public void What_a_rent_left_with_no_machine_is_listed_with_no_id_and_a_release_takes_it()
    {
        _wire.Volumes.Add(new() { ["id"] = "v1", ["name"] = Name + "-os", ["status"] = "detached", ["instance_id"] = null, ["created_at"] = "2026-11-03T20:00:00.000Z" });
        _wire.Scripts.Add(new() { ["id"] = "s1", ["name"] = Name + "-script", ["script"] = Script, ["created_at"] = "2026-11-03T20:05:00.000Z" });

        var listed = _verda.Machines().Single();

        Assert.That((listed.Id, listed.Name), Is.EqualTo((string.Empty, Name)));
        Assert.That(listed.CreatedAt, Is.EqualTo(new DateTime(2026, 11, 3, 20, 5, 0, DateTimeKind.Utc)), "the newest of it, so the grace counts from the last it did");
        Assert.That(_verda.Release(listed), Is.Empty);
        Assert.That((_wire.Volumes.Count, _wire.Scripts.Count), Is.EqualTo((0, 0)));
        Assert.That(_log.Written, Has.None.Contain("did not go"), "a disk asked to go and gone is no failure");
        using var sent = JsonDocument.Parse(_wire.Asked.Single(a => a is { Method: "PUT", Path: "/volumes" }).Body);
        Assert.That(sent.RootElement.GetProperty("is_permanent").GetBoolean(), Is.True);
    }

    [Test]
    public void A_lone_volume_still_ordered_is_named_as_left_not_asked_to_go()
    {
        _wire.Volumes.Add(new() { ["id"] = "v1", ["name"] = Name + "-os", ["status"] = "ordered", ["instance_id"] = null, ["created_at"] = "2026-11-03T20:00:00.000Z" });

        var left = _verda.Release(new ProviderMachine(string.Empty, Name, DateTime.UtcNow));

        Assert.That(left.Single(), Does.Contain("disk"));
        Assert.That(_wire.Asked.Any(a => a is { Method: "PUT", Path: "/volumes" }), Is.False);
    }

    [Test]
    public void Machines_lists_only_this_environments_names_and_a_machines_own_disk_and_script_are_not_listed_again()
    {
        _verda.Rent(Fin1, Name, Script, 100L << 30);
        _wire.Instances.Add(new() { ["id"] = "by-hand", ["hostname"] = "verda-a6000-1", ["status"] = "running", ["location"] = "FIN-01", ["os_volume_id"] = "x", ["created_at"] = "2026-11-03T20:00:00.000Z" });
        _wire.Instances.Add(new() { ["id"] = "going", ["hostname"] = Prefix + "aaaaaaaa-0000-4000-8000-000000000001", ["status"] = "deleting", ["location"] = "FIN-01", ["os_volume_id"] = "y", ["created_at"] = "2026-11-03T20:00:00.000Z" });
        _wire.Volumes.Add(new() { ["id"] = "x", ["name"] = "verda-a6000-1-os", ["status"] = "attached", ["instance_id"] = "by-hand", ["created_at"] = "2026-11-03T20:00:00.000Z" });
        _wire.Volumes.Add(new() { ["id"] = "z", ["name"] = Prefix + "aaaaaaaa-0000-4000-8000-000000000002-os", ["status"] = "deleted", ["instance_id"] = null, ["created_at"] = "2026-11-03T20:00:00.000Z" });

        var listed = _verda.Machines();

        Assert.That(listed.Select(m => (m.Id, m.Name)), Is.EqualTo(new[] { ("instance-1", Name), ("going", Prefix + "aaaaaaaa-0000-4000-8000-000000000001") }));
        Assert.That(listed[0].CreatedAt, Is.EqualTo(new DateTime(2026, 11, 3, 20, 0, 0, DateTimeKind.Utc)));
    }

    [TestCase("deleting")]
    [TestCase("discontinued")]
    public void A_machine_on_its_way_out_is_listed_for_a_reconcile_to_read_gone_and_a_release_asks_nothing_of_it(string status)
    {
        _verda.Rent(Fin1, Name, Script, 100L << 30);
        _wire.Instances[0]["status"] = status;
        var listed = _verda.Machines().Single();

        Assert.That(listed.Id, Is.EqualTo("instance-1"));
        Assert.That(_verda.Read(listed), Is.EqualTo(MachineState.Gone));
        _wire.VolumeLingers = 3;
        Assert.That(_verda.Release(listed), Is.Empty);
        Assert.That(_wire.Asked.Any(a => a is { Method: "PUT", Path: "/instances" }), Is.False);
        Assert.That(_wire.Scripts, Is.Empty);
        Assert.That(_log.Written, Has.None.Contain("did not go"), "its disk is still going with it, which is no failure");
    }

    [Test]
    public void A_token_lasts_until_it_is_near_its_end()
    {
        _verda.Machines();
        _verda.Machines();
        Assert.That(_wire.Tokens, Is.EqualTo(1));

        _wire.ExpiresIn = 30;
        var short_lived = new VerdaProvisioner(new HttpClient(_wire), new VerdaOptions("https://verda.test/v1", "id", "s", [], null, Prefix), _log, TimeSpan.Zero);
        short_lived.Machines();
        var before = _wire.Tokens;
        short_lived.Machines();
        Assert.That(_wire.Tokens, Is.GreaterThan(before));
    }

    [Test]
    public void A_token_refused_on_a_call_is_made_again_once()
    {
        _verda.Machines();
        var before = _wire.Tokens;
        _wire.UnauthorizedOnce = 1;

        Assert.That(_verda.Machines(), Is.Empty);
        Assert.That(_wire.Tokens, Is.EqualTo(before + 1));
    }

    [Test]
    public void A_credential_refused_is_undecided_and_never_named()
    {
        _wire.RefuseToken = true;

        var fault = Assert.Throws<ProviderUndecidedException>(() => _verda.Machines())!;

        Assert.That(fault.Message, Does.Not.Contain(ClientSecret));
    }

    [Test]
    public void An_answer_that_cannot_be_read_is_undecided()
    {
        var verda = new VerdaProvisioner(new HttpClient(new Garbled()), new VerdaOptions("https://verda.test/v1", "id", "s", [], null, Prefix), _log, TimeSpan.Zero);

        Assert.Throws<ProviderUndecidedException>(() => verda.Machines());
    }

    private sealed class Garbled : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("token") ? """{"access_token":"t","expires_in":600}""" : "<html>") });
    }

    [Test]
    public void The_script_and_the_secret_reach_no_log_and_the_script_goes_to_the_script_call_alone()
    {
        _wire.CreateAnswers = (HttpStatusCode.BadRequest, """{"code":"invalid_request","message":"no"}""");
        _verda.Rent(Fin1, Name, Script, 100L << 30);
        _wire.CreateAnswers = null;
        _verda.Rent(Fin1, Name, Script, 100L << 30);
        _verda.Machines();
        _verda.Release(new ProviderMachine("instance-1", Name, DateTime.UtcNow));

        Assert.That(string.Join('\n', _log.Written), Does.Not.Contain("the-one-time-enrolment").And.Not.Contain(ClientSecret));
        Assert.That(_wire.Asked.Where(a => a.Body.Contains("the-one-time-enrolment")).Select(a => a.Path).Distinct(), Is.EqualTo(new[] { "/scripts" }));
    }
}
