using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MisioFlix.United.Development;

internal sealed record NfoContentEvidence(int Candidates,int Present,string Fingerprint);

// Candidate paths come only from the host's actual NFO selection. Keep raw
// paths in this short-lived observation; neither paths nor file bytes are
// persisted. This is not a proof of watcher coverage or all NFO dependencies.
internal sealed class NfoContentObservation(CancellationToken cancel)
{
    private readonly Dictionary<string,string?> _files=new(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
    private const int MaxCandidates=300000,MaxFileBytes=3000000;
    private static string Digest(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private bool _sealed;
    private byte[]? Load(string path)
    {
        cancel.ThrowIfCancellationRequested();
        try
        {
            using var stream=File.OpenRead(path);
            if(stream.Length>MaxFileBytes)throw new IOException("United NFO content budget exceeded");
            using var buffer=new MemoryStream((int)stream.Length);
            var block=new byte[65536];int count;
            while((count=stream.Read(block,0,block.Length))!=0)
            {
                cancel.ThrowIfCancellationRequested();
                if(buffer.Length+count>MaxFileBytes)throw new IOException("United NFO content budget exceeded");
                buffer.Write(block,0,count);
            }
            return buffer.ToArray();
        }
        catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
    }
    private bool _verified;
    internal static string PathDigest(string path)=>Digest(Encoding.UTF8.GetBytes(Key(path)));
    private static string Key(string path)
    {
        if(!Path.IsPathFullyQualified(path)||!Path.GetExtension(path).Equals(".nfo",StringComparison.OrdinalIgnoreCase))
            throw new IOException("Invalid United NFO candidate");
        return Path.GetFullPath(path);
    }
    internal void Track(string path)
    {
        if(_sealed)throw new InvalidOperationException("United NFO observation sealed");
        path=Key(path);
        if(_files.ContainsKey(path))return;
        if(_files.Count>=MaxCandidates)throw new IOException("United NFO candidate budget exceeded");
        var data=Load(path);_files.Add(path,data is null?null:Digest(data));
    }
    internal byte[]? Read(string path)
    {
        path=Key(path);Track(path);
        var bytes=Load(path);
        if(_files[path]!=(bytes is null?null:Digest(bytes)))throw new IOException("United NFO content changed during read");
        return bytes;
    }
    internal NfoContentEvidence? Seal()
    {
        if(_sealed)return null;
        _sealed=true;
        foreach(var (path,expected) in _files)
        {
            var bytes=Load(path);
            if(expected!=(bytes is null?null:Digest(bytes)))return null;
        }
        _verified=true;
        return Evidence(VerifiedFiles());
    }
    internal NfoObservedFile[] VerifiedFiles()
    {
        if(!_verified)throw new InvalidOperationException("United NFO observation not verified");
        return _files.Select(x=>new NfoObservedFile(PathDigest(x.Key),x.Value)).OrderBy(x=>x.Key,StringComparer.Ordinal).ToArray();
    }
    internal static NfoContentEvidence Evidence(IReadOnlyCollection<NfoObservedFile> files)
    {
        if(files.Select(x=>x.Key).Distinct(StringComparer.Ordinal).Count()!=files.Count)
            throw new InvalidDataException("Duplicate NFO observation key");
        var entries=files.Select(x=>new{key=x.Key,content=x.Content}).OrderBy(x=>x.key,StringComparer.Ordinal);
        return new(files.Count,files.Count(x=>x.Content is not null),Digest(JsonSerializer.SerializeToUtf8Bytes(entries)));
    }
}

internal sealed record LanguageSourceRow(Guid Id,string? Pl,string? En,bool Partial,bool? OtherAudio,bool? OtherSubtitles);
internal sealed record LanguageContentEvidence(int Count,bool FilePresent,string Fingerprint);
internal static class LanguageContentObservation
{
    // Strictly compare the on-disk source with the in-memory generation used
    // by the producer. Absence, partial flags, and false flags are distinct.
    // This does not claim that every stream has already been indexed.
    internal static LanguageContentEvidence? Observe(string? disk,DateTimeOffset? updated,IEnumerable<LanguageSourceRow> memory,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        var rows=new Dictionary<Guid,LanguageSourceRow>();
        bool Mode(string? mode)=>mode is null or "audio" or "subtitles" or "both";
        foreach(var row in memory)
        {
            cancel.ThrowIfCancellationRequested();
            if(rows.Count>=1000000||row.Id==Guid.Empty||!Mode(row.Pl)||!Mode(row.En)||!rows.TryAdd(row.Id,row))return null;
        }
        if(disk is null)
        {
            if(rows.Count!=0||updated.HasValue)return null;
        }
        else try
        {
            using var doc=JsonDocument.Parse(disk);var root=doc.RootElement;
            bool Object(JsonElement value)=>value.ValueKind==JsonValueKind.Object&&value.EnumerateObject().Select(x=>x.Name).Distinct(StringComparer.Ordinal).Count()==value.EnumerateObject().Count();
            if(!Object(root)||!root.TryGetProperty("Schema",out var schema)||schema.ValueKind!=JsonValueKind.Number||!schema.TryGetInt32(out int version)||version!=2||
               !root.TryGetProperty("UpdatedUtc",out var time)||!root.TryGetProperty("Items",out var items)||!Object(items))return null;
            DateTimeOffset? at=null;
            if(time.ValueKind!=JsonValueKind.Null)
            {
                if(time.ValueKind!=JsonValueKind.String||!time.TryGetDateTimeOffset(out var value))return null;
                at=value;
            }
            if(at!=updated)return null;
            string? Text(JsonElement row,string name)
            {
                if(!row.TryGetProperty(name,out var v)||v.ValueKind==JsonValueKind.Null)return null;
                if(v.ValueKind!=JsonValueKind.String)throw new JsonException();
                return v.GetString();
            }
            bool? Flag(JsonElement row,string name)
            {
                if(!row.TryGetProperty(name,out var v)||v.ValueKind==JsonValueKind.Null)return null;
                if(v.ValueKind is not (JsonValueKind.True or JsonValueKind.False))throw new JsonException();
                return v.GetBoolean();
            }
            var seen=new HashSet<Guid>();
            foreach(var entry in items.EnumerateObject())
            {
                cancel.ThrowIfCancellationRequested();
                var row=entry.Value;
                if(!Guid.TryParse(entry.Name,out var id)||!seen.Add(id)||!Object(row)||
                   !Guid.TryParse(Text(row,"id"),out var actual)||actual!=id||Flag(row,"partial") is not bool partial||
                   !rows.TryGetValue(id,out var expected))return null;
                var observed=new LanguageSourceRow(id,Text(row,"pl"),Text(row,"en"),partial,Flag(row,"other_audio"),Flag(row,"other_subtitles"));
                if(observed!=expected)return null;
            }
            if(seen.Count!=rows.Count)return null;
        }
        catch(JsonException){return null;}
        var fingerprint=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{version="mf-language-content-v1",present=disk is not null,updated=updated?.UtcDateTime.Ticks,rows=rows.Values.OrderBy(x=>x.Id)}))).ToLowerInvariant();
        return new(rows.Count,disk is not null,fingerprint);
    }
}
internal sealed record ExternalCatalogEvidence(Scope Scope,NfoContentEvidence Nfo,LanguageContentEvidence Language,string Configuration);
