using System.Globalization;
using System.Text.RegularExpressions;

namespace ACM.Curio.Types;

public static class CurioTemporal
{
    const string LocalPattern = @"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?";
    static bool Matches(string value, string pattern) => Regex.IsMatch(value, "\\A(?:" + pattern + ")\\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    public static CurioValue Parse(string type, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (type == "datetime" && Matches(value, LocalPattern) && DateTime.TryParseExact(value,
            ["yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return new CurioValue.DateTimeValue(local);
        if (type == "datetimez" && Matches(value, LocalPattern + @"(?:Z|[+-][0-9]{2}:[0-9]{2})") &&
            DateTimeOffset.TryParseExact(value.EndsWith('Z') ? value[..^1] + "+00:00" : value,
                ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var zoned))
            return new CurioValue.DateTimeZ(zoned);
        if (type == "duration" && Matches(value, @"-?(?:[0-9]+\.)?[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?") &&
            TimeSpan.TryParseExact(value, "c", CultureInfo.InvariantCulture, out var duration))
            return new CurioValue.Duration(duration);
        throw new CurioException("Invalid temporal value: datetime uses an unzoned ISO timestamp; datetimez requires Z/offset; duration uses [-][d.]hh:mm:ss[.fffffff].");
    }
}
