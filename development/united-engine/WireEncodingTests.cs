using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Jellyfin.Plugin.MisioFlix.Services;

internal static class WireEncodingTests
{
    internal static void Run()
    {
        var row = "{\"id\":\"abcdef\",\"title\":\"Zażółć <script> & \\u0022 \\\\ 日本語 😀\",\"number\":1.00,\"nil\":null}";
        var rows = Enumerable.Range(0, 100).Select(i => new { id = i, json = row, hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(row))) }).ToArray();
        var value = new { baseRevision = (string?)null, headerJson = row, changed = rows };
        var baseline = JsonSerializer.SerializeToUtf8Bytes(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var compact = JsonSerializer.SerializeToUtf8Bytes(value, UnitedWireEncoding.Create());
        using var a = JsonDocument.Parse(baseline);
        using var b = JsonDocument.Parse(compact);
        if (!JsonElement.DeepEquals(a.RootElement, b.RootElement) ||
            b.RootElement.GetProperty("baseRevision").ValueKind != JsonValueKind.Null ||
            b.RootElement.GetProperty("headerJson").GetString() != row ||
            b.RootElement.GetProperty("changed").EnumerateArray().Any(e => e.GetProperty("json").GetString() != row) ||
            compact.Length >= baseline.Length)
            throw new Exception("United wire encoding changed canonical content or failed to reduce outer encoding");
        Console.WriteLine($"PASS United JSON envelope preserves exact canonical strings; baseline={baseline.Length}, compact={compact.Length}");
    }
}
