using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Domain.Services;
using Microsoft.Extensions.Logging;

namespace Host;

/// <param name="BaseUrl">https://api.verda.com/v1.</param>
/// <param name="ClientId">The Cloud API credentials of the Verda project the fleet's machines belong to: a project is reached through its own.</param>
/// <param name="ClientSecret">Never in a log, an event or a read.</param>
/// <param name="Images">The OS images a node runs on (Docker and the NVIDIA toolkit already there), in order: a type takes the first it supports, and one that supports none is not offered.</param>
/// <param name="SshKeyId">The key a person can reach a stuck machine with. Empty: the machine takes no key.</param>
/// <param name="NamePrefix">What every machine of this environment's name starts with: <see cref="IProvisioner.Machines"/> lists nothing else.</param>
public sealed record VerdaOptions(string BaseUrl, string? ClientId, string? ClientSecret, IReadOnlyList<string> Images, string? SshKeyId, string NamePrefix)
{
    public bool IsComplete => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}

/// <summary>
/// Verda's virtual machines behind the seam, on demand and never spot. A machine's name is its hostname, its OS volume is
/// "name-os" and its startup script "name-script", so all of it is found again by the name alone when a call timed out after Verda
/// acted: a release takes the three, and what a rent left with no machine is listed for a reconcile to take. A provider's own
/// words stay in this file's log. The only file of this component that names the provider.
/// </summary>
public sealed class VerdaProvisioner(HttpClient http, VerdaOptions options, ILogger<VerdaProvisioner> logger, TimeSpan? pause = null) : IProvisioner
{
    public const string ProviderName = "verda";

    /// <summary>The node's own disk floor: Verda's API states no range, and a size it will not take is answered as refused.</summary>
    private const long MinDiskBytes = 50L << 30;
    private const int Tries = 3;
    /// <summary>How many looks a deleted machine's OS volume gets to go with it, before it is named as left and the command comes again.</summary>
    private const int Looks = 6;

    private readonly TimeSpan _pause = pause ?? TimeSpan.FromSeconds(5);
    private string? _token;
    private DateTime _tokenUntil;

    public IReadOnlyList<Offer> Offers()
    {
        var types = Types().Where(t => t.Gpu?.Count > 0 && ImageOf(t) is not null).ToList();
        var offers = new List<Offer>();
        foreach (var location in Read<List<VerdaAvailability>>("/instance-availability?is_spot=false"))
        foreach (var type in types)
        {
            offers.Add(new Offer(type.Type, location.Code, type.Model ?? string.Empty, type.Gpu!.Count, Bytes(type.GpuMemory), Bytes(type.Memory),
                MinDiskBytes, long.MaxValue, Price(type), (type.Currency ?? string.Empty).ToUpperInvariant(), location.Types.Contains(type.Type)));
        }
        return offers;
    }

    public RentAnswer Rent(Offer offer, string machineName, string startupScript, long diskBytes)
    {
        if (Instances().FirstOrDefault(i => i.Hostname == machineName && IsThere(i)) is { } made)
            return RentAnswer.Rented(made.Id, made.Location ?? offer.Location);

        if (Types().FirstOrDefault(t => t.Type == offer.Type) is not { } type || ImageOf(type) is not { } image)
        {
            logger.LogWarning("Verda: no image of ours fits {Type}, so {Name} is refused", offer.Type, machineName);
            return RentAnswer.Refused(RentRefusals.Refused);
        }
        var script = ScriptOf(machineName)?.Id ?? MakeScript(machineName, startupScript);
        var reply = Call(HttpMethod.Post, "/instances", new Dictionary<string, object?>
        {
            ["instance_type"] = offer.Type,
            ["image"] = image,
            ["hostname"] = machineName,
            ["description"] = "Windlet fleet",
            ["location_code"] = offer.Location,
            ["startup_script_id"] = script,
            ["ssh_key_ids"] = string.IsNullOrWhiteSpace(options.SshKeyId) ? Array.Empty<string>() : new[] { options.SshKeyId },
            ["os_volume"] = new { name = VolumeOf(machineName), size = GiB(diskBytes) },
            ["is_spot"] = false
        });
        if (reply.Ok) return RentAnswer.Rented(IdIn(reply), offer.Location);

        var refusal = RefusalIn(reply, machineName, offer);
        // Refused, no machine will run this script: a timed-out create keeps it, for the retry and the machine that may yet come up.
        DeleteScript(machineName, []);
        return RentAnswer.Refused(refusal);
    }

