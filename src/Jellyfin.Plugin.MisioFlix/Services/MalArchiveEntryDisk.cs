using System.Globalization;
using System.Text.Json;

namespace Jellyfin.Plugin.MisioFlix.Services;

internal static class MalArchiveEntryDisk
{
    internal const int Limit=128;
    internal const long Budget=4L*1024*1024;
    internal sealed record Entry(int Account,int Id,DateTimeOffset BaseAsOf,DateTimeOffset ConfirmedAt,JsonElement Row);
    internal static bool ValidName(string name)=>name.StartsWith("entry-",StringComparison.Ordinal)&&name.EndsWith(".json",StringComparison.Ordinal)&&int.TryParse(name.AsSpan(6,name.Length-11),NumberStyles.None,CultureInfo.InvariantCulture,out var id)&&id>0&&name==Name(id);
    internal static string Name(int id)=>"entry-"+id.ToString(CultureInfo.InvariantCulture)+".json";
    internal static string[] Paths(string folder)=>Directory.Exists(folder)?Directory.EnumerateFiles(folder,"entry-*.json").Where(x=>ValidName(Path.GetFileName(x))).OrderBy(x=>x,StringComparer.Ordinal).ToArray():Array.Empty<string>();
    internal static (string Version,long Bytes)? Version(string folder)
    {
        var paths=Paths(folder);if(paths.Length>Limit)return null;
        var files=new[]{Path.Combine(folder,"current.json")}.Concat(paths).Select(path=>new FileInfo(path)).ToArray();
        if(files.Skip(1).Sum(f=>f.Exists?f.Length:0)>Budget)return null;
        var version=JsonSerializer.Serialize(files.Select(f=>new{file=f.Name,exists=f.Exists,length=f.Exists?f.Length:0L,modified=f.Exists?f.LastWriteTimeUtc.Ticks:0L,created=f.Exists?f.CreationTimeUtc.Ticks:0L}));
        return(version,files.Sum(f=>f.Exists?f.Length:0L));
    }
    internal static bool TryRead(string folder,int account,DateTimeOffset baseAsOf,Dictionary<int,JsonElement> rows,ref DateTimeOffset asOf)
    {
        foreach(var path in Paths(folder))
        {
            var entry=JsonSerializer.Deserialize<Entry>(File.ReadAllText(path));
            if(entry is null||entry.Account!=account||entry.Id<=0||Path.GetFileName(path)!=Name(entry.Id)||entry.ConfirmedAt<entry.BaseAsOf||!ValidRow(entry.Id,entry.Row))return false;
            if(entry.BaseAsOf!=baseAsOf)continue; // obsolete after a committed compaction
            rows[entry.Id]=entry.Row.Clone();if(entry.ConfirmedAt>asOf)asOf=entry.ConfirmedAt;
        }
        return true;
    }
    internal static bool ValidRow(int id,JsonElement row)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty("node",out var node)&&node.ValueKind==JsonValueKind.Object&&node.TryGetProperty("id",out var value)&&value.ValueKind==JsonValueKind.Number&&value.TryGetInt32(out var actual)&&actual==id&&row.TryGetProperty("list_status",out var state)&&state.ValueKind==JsonValueKind.Object&&state.TryGetProperty("status",out var status)&&status.ValueKind==JsonValueKind.String;
    internal static bool CanWrite(string folder,int id,int bytes)
    {
        var paths=Paths(folder);var name=Name(id);
        return paths.Length<=Limit&&(paths.Length<Limit||paths.Any(x=>Path.GetFileName(x)==name))&&paths.Where(x=>Path.GetFileName(x)!=name).Sum(x=>new FileInfo(x).Length)+bytes<=Budget;
    }
    internal static void Clear(string folder){foreach(var path in Paths(folder)){try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}}}
}
