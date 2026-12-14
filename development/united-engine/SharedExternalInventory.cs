using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace MisioFlix.United.Development;

internal sealed record NfoObservedFile(string Key,string? Content);
internal sealed record NativeNfoCandidate(Guid Item,string Key);
internal sealed record FolderNfoCheck(Guid Folder,string TvKey,string MovieKey,string Type);
internal sealed record ProfileNfoObservation(Scope Scope,NfoContentEvidence Evidence,NfoObservedFile[] Files,FolderNfoCheck[]? Folders=null);
// Fresh, request-local observation taken after the native replay. It is
// not an authoritative checkpoint or a proof of future event delivery.
internal sealed record FinalExternalObservation(Scope Scope,string InventoryFingerprint,string Configuration,
    LanguageContentEvidence Language,IReadOnlyCollection<NfoObservedFile> Files);
// Final source material, not checkpoint authority. NFO uses the full
// path digest until the ingress/reader agree on an address contract.
internal sealed record ExternalNfoPublicationKey(string Source,string? Content,IReadOnlyList<Guid> Roots,bool Unresolved);
internal sealed record ExternalLanguagePublicationKey(Guid Source,Guid Root,string? Content);
internal sealed record ExternalPublicationMaterial(Scope Scope,string Configuration,LanguageContentEvidence Language,
    IReadOnlyList<ExternalNfoPublicationKey> Nfo,IReadOnlyList<ExternalLanguagePublicationKey> LanguageKeys,
    IReadOnlyList<FingerprintEdit> Fingerprints,IReadOnlyList<DependencyEdit> Dependencies);
internal sealed record ExternalPublicationSummary(int NfoKeys,int NfoPresent,int NfoUnresolved,int NfoDependencies,
    int LanguageKeys,int LanguagePresent,int LanguageMissing,int LanguageUnresolved,int LanguageFingerprints,int LanguageDependencies);

internal enum SharedExternalKind { Nfo=1,Language=2 }
internal sealed record SharedExternalEdge(SharedExternalKind Kind,string Source,Guid Root,string? Content);
internal sealed record SharedExternalSummary(int NfoCandidates,int NfoPresent,int NfoEdges,int UnmappedNfo,int LanguageRecords,int LanguageEdges,int UnmappedLanguage,int NativeWithoutPath,int FolderChecks=0,int FolderSources=0,int UnattributedNfo=0);

