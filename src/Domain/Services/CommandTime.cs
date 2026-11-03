using System.Globalization;

namespace Domain.Services;

public static class CommandTime
{
    /// <summary>
    /// The command's `$applies` (the CloudEvent time). A missing, unparsable or DEFAULT (0001-01-01) stamp is
    /// "not given" — an envelope without `time` must never become a year-1 timestamp.
    /// </summary>
    public static DateTime? AppliesOf(IDictionary<string, string> metadata)
        => metadata.TryGetValue("$applies", out var s)
           && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt)
           && dt > DateTime.UnixEpoch
            ? dt
            : null;

    public static bool IsSha256Hex(string? s) => s is { Length: 64 } && s.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
