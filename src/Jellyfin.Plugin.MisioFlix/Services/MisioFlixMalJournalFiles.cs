using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Jellyfin.Plugin.MisioFlix.Services;

// Callers serialize updates under their journal lock; all reads use atomic files.
internal static class MisioFlixMalJournalFiles
{
    private static readonly object Gate=new();
    private static string Backup(string path,int n)=>path+".bak"+n;
    private static T? TryRead<T>(string path) where T:class
    {
        try
        {
            if(!File.Exists(path))return null;
            var value=JsonSerializer.Deserialize<T>(File.ReadAllText(path));
            return Valid(value)?value:null;
        }
        catch(Exception ex) when(ex is IOException or JsonException or UnauthorizedAccessException){return null;}
    }
    private static bool Valid<T>(T? value) where T:class => value switch
    {
        MisioFlixMalLocalWatchService.Change x => x.MalId>0&&x.ItemId!=Guid.Empty&&x.CatalogId!=Guid.Empty&&x.At!=default,
        MisioFlixMalLocalWatchService.Rewatch x => x.MalId>0&&x.CatalogId!=Guid.Empty&&x.At!=default&&x.LastCompletion!=Guid.Empty&&(!x.Target.HasValue||x.Target>0),
        MalFrameEntry x => x.ObservedAt!=default&&(!x.Listed||!string.IsNullOrWhiteSpace(x.Status)),
        MisioFlixMalService.ConfirmedList x => x.At!=default&&x.Entries is not null&&x.Entries.All(p=>p.Key>0&&p.Value is not null&&p.Value.mal_id==p.Key&&!string.IsNullOrWhiteSpace(p.Value.status)),
        _ => false
    };
    public static IEnumerable<string> Paths(string folder)=>!Directory.Exists(folder)?Array.Empty<string>():
        Directory.EnumerateFiles(folder,"*.json*").Where(x=>x.EndsWith(".json",StringComparison.Ordinal)||x.EndsWith(".json.bak1",StringComparison.Ordinal)||x.EndsWith(".json.bak2",StringComparison.Ordinal)||x.EndsWith(".json.bak3",StringComparison.Ordinal)).Select(x=>x.EndsWith(".json",StringComparison.Ordinal)?x:x[..^5]).Distinct(StringComparer.Ordinal).ToArray();
    public static T? Read<T>(string path) where T:class
    {
        lock(Gate)
        {
            var value=TryRead<T>(path);if(value is not null)return value;
            for(int i=1;i<=3;i++)if(TryRead<T>(Backup(path,i)) is { } copy)return copy;
            if(File.Exists(path)||Enumerable.Range(1,3).Any(i=>File.Exists(Backup(path,i))))throw new JsonException("No valid journal copy: "+Path.GetFileName(path));
            return null;
        }
    }
    private static void Atomic(string path,byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){stream.Write(bytes);stream.Flush(true);}
            if(OperatingSystem.IsLinux())File.SetUnixFileMode(tmp,UnixFileMode.UserRead|UnixFileMode.UserWrite);
            File.Move(tmp,path,true);
        }
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    public static void Write<T>(string path,T value) where T:class
    {
        lock(Gate)
        {
            var bytes=JsonSerializer.SerializeToUtf8Bytes(value);
            if(!Valid(JsonSerializer.Deserialize<T>(bytes)))throw new JsonException("Invalid journal write");
            // Never rotate an invalid primary over the last good backups.
            if(TryRead<T>(path) is not null)
            {
                for(int i=2;i>=1;i--)if(TryRead<T>(Backup(path,i)) is not null)Atomic(Backup(path,i+1),File.ReadAllBytes(Backup(path,i)));
                Atomic(Backup(path,1),File.ReadAllBytes(path));
            }
            Atomic(path,bytes);
            // Keep the newest successful state independently recoverable as well.
            Atomic(Backup(path,1),bytes);
        }
    }
}