// Conservative candidate graph, not a proof of watcher coverage, stream
// scan completeness, or semantic consumption by every producer. Empty root
// is an explicit unresolved source; null content is observed absence.
internal sealed record SharedExternalInventory(Scope Scope,string FamilyFingerprint,string Configuration,
    LanguageContentEvidence Language,ProfileNfoObservation[] Profiles,SharedExternalEdge[] Edges,
    int NativeWithoutPath,string Fingerprint,SharedExternalSummary Summary)
{
    internal const int Limit=1000000;

    // Bind actual final language rows to the same native family and graph.
    // Missing index rows are explicit unknown/absent candidates, not an
    // authoritative negative scan. Only mapped PRESENT rows enter the
    // writer-shaped index; the rest remain in the candidate material.
    internal ExternalPublicationMaterial BuildPublicationMaterial(SharedFamilyInventory family,
        FinalExternalObservation final,IReadOnlyCollection<LanguageSourceRow> finalRows,CancellationToken cancel)
    {
        VerifyFinalObservation(final,cancel);
        if(family.Scope!=Scope||family.Fingerprint!=FamilyFingerprint||finalRows.Count!=Language.Count||
           finalRows.Count>Limit||Edges.Length>Limit)
            throw new InvalidDataException("United final external publication coverage differs");
        var nodes=family.Nodes.ToDictionary(n=>n.Id,n=>n.Root);
        var actual=new Dictionary<Guid,string>();
        foreach(var row in finalRows)
        {
            cancel.ThrowIfCancellationRequested();
            if(row.Id==Guid.Empty||!actual.TryAdd(row.Id,ProjectionRowCodec.Hash(JsonSerializer.Serialize(row))))
                throw new InvalidDataException("United final language publication identity differs");
        }
        var expected=new Dictionary<Guid,(Guid Root,string? Content)>();
        foreach(var id in nodes.Keys.Concat(actual.Keys).Distinct())
        {
            cancel.ThrowIfCancellationRequested();
            expected.Add(id,(nodes.GetValueOrDefault(id),actual.GetValueOrDefault(id)));
        }
        var lang=new List<ExternalLanguagePublicationKey>();
        var nf=new Dictionary<string,(string? Content,HashSet<Guid> Roots,bool Unresolved)>(StringComparer.Ordinal);
        foreach(var edge in Edges)
        {
            cancel.ThrowIfCancellationRequested();
            if(edge.Kind==SharedExternalKind.Language)
            {
                if(!Guid.TryParseExact(edge.Source,"N",out var id)||edge.Source!=id.ToString("N")||
                   !expected.Remove(id,out var wanted)||wanted.Root!=edge.Root||wanted.Content!=edge.Content)
                    throw new InvalidDataException("United final language publication coverage differs");
                lang.Add(new(id,edge.Root,edge.Content));
            }
            else if(edge.Kind==SharedExternalKind.Nfo)
            {
                if(edge.Root!=Guid.Empty&&(!nodes.TryGetValue(edge.Root,out var root)||root!=edge.Root))
                    throw new InvalidDataException("United final NFO publication root differs");
                if(!nf.TryGetValue(edge.Source,out var group))group=(edge.Content,new(),false);
                if(group.Content!=edge.Content||!group.Roots.Add(edge.Root))
                    throw new InvalidDataException("United final NFO publication coverage differs");
                nf[edge.Source]=(group.Content,group.Roots,group.Unresolved||edge.Root==Guid.Empty);
            }
            else throw new InvalidDataException("United final external publication kind differs");
        }
        if(expected.Count!=0||lang.Count!=Summary.LanguageEdges||nf.Count!=Summary.NfoCandidates||
           nf.Values.Sum(x=>x.Roots.Count)!=Summary.NfoEdges)
            throw new InvalidDataException("United final external publication coverage differs");
        var keys=nf.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>new ExternalNfoPublicationKey(x.Key,x.Value.Content,
            Array.AsReadOnly(x.Value.Roots.Where(r=>r!=Guid.Empty).Order().ToArray()),x.Value.Unresolved)).ToArray();
        var ordered=lang.OrderBy(x=>x.Source).ToArray();
        var mapped=ordered.Where(x=>x.Root!=Guid.Empty&&x.Content is not null).ToArray();
        var fingerprints=mapped.Select(x=>new FingerprintEdit(Domain.Language,x.Source,x.Root,
            ProjectionRowCodec.Hash(JsonSerializer.Serialize(new{version="mf-language-publication-v1",server=Scope.S,x.Source,x.Root,x.Content})))).ToArray();
        // Family addressing is shared with native metadata. The combined
        // writer deduplicates these identical edges. Language ingress still
        // requires a full safe invalidation; no incremental claim here.
        var deps=mapped.Select(x=>new DependencyEdit(DependencyKind.Family,x.Source,x.Root,false)).ToArray();
        cancel.ThrowIfCancellationRequested();
        return new(Scope,Configuration,final.Language,Array.AsReadOnly(keys),Array.AsReadOnly(ordered),
            Array.AsReadOnly(fingerprints),Array.AsReadOnly(deps));
    }
    internal void VerifyFinalObservation(FinalExternalObservation observation,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(observation is null||!Scope.IsShared||Scope.Server==Guid.Empty||observation.Scope!=Scope||
           !Hash(Fingerprint)||observation.InventoryFingerprint!=Fingerprint||
           observation.Files is null||observation.Files.Count>Limit)
            throw new InvalidDataException("United final external source changed");
        // The native configuration producer uses hexadecimal text; the
        // shared inventory and private receipts store it in lowercase.
        // Compare the same 256-bit value, without relaxing hash validation.
        var configuration=observation.Configuration?.ToLowerInvariant();
        if(!Hash(configuration)||configuration!=Configuration)
            throw new InvalidDataException("United final external configuration changed");
        if(observation.Language!=Language)
            throw new InvalidDataException("United final external language changed");
        var expected=new Dictionary<string,string?>(StringComparer.Ordinal);
        foreach(var edge in Edges)
        {
            cancel.ThrowIfCancellationRequested();
            if(edge.Kind!=SharedExternalKind.Nfo)continue;
            if(expected.TryGetValue(edge.Source,out var prior)&&prior!=edge.Content)
                throw new InvalidDataException("United final external NFO coverage differs");
            expected[edge.Source]=edge.Content;
        }
        if(expected.Count!=Summary.NfoCandidates||observation.Files.Count!=expected.Count)
            throw new InvalidDataException("United final external NFO coverage differs");
        foreach(var file in observation.Files)
        {
            cancel.ThrowIfCancellationRequested();
            if(file is null||!Hash(file.Key)||file.Content is not null&&!Hash(file.Content)||
               !expected.Remove(file.Key,out var content)||content!=file.Content)
                throw new InvalidDataException("United final external NFO coverage differs");
        }
        if(expected.Count!=0)throw new InvalidDataException("United final external NFO coverage differs");
    }
    internal static bool Hash(string? x)=>x is {Length:64}&&x.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal static SharedExternalInventory Build(SharedFamilyInventory family,IReadOnlyCollection<NativeNfoCandidate> candidates,
        IReadOnlyCollection<NfoObservedFile> files,IReadOnlyCollection<ProfileNfoObservation> profiles,
        LanguageContentEvidence language,IReadOnlyCollection<LanguageSourceRow> languageRows,string configuration,int nativeWithoutPath,
        CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();
        var scope=family.Scope;
        if(!scope.IsShared||scope.Server==Guid.Empty||!Hash(family.Fingerprint)||!Hash(configuration.ToLowerInvariant())||
           !Hash(language.Fingerprint)||language.Count!=languageRows.Count||languageRows.Count>Limit||
           candidates.Count>Limit||files.Count>Limit||profiles.Count is <1 or >4096||
           nativeWithoutPath<0||nativeWithoutPath>family.Nodes.Length)
            throw new InvalidDataException("Invalid shared external inventory");
        var nodes=family.Nodes.ToDictionary(x=>x.Id);
        var contents=new Dictionary<string,string?>(StringComparer.Ordinal);
        void AddFile(NfoObservedFile file)
        {
            if(!Hash(file.Key)||file.Content is not null&&!Hash(file.Content))throw new InvalidDataException("Invalid NFO source fingerprint");
            if(contents.TryGetValue(file.Key,out var old)&&old!=file.Content)throw new InvalidDataException("NFO content differs between observations");
            contents[file.Key]=file.Content;
            if(contents.Count>Limit)throw new InvalidDataException("NFO inventory budget exceeded");
        }
        foreach(var file in files){cancel.ThrowIfCancellationRequested();AddFile(file);}
        if(contents.Count!=files.Count)throw new InvalidDataException("Duplicate shared NFO source");
        var nativeKeys=contents.Keys.ToHashSet(StringComparer.Ordinal);
        var edges=new HashSet<SharedExternalEdge>();
        void Add(SharedExternalKind kind,string source,Guid root,string? content)
        {
            edges.Add(new(kind,source,root,content));
            if(edges.Count>Limit)throw new InvalidDataException("Shared external dependency budget exceeded");
        }
        var seenCandidates=new HashSet<NativeNfoCandidate>();
        foreach(var candidate in candidates)
        {
            cancel.ThrowIfCancellationRequested();
            if(!seenCandidates.Add(candidate)||!nodes.TryGetValue(candidate.Item,out var node)||
               !contents.TryGetValue(candidate.Key,out var content))throw new InvalidDataException("Invalid native NFO dependency");
            Add(SharedExternalKind.Nfo,candidate.Key,node.Root,content);
        }
        if(!seenCandidates.Select(x=>x.Key).ToHashSet(StringComparer.Ordinal).SetEquals(nativeKeys))
            throw new InvalidDataException("Unbound native NFO observation");
        var seenProfiles=new HashSet<Guid>();
        int profileFiles=0,folderChecks=0;
        var folderSources=new HashSet<string>(StringComparer.Ordinal);
        var unattributed=new HashSet<string>(StringComparer.Ordinal);
        foreach(var profile in profiles)
        {
            cancel.ThrowIfCancellationRequested();
            profileFiles=checked(profileFiles+profile.Files.Length);
            if(profileFiles>4*Limit||profile.Scope.Server!=scope.Server||profile.Scope.IsShared||!seenProfiles.Add(profile.Scope.Profile)||
               NfoContentObservation.Evidence(profile.Files,profile.Folders)!=profile.Evidence)
                throw new InvalidDataException("Invalid profile NFO observation");
            var checkedKeys=new HashSet<string>(StringComparer.Ordinal);
            foreach(var folder in profile.Folders??Array.Empty<FolderNfoCheck>())
            {
                cancel.ThrowIfCancellationRequested();
                if(++folderChecks>Limit)throw new InvalidDataException("Folder dependency budget exceeded");
                checkedKeys.Add(folder.TvKey);checkedKeys.Add(folder.MovieKey);
            }
            folderSources.UnionWith(checkedKeys);
            foreach(var file in profile.Files)
            {
                cancel.ThrowIfCancellationRequested();AddFile(file);
                if(!nativeKeys.Contains(file.Key))
                {
                    // A folder classifier is not a family-root dependency.
                    // Preserve conservative unknown-root handling even when
                    // its profile-specific classification provenance is known.
                    Add(SharedExternalKind.Nfo,file.Key,Guid.Empty,file.Content);
                    if(!checkedKeys.Contains(file.Key))unattributed.Add(file.Key);
                }
            }
        }
        var languages=new Dictionary<Guid,string>();
        foreach(var row in languageRows)
        {
            cancel.ThrowIfCancellationRequested();
            if(row.Id==Guid.Empty||!languages.TryAdd(row.Id,ProjectionRowCodec.Hash(JsonSerializer.Serialize(row))))
                throw new InvalidDataException("Invalid language source identity");
        }
        foreach(var node in family.Nodes)
        {
            cancel.ThrowIfCancellationRequested();
            Add(SharedExternalKind.Language,node.Id.ToString("N"),node.Root,languages.GetValueOrDefault(node.Id));
        }
        foreach(var (id,hash) in languages)
            if(!nodes.ContainsKey(id))Add(SharedExternalKind.Language,id.ToString("N"),Guid.Empty,hash);
        var ordered=edges.OrderBy(x=>x.Kind).ThenBy(x=>x.Source,StringComparer.Ordinal).ThenBy(x=>x.Root).ToArray();
        var nfo=ordered.Where(x=>x.Kind==SharedExternalKind.Nfo).ToArray();var lang=ordered.Where(x=>x.Kind==SharedExternalKind.Language).ToArray();
        var summary=new SharedExternalSummary(contents.Count,contents.Count(x=>x.Value is not null),nfo.Length,nfo.Count(x=>x.Root==Guid.Empty),
            language.Count,lang.Length,lang.Count(x=>x.Root==Guid.Empty),nativeWithoutPath,folderChecks,folderSources.Count,unattributed.Count);
        var fingerprint=ProjectionRowCodec.Hash(JsonSerializer.Serialize(new{version="mf-shared-external-v2",server=scope.S,
            family=family.Fingerprint,configuration=configuration.ToLowerInvariant(),language,summary,edges=ordered,
            folders=profiles.OrderBy(x=>x.Scope.Profile).Select(x=>new{profile=x.Scope.P,checks=(x.Folders??Array.Empty<FolderNfoCheck>()).OrderBy(f=>f.Folder)})}));
        return new(scope,family.Fingerprint,configuration.ToLowerInvariant(),language,profiles.OrderBy(x=>x.Scope.Profile).ToArray(),ordered,nativeWithoutPath,fingerprint,summary);
    }
}