    public MachineState Read(ProviderMachine machine)
    {
        var reply = Call(HttpMethod.Get, $"/instances/{machine.Id}");
        if (reply.Status == HttpStatusCode.NotFound) return MachineState.Gone;
        if (!reply.Ok) throw Undecided($"reading machine {machine.Name}", reply);
        var status = Parsed<VerdaInstance>(reply, $"reading machine {machine.Name}").Status;
        logger.LogInformation("Verda: machine {Name} reads {Status}", machine.Name, status);
        return status switch
        {
            "ordered" or "new" or "validating" => MachineState.Renting,
            "running" => MachineState.Up,
            "error" or "no_capacity" or "installation_failed" => MachineState.Failed,
            "deleting" or "discontinued" or "notfound" => MachineState.Gone,
            // provisioning, and offline or unknown, which a reboot may read as: a machine is never taken for failed on a word that may pass.
            _ => MachineState.Booting
        };
    }

    public IReadOnlyList<string> Release(ProviderMachine machine)
    {
        var left = new List<string>();
        var under = Instances().Where(i => i.Hostname == machine.Name).ToList();
        var target = under.FirstOrDefault(i => i.Id == machine.Id);
        // Already on its way out, a machine is asked for nothing, and its disk is waited for all the same.
        var going = target is not null && (!IsThere(target) || Step($"machine {machine.Name}", left, () => DeleteInstance(target)));
        // Another machine under the name, one the store holds: the disk and the script are its own, and go with it.
        if (under.Any(i => i.Id != machine.Id && IsThere(i))) return left;
        // Asked to go, a loose disk gets one look more to show it has; one going with its machine gets a few.
        Step($"the disk of machine {machine.Name}", left, () => DeleteVolume(machine.Name, going ? Looks : 2));
        DeleteScript(machine.Name, left);
        return left;
    }

    public IReadOnlyList<ProviderMachine> Machines()
    {
        // One on its way out is listed too: a reconcile reads it gone, and that is how a stream still holding it comes to its release.
        var instances = Instances().Where(i => i.Hostname.StartsWith(options.NamePrefix, StringComparison.Ordinal)).ToList();
        var machines = instances.Select(i => new ProviderMachine(i.Id, i.Hostname, TimeOf(i.CreatedAt))).ToList();
        var named = instances.Select(i => i.Hostname).ToHashSet();
        var loose = Volumes().Where(IsThere).Select(v => (Name: Without(v.Name, VolumeSuffix), v.CreatedAt))
            .Concat(Scripts().Select(s => (Name: Without(s.Name, ScriptSuffix), s.CreatedAt)))
            .Where(r => r.Name?.StartsWith(options.NamePrefix, StringComparison.Ordinal) == true && !named.Contains(r.Name))
            .GroupBy(r => r.Name!)
            .Select(g => new ProviderMachine(string.Empty, g.Key, g.Max(r => TimeOf(r.CreatedAt))));
        return [.. machines, .. loose];
    }

