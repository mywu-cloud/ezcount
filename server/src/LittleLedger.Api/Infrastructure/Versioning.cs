using Microsoft.Net.Http.Headers;

namespace LittleLedger.Api.Infrastructure;

/// <summary>Optimistic locking over HTTP: ETag on reads, required If-Match on updates (04-api.md).</summary>
public static class Versioning
{
    public static string ETag(int version) => $"\"{version}\"";

    public static int RequireIfMatch(HttpRequest request)
    {
        var raw = request.Headers[HeaderNames.IfMatch].ToString().Trim();
        if (raw.Length == 0) throw ApiErrors.IfMatchRequired();
        if (raw.StartsWith("W/", StringComparison.Ordinal)) raw = raw[2..];
        raw = raw.Trim('"');
        if (!int.TryParse(raw, out var version)) throw ApiErrors.VersionConflict();
        return version;
    }

    public static void SetETag(HttpResponse response, int version) =>
        response.Headers[HeaderNames.ETag] = ETag(version);
}
