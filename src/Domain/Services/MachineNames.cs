namespace Domain.Services;

/// <summary>
/// A machine's name at its provider, and its node's name, made from its Windlet id. The prefix is the environment's: a testbed
/// and production may rent from one provider project, and each reconciles only the machines under its own prefix. A name that
/// does not read back as an id under the prefix is not ours, and nothing is done to it.
/// </summary>
public static class MachineNames
{
    public static string Of(string prefix, string machineId) => prefix + machineId;

    public static string? IdOf(string prefix, string name)
    {
        if (!name.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var id = name[prefix.Length..];
        return Guid.TryParseExact(id, "D", out var parsed) && parsed.ToString("D") == id ? id : null;
    }
}