    private const string VolumeSuffix = "-os";
    private const string ScriptSuffix = "-script";
    private static string VolumeOf(string machineName) => machineName + VolumeSuffix;
    private static string ScriptNameOf(string machineName) => machineName + ScriptSuffix;
    private static string? Without(string name, string suffix) => name.EndsWith(suffix, StringComparison.Ordinal) ? name[..^suffix.Length] : null;
    private static bool IsThere(VerdaInstance instance) => instance.Status is not ("deleting" or "discontinued" or "notfound");
    private static bool IsThere(VerdaVolume volume) => volume.Status is not ("deleted" or "deleting" or "canceled" or "canceling");
    private static long Bytes(VerdaSize? size) => (long)(size?.GigaBytes ?? 0) << 30;
    private static long GiB(long bytes) => (bytes + (1L << 30) - 1) >> 30;
    private static DateTime TimeOf(string? time) =>
        DateTime.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) ? at : DateTime.MinValue;

    private string? ImageOf(VerdaType type) => options.Images.FirstOrDefault(i => type.Images.Contains(i));

    private decimal Price(VerdaType type) =>
        decimal.TryParse(type.PricePerHour, NumberStyles.Number, CultureInfo.InvariantCulture, out var price)
            ? price
            : throw new ProviderUndecidedException($"Verda: the price of {type.Type} could not be read");

    private List<VerdaType> Types() => Read<List<VerdaType>>("/instance-types?currency=eur");
    private List<VerdaInstance> Instances() => Read<List<VerdaInstance>>("/instances");
    private List<VerdaVolume> Volumes() => Read<List<VerdaVolume>>("/volumes");
    /// <summary>Their contents are never read here: what lists a script answers its content too, and it holds an enrolment.</summary>
    private List<VerdaScript> Scripts() => Read<List<VerdaScript>>("/scripts?pageSize=100");
    private VerdaScript? ScriptOf(string machineName) => Scripts().FirstOrDefault(s => s.Name == ScriptNameOf(machineName));

    private string MakeScript(string machineName, string startupScript)
    {
        var reply = Call(HttpMethod.Post, "/scripts", new { name = ScriptNameOf(machineName), script = startupScript });
        // Status only: what comes back to this call could quote what was sent.
        if (!reply.Ok) throw new ProviderUndecidedException($"Verda: making the script of {machineName}: HTTP {(int)reply.Status}");
        return IdIn(reply);
    }

    private void DeleteInstance(VerdaInstance instance)
    {
        var reply = Call(HttpMethod.Put, "/instances", new Dictionary<string, object?>
        {
            ["action"] = "delete",
            ["id"] = instance.Id,
            // Named always: Verda's documents disagree on what goes by default, and a disk left behind costs until it is found.
            ["volume_ids"] = string.IsNullOrEmpty(instance.OsVolumeId) ? Array.Empty<string>() : new[] { instance.OsVolumeId },
            ["delete_permanently"] = true
        });
        if (reply.Status == HttpStatusCode.NotFound) return;
        if (!reply.Ok) throw Undecided($"deleting machine {instance.Hostname}", reply);
        // One call, one machine: 202 or 207, each with its own outcome.
        if (reply.Body.TrimStart().StartsWith('[') && Parsed<List<VerdaAction>>(reply, $"deleting machine {instance.Hostname}").FirstOrDefault(a => a.Status == "error") is { StatusCode: not 404 } failed)
            throw new ProviderUndecidedException($"Verda: deleting machine {instance.Hostname}: {failed.StatusCode} {Bounded(failed.Error)}");
    }

    /// <summary>What is left of it once the machine it was on has gone. Verda refuses a volume still ordered, and one on a machine being deleted goes with it, so those get a few looks.</summary>
    private void DeleteVolume(string machineName, int looks)
    {
        for (var look = 1; ; look++)
        {
            var there = Volumes().Where(v => v.Name == VolumeOf(machineName) && IsThere(v)).ToList();
            if (there.Count == 0) return;
            foreach (var volume in there.Where(v => string.IsNullOrEmpty(v.InstanceId) && v.Status != "ordered"))
            {
                var reply = Call(HttpMethod.Put, "/volumes", new { action = "delete", id = volume.Id, is_permanent = true });
                if (!reply.Ok && reply.Status != HttpStatusCode.NotFound) throw Undecided($"deleting the disk of {machineName}", reply);
            }
            if (look >= looks) throw new ProviderUndecidedException($"Verda: the disk of {machineName} has not gone");
            Thread.Sleep(_pause);
        }
    }

    private void DeleteScript(string machineName, List<string> left) =>
        Step($"the script of machine {machineName}", left, () =>
        {
            if (ScriptOf(machineName) is not { } script) return;
            var reply = Call(HttpMethod.Delete, $"/scripts/{script.Id}");
            if (!reply.Ok && reply.Status != HttpStatusCode.NotFound) throw new ProviderUndecidedException($"Verda: deleting the script of {machineName}: HTTP {(int)reply.Status}");
        });

    /// <summary>One step of taking a machine away, retried on its own, so a failure never skips the next. What could not go is named.</summary>
    private bool Step(string what, List<string> left, Action work)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                work();
                return true;
            }
            catch (ProviderUndecidedException e)
            {
                logger.LogWarning("Verda: {What} did not go, try {Attempt} of {Tries}: {Why}", what, attempt, Tries, e.Message);
                if (attempt == Tries)
                {
                    left.Add(what);
                    return false;
                }
                Thread.Sleep(_pause * attempt);
            }
        }
    }

    /// <summary>Refused for good, in Windlet's words, the provider's kept in the log. A token refused, a limit hit or a 5xx decided nothing.</summary>
    private string RefusalIn(Reply reply, string machineName, Offer offer)
    {
        var (code, message) = Words(reply);
        logger.LogWarning("Verda: {Name} of {Type} at {Location} not rented, HTTP {Status} {Code}: {Message}", machineName, offer.Type, offer.Location, (int)reply.Status, code, message);
        // The documents say "No capacity available"; on 2026-11-03 it answered "Not enough resources to deploy ...". Any other 503 decided nothing.
        if (message.Contains("capacity", StringComparison.OrdinalIgnoreCase) || message.Contains("not enough resources", StringComparison.OrdinalIgnoreCase)) return RentRefusals.NoCapacity;
        if ((int)reply.Status is 400 or 402 or 404 or 409 or 422) return RentRefusals.Refused;
        throw Undecided($"renting {machineName}", reply);
    }

    private T Read<T>(string path)
    {
        var reply = Call(HttpMethod.Get, path);
        if (!reply.Ok) throw Undecided($"reading {path}", reply);
        return Parsed<T>(reply, $"reading {path}");
    }

    private static T Parsed<T>(Reply reply, string doing)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(reply.Body) ?? throw new JsonException("null");
        }
        catch (JsonException)
        {
            throw new ProviderUndecidedException($"Verda: {doing}: an answer that could not be read");
        }
    }

    private static string IdIn(Reply reply)
    {
        var id = reply.Body.Trim().Trim('"');
        if (id.StartsWith('{')) id = Parsed<VerdaId>(reply, "reading a new id").Id ?? string.Empty;
        return id.Length > 0 && !id.Any(char.IsWhiteSpace) ? id : throw new ProviderUndecidedException("Verda: an id that could not be read");
    }

    private static ProviderUndecidedException Undecided(string doing, Reply reply)
    {
        var (code, message) = Words(reply);
        return new ProviderUndecidedException($"Verda: {doing}: HTTP {(int)reply.Status} {code}: {message}");
    }

    private static (string Code, string Message) Words(Reply reply)
    {
        try
        {
            var words = JsonSerializer.Deserialize<VerdaError>(reply.Body);
            return (Bounded(words?.Code), Bounded(words?.Message));
        }
        catch (JsonException)
        {
            return (string.Empty, string.Empty);
        }
    }

    private static string Bounded(string? text)
    {
        var line = string.Join(' ', (text ?? string.Empty).Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= 200 ? line : line[..200] + "…";
    }

    private Reply Call(HttpMethod method, string path, object? body = null)
    {
        for (var again = false; ; again = true)
        {
            using var request = new HttpRequestMessage(method, options.BaseUrl.TrimEnd('/') + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token());
            if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            var reply = Sent(request, $"{method} {path}");
            if (reply.Status != HttpStatusCode.Unauthorized || again) return reply;
            _token = null;
        }
    }

    /// <summary>A token lasts minutes (590 seconds where the documents say 3600), so it is made when it is needed. A refused one decides nothing.</summary>
    private string Token()
    {
        if (_token is not null && DateTime.UtcNow < _tokenUntil) return _token;
        using var request = new HttpRequestMessage(HttpMethod.Post, options.BaseUrl.TrimEnd('/') + "/oauth2/token")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { grant_type = "client_credentials", client_id = options.ClientId, client_secret = options.ClientSecret }), Encoding.UTF8, "application/json")
        };
        var reply = Sent(request, "asking for a token");
        if (!reply.Ok) throw new ProviderUndecidedException($"Verda: a token was refused: HTTP {(int)reply.Status}");
        var token = Parsed<VerdaToken>(reply, "asking for a token");
        if (string.IsNullOrEmpty(token.AccessToken)) throw new ProviderUndecidedException("Verda: a token that could not be read");
        _token = token.AccessToken;
        _tokenUntil = DateTime.UtcNow.AddSeconds(Math.Max(0, token.ExpiresIn - 60));
        return _token;
    }

    private Reply Sent(HttpRequestMessage request, string doing)
    {
        try
        {
            using var response = http.SendAsync(request).GetAwaiter().GetResult();
            return new Reply(response.StatusCode, response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            throw new ProviderUndecidedException($"Verda: {doing}: no answer ({e.GetType().Name})", e);
        }
    }

    private sealed record Reply(HttpStatusCode Status, string Body)
    {
        public bool Ok => (int)Status is >= 200 and < 300;
    }

    private sealed record VerdaToken([property: JsonPropertyName("access_token")] string? AccessToken, [property: JsonPropertyName("expires_in")] int ExpiresIn);
    private sealed record VerdaId([property: JsonPropertyName("id")] string? Id);
    private sealed record VerdaError([property: JsonPropertyName("code")] string? Code, [property: JsonPropertyName("message")] string? Message);
    private sealed record VerdaAction([property: JsonPropertyName("status")] string? Status, [property: JsonPropertyName("error")] string? Error, [property: JsonPropertyName("statusCode")] int? StatusCode);
    private sealed record VerdaAvailability([property: JsonPropertyName("location_code")] string Code, [property: JsonPropertyName("availabilities")] List<string> Types);
    private sealed record VerdaGpu([property: JsonPropertyName("number_of_gpus")] int Count);
    private sealed record VerdaSize([property: JsonPropertyName("size_in_gigabytes")] int GigaBytes);
    private sealed record VerdaType(
        [property: JsonPropertyName("instance_type")] string Type,
        [property: JsonPropertyName("model")] string? Model,
        [property: JsonPropertyName("gpu")] VerdaGpu? Gpu,
        [property: JsonPropertyName("gpu_memory")] VerdaSize? GpuMemory,
        [property: JsonPropertyName("memory")] VerdaSize? Memory,
        [property: JsonPropertyName("price_per_hour")] string? PricePerHour,
        [property: JsonPropertyName("currency")] string? Currency,
        [property: JsonPropertyName("supported_os")] List<string> Images);
    private sealed record VerdaInstance(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("hostname")] string Hostname,
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("location")] string? Location,
        [property: JsonPropertyName("os_volume_id")] string? OsVolumeId,
        [property: JsonPropertyName("created_at")] string? CreatedAt);
    private sealed record VerdaVolume(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("instance_id")] string? InstanceId,
        [property: JsonPropertyName("created_at")] string? CreatedAt);
    private sealed record VerdaScript(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("created_at")] string? CreatedAt);
}
