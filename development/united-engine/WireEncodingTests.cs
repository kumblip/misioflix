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
        foreach (var yes in new[] { "gzip", "br, GZIP;q=0.5", "*;q=0.8", "gzip;q=1, *;q=0" })
            if (!UnitedWireEncoding.AcceptsGzip(yes)) throw new Exception("Rejected valid gzip negotiation: " + yes);
        foreach (var no in new[] { "", "br", "x-gzip", "gzip;q=0", "*;q=1, gzip;q=0", "gzip;q=invalid", "gzip, gzip;q=0" })
            if (UnitedWireEncoding.AcceptsGzip(no)) throw new Exception("Accepted invalid gzip negotiation: " + no);
        using var buffer = new MemoryStream();
        UnitedWireEncoding.WriteGzipAsync(buffer, value, UnitedWireEncoding.Create(), CancellationToken.None).GetAwaiter().GetResult();
        var gzipBytes = buffer.Length;
        buffer.Position = 0;
        using var unzip = new System.IO.Compression.GZipStream(buffer, System.IO.Compression.CompressionMode.Decompress, leaveOpen: true);
        using var raw = new MemoryStream();
        unzip.CopyTo(raw);
        if (!raw.ToArray().SequenceEqual(compact)) throw new Exception("United gzip altered original JSON bytes");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try { UnitedWireEncoding.WriteGzipAsync(Stream.Null, value, UnitedWireEncoding.Create(), cancelled.Token).GetAwaiter().GetResult(); throw new Exception("Gzip ignored cancellation"); }
        catch (OperationCanceledException) { }
        Console.WriteLine($"PASS United negotiated streaming gzip; identity={compact.Length}, gzip={gzipBytes}");
        // Large representative but synthetic catalog; time both real .NET
        // serialization and streaming compression, not a precompressed fixture.
        var large = new { baseRevision = (string?)null, headerJson = row, changed = Enumerable.Range(0, 15000).Select(i =>
        {
            var json = JsonSerializer.Serialize(new { id = i.ToString("x32"), title = "Tytuł " + i, description = string.Concat(Enumerable.Repeat("Synthetic metadata ", 24)), rating = i % 11 }, UnitedWireEncoding.Create());
            return new { id = i.ToString("x32"), json, hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))) };
        }).ToArray() };
        var options = UnitedWireEncoding.Create();
        using var plainStream = new MemoryStream();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        JsonSerializer.SerializeAsync(plainStream, large, options).GetAwaiter().GetResult();
        var identitySeconds = timer.Elapsed.TotalSeconds;
        using var zippedStream = new MemoryStream();
        timer.Restart();
        UnitedWireEncoding.WriteGzipAsync(zippedStream, large, options, CancellationToken.None).GetAwaiter().GetResult();
        var gzipSeconds = timer.Elapsed.TotalSeconds;
        zippedStream.Position = 0;
        using var largeUnzip = new System.IO.Compression.GZipStream(zippedStream, System.IO.Compression.CompressionMode.Decompress, leaveOpen: true);
        using var largeRaw = new MemoryStream();
        largeUnzip.CopyTo(largeRaw);
        if (!largeRaw.ToArray().SequenceEqual(plainStream.ToArray())) throw new Exception("Large United gzip changed original bytes");
        Console.WriteLine("MF_DOTNET_GZIP " + JsonSerializer.Serialize(new { rows = 15000, identityBytes = plainStream.Length, gzipBytes = zippedStream.Length, identitySeconds, gzipSeconds }));
    }
}
