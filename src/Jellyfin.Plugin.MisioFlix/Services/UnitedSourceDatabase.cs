using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class UnitedCatalogStore
{
    // Authoritative plugin-owned data. No foreign key to derived profiles: a
    // removed catalog entry must never destroy viewing history or MAL archives.
    internal const string SourceDdl="""
CREATE TABLE IF NOT EXISTS source_migrations(domain TEXT PRIMARY KEY) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS source_records(domain TEXT NOT NULL, owner TEXT NOT NULL, record_key TEXT NOT NULL, json TEXT NOT NULL, PRIMARY KEY(domain,owner,record_key)) WITHOUT ROWID;
""";
    internal static UnitedCatalogStore ForDataRoot(string root)=>new(Path.Combine(root,"united-database-v1"));
    private SqliteConnection OpenSources()
    {
        var db=OpenDatabase(true);
        try{Execute(db,null,SourceDdl);return db;}catch{db.Dispose();throw;}
    }
    internal sealed record SourceRow(string Owner,string Key,string Json);
    internal bool SourceImported(string domain)
    {
        using var db=OpenSources();return Scalar(db,null,"SELECT 1 FROM source_migrations WHERE domain=$p0",domain) is not null;
    }
    // Legacy files are read only before the durable migration marker exists.
    // Import and marker commit together, so failed/partial imports are retried.
    internal void ImportSource(string domain,Func<IEnumerable<SourceRow>> readLegacy)
    {
        using var db=OpenSources();
        // Fast path: no write reservation or legacy file read on normal access.
        if(Scalar(db,null,"SELECT 1 FROM source_migrations WHERE domain=$p0",domain) is not null)return;
        using var tx=db.BeginTransaction();
        if(Scalar(db,tx,"SELECT 1 FROM source_migrations WHERE domain=$p0",domain) is not null)return;
        foreach(var row in readLegacy())PutSource(db,tx,domain,row);
        Execute(db,tx,"INSERT INTO source_migrations(domain) VALUES($p0)",domain);tx.Commit();
    }
    private static void PutSource(SqliteConnection db,SqliteTransaction tx,string domain,SourceRow row)
    {
        using var checkedJson=JsonDocument.Parse(row.Json);
        Execute(db,tx,"INSERT INTO source_records(domain,owner,record_key,json) VALUES($p0,$p1,$p2,$p3) ON CONFLICT(domain,owner,record_key) DO UPDATE SET json=excluded.json WHERE json<>excluded.json",domain,row.Owner,row.Key,row.Json);
    }
    internal string? ColdPrivateSourceStamp(Guid profile)
    {
        try
        {
            if(!File.Exists(DatabasePath))return null;
            using var db=OpenDatabase(false);using var tx=db.BeginTransaction(deferred:true);
            if(Convert.ToInt32(Scalar(db,tx,"SELECT COUNT(*) FROM source_migrations WHERE domain IN ('watch-history','watchlist')"))!=2)return null;
            using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            using var cmd=Command(db,tx,"SELECT domain,record_key,json FROM source_records WHERE owner=$p0 AND domain IN ('watch-history','watchlist') ORDER BY domain,record_key",profile.ToString("N"));
            using(var reader=cmd.ExecuteReader())while(reader.Read())for(var i=0;i<3;i++)
            {
                var bytes=System.Text.Encoding.UTF8.GetBytes(reader.GetString(i));
                hash.AppendData(BitConverter.GetBytes(bytes.Length));hash.AppendData(bytes);
            }
            tx.Commit();return Convert.ToHexString(hash.GetHashAndReset());
        }
        catch(Exception ex) when(IsDiskError(ex)){return null;}
    }
    internal SourceRow[] ReadSource(string domain,string? owner=null)
    {
        using var db=OpenSources();using var cmd=owner is null?Command(db,null,"SELECT owner,record_key,json FROM source_records WHERE domain=$p0 ORDER BY owner,record_key",domain):Command(db,null,"SELECT owner,record_key,json FROM source_records WHERE domain=$p0 AND owner=$p1 ORDER BY record_key",domain,owner);
        using var reader=cmd.ExecuteReader();var rows=new List<SourceRow>();while(reader.Read())rows.Add(new(reader.GetString(0),reader.GetString(1),reader.GetString(2)));return rows.ToArray();
    }
    internal SourceRow? ReadSourceRecord(string domain,string owner,string key)
    {
        using var db=OpenSources();var json=Scalar(db,null,"SELECT json FROM source_records WHERE domain=$p0 AND owner=$p1 AND record_key=$p2",domain,owner,key) as string;
        return json is null?null:new(owner,key,json);
    }
    // Test-build point reads only. Do not initialize/migrate or load the
    // entire authoritative archive. Null means missing key; absent DB or
    // migration marker means no proof at all.
#if UNITED_ENGINE_DEVELOPMENT
    internal Dictionary<string,string?>? ReadSourceRecordsBounded(string domain,string owner,IReadOnlyCollection<string> keys)
    {
        if(keys.Count is 0 or >129||keys.Distinct(StringComparer.Ordinal).Count()!=keys.Count||!File.Exists(DatabasePath))return null;
        using var db=OpenDatabase(false);using var tx=db.BeginTransaction(deferred:true);
        if(Scalar(db,tx,"SELECT 1 FROM source_migrations WHERE domain=$p0",domain) is null)return null;
        var result=new Dictionary<string,string?>(StringComparer.Ordinal);long bytes=0;
        foreach(var key in keys)
        {
            using var c=Command(db,tx,"SELECT length(CAST(json AS BLOB)),CASE WHEN length(CAST(json AS BLOB))<=65536 THEN json ELSE NULL END FROM source_records WHERE domain=$p0 AND owner=$p1 AND record_key=$p2",domain,owner,key);
            using var r=c.ExecuteReader();
            if(!r.Read()){result.Add(key,null);continue;}
            if(r.IsDBNull(1)||(bytes+=r.GetInt64(0))>1024*1024)return null;
            result.Add(key,r.GetString(1));
        }
        return result;
    }
#endif
    internal string[] SourceDomains(string prefix)
    {
        using var db=OpenSources();using var cmd=Command(db,null,"SELECT domain FROM source_migrations WHERE substr(domain,1,length($p0))=$p0",prefix);using var reader=cmd.ExecuteReader();var result=new List<string>();while(reader.Read())result.Add(reader.GetString(0));return result.ToArray();
    }
    internal void WriteSource(string domain,IEnumerable<SourceRow> rows,string? replaceOwner=null)
    {
        using var db=OpenSources();using var tx=db.BeginTransaction();
        if(Scalar(db,tx,"SELECT 1 FROM source_migrations WHERE domain=$p0",domain) is null)throw new IOException("United source migration not completed: "+domain);
        if(replaceOwner is not null){var desired=rows.ToArray();var keys=desired.Select(x=>x.Key).ToHashSet(StringComparer.Ordinal);if(desired.Any(x=>x.Owner!=replaceOwner))throw new InvalidOperationException("Invalid United source owner");var previous=new List<string>();using(var cmd=Command(db,tx,"SELECT record_key FROM source_records WHERE domain=$p0 AND owner=$p1",domain,replaceOwner))using(var reader=cmd.ExecuteReader())while(reader.Read())previous.Add(reader.GetString(0));foreach(var key in previous)if(!keys.Contains(key))Execute(db,tx,"DELETE FROM source_records WHERE domain=$p0 AND owner=$p1 AND record_key=$p2",domain,replaceOwner,key);rows=desired;}
        foreach(var row in rows)PutSource(db,tx,domain,row);tx.Commit();
    }
    // These are single authoritative profile records, not derived catalogue
    // rows. Keep legacy builds and disabled/unavailable experimental startup
    // on the existing writer; attached ingress handles the whole transaction.
    internal void WriteOwnedSource(string domain,SourceRow row,IReadOnlyCollection<Guid>? completeWatchlistRoots=null)
    {
#if UNITED_ENGINE_DEVELOPMENT
        if(MisioFlixUnitedChanges.TryWriteOwnedSource(DatabasePath,domain,row,completeWatchlistRoots))return;
#endif
        WriteSource(domain,new[]{row});
    }
#if UNITED_ENGINE_DEVELOPMENT
    internal bool TryWriteMalSource(Guid profile,int account,string expectedRevision,string metaJson,IReadOnlyDictionary<int,string> entries,int? changedId)
        =>MisioFlixUnitedChanges.TryWriteMalArchive(DatabasePath,profile,account,expectedRevision,metaJson,entries,changedId);
#endif
    internal static SourceRow Source<T>(Guid owner,string key,T value)=>new(owner.ToString("N"),key,JsonSerializer.Serialize(value));
    internal static T ReadSourceValue<T>(SourceRow row)=>JsonSerializer.Deserialize<T>(row.Json)??throw new IOException("Invalid United source row");
    internal Dictionary<Guid,T> ReadProfileSource<T>(string domain,string legacyPath,Func<Dictionary<Guid,T>>? readLegacy=null)
    {
        ImportSource(domain,()=> (readLegacy is null?(File.Exists(legacyPath)?JsonSerializer.Deserialize<Dictionary<Guid,T>>(File.ReadAllText(legacyPath))??throw new IOException("Invalid legacy source"):new Dictionary<Guid,T>()):readLegacy()).Select(x=>Source(x.Key,"state",x.Value)));
        return ReadSource(domain).ToDictionary(x=>Guid.Parse(x.Owner),ReadSourceValue<T>);
    }
    // Full backups use the SQLite online backup API, not a copy of an open file.
    internal byte[]? CaptureDatabase()
    {
        if(!File.Exists(DatabasePath))return null;
        var temp=DatabasePath+"."+Guid.NewGuid().ToString("N")+".backup";
        try{using(var source=OpenDatabase(false))using(var copy=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=temp,Pooling=false}.ToString())){copy.Open();if(!OperatingSystem.IsWindows())File.SetUnixFileMode(temp,UnixFileMode.UserRead|UnixFileMode.UserWrite);source.BackupDatabase(copy);ValidateRestoreDatabase(copy);}return File.ReadAllBytes(temp);}finally{File.Delete(temp);}
    }
    private static void ValidateRestoreDatabase(SqliteConnection db)
    {
        Require((string?)Scalar(db,null,"PRAGMA quick_check")=="ok"&&Convert.ToInt32(Scalar(db,null,"PRAGMA user_version"))==DatabaseSchema,"Invalid United restore");
        Require(Scalar(db,null,"PRAGMA foreign_key_check") is null,"Invalid United restore references");
        Require(Convert.ToInt32(Scalar(db,null,"SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('profiles','shared_items','profile_items','shared_libraries','profile_libraries','shared_relations','profile_relations','profile_mal_entries')"))==8,"Incomplete United restore schema");
        // A pre-source database can be read by United; a partial source schema cannot.
        var sources=Convert.ToInt32(Scalar(db,null,"SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('source_records','source_migrations')"));
        Require(sources==0||sources==2,"Incomplete United source schema");
        if(sources==2)Require(Scalar(db,null,"SELECT 1 FROM source_records r LEFT JOIN source_migrations m ON m.domain=r.domain WHERE m.domain IS NULL LIMIT 1") is null,"Invalid United source migration");
    }
    internal void RestoreDatabase(byte[] bytes)
    {
        Directory.CreateDirectory(_directory);if(!OperatingSystem.IsWindows())File.SetUnixFileMode(_directory,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        var temp=DatabasePath+"."+Guid.NewGuid().ToString("N")+".restore";
        try
        {
            File.WriteAllBytes(temp,bytes);if(!OperatingSystem.IsWindows())File.SetUnixFileMode(temp,UnixFileMode.UserRead|UnixFileMode.UserWrite);
            using var source=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=temp,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
            source.Open();ValidateRestoreDatabase(source);
            // Restore is only invoked at startup, before other plugin services.
            // Let SQLite recover any hot journal and replace pages transactionally;
            // a raw File.Move over a database with a journal/WAL is unsafe.
            using var destination=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=DatabasePath,Mode=SqliteOpenMode.ReadWriteCreate,Pooling=false,DefaultTimeout=30}.ToString());
            destination.Open();if(!OperatingSystem.IsWindows())File.SetUnixFileMode(DatabasePath,UnixFileMode.UserRead|UnixFileMode.UserWrite);
            Execute(destination,null,"PRAGMA synchronous=FULL");
            source.BackupDatabase(destination);ValidateRestoreDatabase(destination);
        }
        finally{File.Delete(temp);}
    }
}