internal sealed partial class EngineStore
{
    private const string SharedExternalStageDdl="""
CREATE TABLE IF NOT EXISTS united_preparation_external_state(
 server TEXT PRIMARY KEY, family_hash TEXT NOT NULL, fingerprint TEXT NOT NULL,
 journal_json TEXT NOT NULL, profiles_json TEXT NOT NULL, configuration_hash TEXT NOT NULL,
 language_hash TEXT NOT NULL, edge_count INTEGER NOT NULL, summary_json TEXT NOT NULL
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS united_preparation_external_map(
 server TEXT NOT NULL, kind INTEGER NOT NULL, source_key TEXT NOT NULL,
 root_id TEXT NOT NULL, content_hash TEXT,
 PRIMARY KEY(server,kind,source_key,root_id),
 FOREIGN KEY(server) REFERENCES united_preparation_external_state(server) ON DELETE CASCADE
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS united_preparation_folder_nfo(
 server TEXT NOT NULL, profile TEXT NOT NULL, folder_id TEXT NOT NULL,
 tv_key TEXT NOT NULL, movie_key TEXT NOT NULL, media_type TEXT NOT NULL,
 PRIMARY KEY(server,profile,folder_id),
 FOREIGN KEY(server) REFERENCES united_preparation_external_state(server) ON DELETE CASCADE,
 FOREIGN KEY(server,profile) REFERENCES profiles(server,profile) ON DELETE CASCADE
) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS united_preparation_folder_tv ON united_preparation_folder_nfo(server,tv_key);
CREATE INDEX IF NOT EXISTS united_preparation_folder_movie ON united_preparation_folder_nfo(server,movie_key);
""";
    internal static SharedExternalSummary StageSharedExternalInventory(SqliteConnection db,SqliteTransaction tx,
        SharedExternalInventory inventory,State expected,IReadOnlyDictionary<Guid,string> profiles,
        CancellationToken cancel,Func<bool> stillCurrent)
    {
        cancel.ThrowIfCancellationRequested();
        var scope=inventory.Scope;
        if(!scope.IsShared||expected.Prepared||!expected.Gap||!stillCurrent()||Read(db,tx,scope)!=expected||
           !inventory.Profiles.Select(x=>x.Scope.Profile).ToHashSet().SetEquals(profiles.Keys))
            throw new InvalidDataException("Shared external preparation superseded");
        using(var c=Command(db,tx,"SELECT fingerprint FROM united_preparation_family_state WHERE server=$s",("$s",scope.S)))
            if(c.ExecuteScalar() is not string family||family!=inventory.FamilyFingerprint)
                throw new InvalidDataException("Shared external family baseline differs");
        var receiptHashes=new Dictionary<Guid,string>();
        foreach(var profile in inventory.Profiles)
        {
            cancel.ThrowIfCancellationRequested();
            var receipt=ReadMatchingPreparationReceipt(db,tx,profile.Scope);
            if(receipt is null||receipt.Revision!=profiles[profile.Scope.Profile]||receipt.Journal.Shared!=expected)
                throw new InvalidDataException("Shared external profile receipt superseded");
            bool Match(PreparationSourceKind kind,int count,string hash)
            {
                var source=receipt.Sources.Single(x=>x.Kind==kind);return source.Records==count&&source.Fingerprint==hash;
            }
            if(NfoContentObservation.Evidence(profile.Files,profile.Folders)!=profile.Evidence||
               !Match(PreparationSourceKind.Nfo,profile.Evidence.Candidates,profile.Evidence.Fingerprint)||
               !Match(PreparationSourceKind.Language,inventory.Language.Count,inventory.Language.Fingerprint)||
               !Match(PreparationSourceKind.Configuration,1,inventory.Configuration))
                throw new InvalidDataException("Shared external observations differ from profile receipt");
            receiptHashes.Add(profile.Scope.Profile,ReceiptDigest(JsonSerializer.Serialize(receipt)));
        }
        Run(db,tx,SharedExternalStageDdl);
        Run(db,tx,"DELETE FROM united_preparation_external_map WHERE server=$s",("$s",scope.S));
        Run(db,tx,"DELETE FROM united_preparation_folder_nfo WHERE server=$s",("$s",scope.S));
        Run(db,tx,"INSERT INTO united_preparation_external_state(server,family_hash,fingerprint,journal_json,profiles_json,configuration_hash,language_hash,edge_count,summary_json) VALUES($s,$family,$hash,$j,$p,$c,$l,$n,$summary) ON CONFLICT(server) DO UPDATE SET family_hash=excluded.family_hash,fingerprint=excluded.fingerprint,journal_json=excluded.journal_json,profiles_json=excluded.profiles_json,configuration_hash=excluded.configuration_hash,language_hash=excluded.language_hash,edge_count=excluded.edge_count,summary_json=excluded.summary_json",
            ("$s",scope.S),("$family",inventory.FamilyFingerprint),("$hash",inventory.Fingerprint),("$j",JsonSerializer.Serialize(expected)),
            ("$p",JsonSerializer.Serialize(receiptHashes.OrderBy(x=>x.Key))),("$c",inventory.Configuration),("$l",inventory.Language.Fingerprint),
            ("$n",inventory.Edges.Length),("$summary",JsonSerializer.Serialize(inventory.Summary)));
        using(var insert=Command(db,tx,"INSERT INTO united_preparation_external_map(server,kind,source_key,root_id,content_hash) VALUES($s,$k,$id,$r,$h)",
            ("$s",scope.S),("$k",0),("$id",""),("$r",""),("$h","")))
            foreach(var edge in inventory.Edges)
            {
                cancel.ThrowIfCancellationRequested();
                insert.Parameters["$k"].Value=(int)edge.Kind;insert.Parameters["$id"].Value=edge.Source;
                insert.Parameters["$r"].Value=edge.Root.ToString("N");insert.Parameters["$h"].Value=(object?)edge.Content??DBNull.Value;insert.ExecuteNonQuery();
            }
        using(var insert=Command(db,tx,"INSERT INTO united_preparation_folder_nfo(server,profile,folder_id,tv_key,movie_key,media_type) VALUES($s,$p,$id,$tv,$movie,$type)",
            ("$s",scope.S),("$p",""),("$id",""),("$tv",""),("$movie",""),("$type","")))
            foreach(var profile in inventory.Profiles)
                foreach(var folder in profile.Folders??Array.Empty<FolderNfoCheck>())
                {
                    cancel.ThrowIfCancellationRequested();
                    insert.Parameters["$p"].Value=profile.Scope.P;insert.Parameters["$id"].Value=folder.Folder.ToString("N");
                    insert.Parameters["$tv"].Value=folder.TvKey;insert.Parameters["$movie"].Value=folder.MovieKey;insert.Parameters["$type"].Value=folder.Type;
                    insert.ExecuteNonQuery();
                }
        if(!stillCurrent()||Read(db,tx,scope)!=expected)throw new InvalidDataException("Shared external preparation superseded");
        return inventory.Summary;
    }
}
