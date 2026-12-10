using System.Text.Json;
using System.Text.Json.Nodes;
namespace MisioFlix.United.Development;
internal static class StartupAccessInputTests
{
    internal static void Run()
    {
        var scope=new Scope(Guid.NewGuid(),Guid.NewGuid());var root=Guid.NewGuid();var episode=Guid.NewGuid();
        void Check(bool yes,string label){if(!yes)throw new Exception("Startup access input: "+label);Console.WriteLine("PASS startup access input: "+label);}
        JsonElement User(bool admin=true,bool disabled=false,bool playback=true,Guid? id=null)
            =>JsonSerializer.SerializeToElement(new{Id=id??scope.Profile,Policy=new{IsAdministrator=admin,IsDisabled=disabled,EnableMediaPlayback=playback}});
        Check(StartupAccessInput.EligibleAdministrator(User(),scope.Profile),"same enabled administrator with playback");
        Check(!StartupAccessInput.EligibleAdministrator(User(admin:false),scope.Profile),"ordinary user cannot enter experimental admin path");
        Check(!StartupAccessInput.EligibleAdministrator(User(disabled:true),scope.Profile),"disabled admin refused");
        Check(!StartupAccessInput.EligibleAdministrator(User(playback:false),scope.Profile),"no playback permission refused");
        Check(!StartupAccessInput.EligibleAdministrator(User(id:Guid.NewGuid()),scope.Profile),"cross-profile identity refused");
        Check(!StartupAccessInput.EligibleAdministrator(JsonSerializer.SerializeToElement(new{Id=scope.Profile}),scope.Profile),"missing policy refused");
        JsonElement Live(bool admin=false,bool disabled=false,bool playback=true,bool all=true,int? rating=null,
            string[]? tags=null,string[]? allowed=null,string[]? unrated=null,string[]? schedules=null,
            string[]? blocked=null,string[]? excluded=null,Guid? id=null)
            =>JsonSerializer.SerializeToElement(new{Id=id??scope.Profile,Policy=new{IsAdministrator=admin,
                IsDisabled=disabled,EnableMediaPlayback=playback,EnableAllFolders=all,MaxParentalRating=rating,
                BlockedTags=tags??[],AllowedTags=allowed??[],BlockUnratedItems=unrated??[],
                AccessSchedules=schedules??[],BlockedMediaFolders=blocked??[],ExcludedFolders=excluded??[]}});
        Check(StartupAccessInput.EligibleUnrestrictedUser(Live(),scope.Profile),"ordinary unrestricted user eligible");
        Check(StartupAccessInput.EligibleUnrestrictedUser(Live(admin:true),scope.Profile),"unrestricted administrator eligible");
        Check(!StartupAccessInput.EligibleUnrestrictedUser(Live(disabled:true),scope.Profile),"disabled ordinary user refused");
        Check(!StartupAccessInput.EligibleUnrestrictedUser(Live(playback:false),scope.Profile),"no playback refused");
        Check(!StartupAccessInput.EligibleUnrestrictedUser(Live(all:false),scope.Profile),"restricted folders refused");
        Check(!StartupAccessInput.EligibleUnrestrictedUser(Live(rating:12),scope.Profile),"parental rating refused");
        Check(!StartupAccessInput.EligibleUnrestrictedUser(Live(tags:["hidden"]),scope.Profile),"blocked tags refused");
        Check(!StartupAccessInput.EligibleUnrestrictedUser(Live(allowed:["safe"]),scope.Profile),"allowed tags refused");
        Check(!StartupAccessInput.EligibleUnrestrictedUser(Live(unrated:["Movie"]),scope.Profile),"unrated restriction refused");
        Check(!StartupAccessInput.EligibleUnrestrictedUser(Live(schedules:["night"]),scope.Profile),"schedule restriction refused");
        Check(!StartupAccessInput.EligibleUnrestrictedUser(Live(blocked:["folder"]),scope.Profile),"blocked folders refused");
        Check(!StartupAccessInput.EligibleUnrestrictedUser(Live(excluded:["folder"]),scope.Profile),"excluded folders refused");
        Check(!StartupAccessInput.EligibleUnrestrictedUser(Live(id:Guid.NewGuid()),scope.Profile),"foreign user refused");
        Check(!StartupAccessInput.EligibleUnrestrictedUser(User(admin:false),scope.Profile),"missing folder policy refused");
        var metadata=JsonSerializer.Serialize(new{server=scope.S,profile=scope.P,malAccount=123,
            languageRevision="fixture",libraries=Array.Empty<object>(),carouselRules=new{},malConnection=new{connected=true,username="fixture",malUserId=123},
            resumeItems=new[]{new{id=episode.ToString("N"),catalog_id=root.ToString("N"),resume_type="Episode"}},resumeHasMore=true});
        var media=JsonSerializer.Serialize(new{id=root.ToString("N"),type="Series",nativeType="Series",collection_ids=Array.Empty<string>(),
            card=new{title="fixture",memberCollectionCount=0},localWatch=new{nextItem=episode.ToString("N")}});
        var candidate=new ProjectionStartup(scope,new string('a',64),123,metadata,[new(root,media)],false);
        var header=StartupAccessInput.VerificationHeader(candidate);
        Check(header is not null,"bounded verification baseline created");
        using(var doc=JsonDocument.Parse(header!))
        {
            var h=doc.RootElement;
            Check(h.GetProperty("resume").GetProperty("items")[0].GetProperty("id").GetString()==episode.ToString("N")&&
                h.GetProperty("resume").GetProperty("hidden").GetArrayLength()==0&&
                h.GetProperty("pendingMal").GetProperty("items").GetArrayLength()==0&&!h.TryGetProperty("resumeItems",out _),
                "only delivered resume entries forwarded to existing verifier");
        }
        Check(StartupAccessInput.VerificationHeader(candidate with {Scope=new(scope.Server,Guid.NewGuid())}) is null,"foreign metadata refused");
        Check(StartupAccessInput.VerificationHeader(candidate with {MalAccount=456}) is null,"account mismatch refused");
        Check(StartupAccessInput.VerificationHeader(candidate with {ResumeRows=[]}) is null,"missing root refused");
        Check(StartupAccessInput.VerificationHeader(candidate with {ResumeRows=[new(Guid.NewGuid(),media)]}) is null,"wrong resume root refused");
        var n=JsonNode.Parse(media)!.AsObject();n["collection_ids"]=JsonSerializer.SerializeToNode(new[]{Guid.NewGuid().ToString("N")});
        Check(StartupAccessInput.VerificationHeader(candidate with {ResumeRows=[new(root,n.ToJsonString())]}) is null,"out-of-slice collection refused");
        n["collection_ids"]=new JsonArray();n["card"]!["memberCollectionCount"]=2;
        Check(StartupAccessInput.VerificationHeader(candidate with {ResumeRows=[new(root,n.ToJsonString())]}) is null,"collection badge refused until dependencies verified");
        n["card"]!["memberCollectionCount"]=0;n["cardVariants"]=JsonSerializer.SerializeToNode(new{anime=new{memberCollectionName="hidden box"}});
        Check(StartupAccessInput.VerificationHeader(candidate with {ResumeRows=[new(root,n.ToJsonString())]}) is null,"variant badge refused");
        n.Remove("cardVariants");n.Remove("nativeType");
        Check(StartupAccessInput.VerificationHeader(candidate with {ResumeRows=[new(root,n.ToJsonString())]}) is null,"missing native type refused");
        var library=Guid.NewGuid();var foreign=Guid.NewGuid();
        var meta=JsonNode.Parse(metadata)!.AsObject();
        meta["libraries"]=JsonSerializer.SerializeToNode(new[]{new{id=library.ToString("N")}});
        meta["legacyLibraries"]=JsonSerializer.SerializeToNode(new[]{library.ToString("N")});
        var bounded=JsonNode.Parse(media)!.AsObject();
        bounded["library_ids"]=JsonSerializer.SerializeToNode(new[]{library.ToString("N")});
        ProjectionStartup Bounded()=>candidate with {MetadataJson=meta.ToJsonString(),ResumeRows=[new(root,bounded.ToJsonString())]};
        Check(StartupAccessInput.VisibleLibraryReferences(Bounded()),"known library references accepted");
        bounded["library_ids"]=JsonSerializer.SerializeToNode(new[]{foreign.ToString("N")});
        Check(!StartupAccessInput.VisibleLibraryReferences(Bounded()),"foreign row library refused");
        bounded["library_ids"]=new JsonArray();
        Check(!StartupAccessInput.VisibleLibraryReferences(Bounded()),"unscoped row refused");
        bounded["library_ids"]=JsonSerializer.SerializeToNode(new[]{library.ToString("N")});
        meta["legacyLibraries"]=JsonSerializer.SerializeToNode(new[]{foreign.ToString("N")});
        Check(!StartupAccessInput.VisibleLibraryReferences(Bounded()),"foreign legacy library refused");
        meta["legacyLibraries"]=new JsonArray();
        bounded["member_ids"]=JsonSerializer.SerializeToNode(new[]{foreign.ToString("N")});
        Check(!StartupAccessInput.VisibleLibraryReferences(Bounded()),"unverified member refused");
        bounded.Remove("member_ids");
        meta["libraries"]=JsonSerializer.SerializeToNode(new[]{new{id=library.ToString("N")},new{id=library.ToString("N")}});
        Check(!StartupAccessInput.VisibleLibraryReferences(Bounded()),"duplicate library refused");
        Console.WriteLine("All C# startup access input tests passed.");
        var genre="genre:[[\"action\"],false,true,[],[]]";
        var custom="custom:"+Guid.NewGuid().ToString("N");
        var pageMeta=JsonNode.Parse(metadata)!.AsObject();
        pageMeta["libraries"]=JsonSerializer.SerializeToNode(new[]{new{id=library.ToString("N"),category="series"}});
        pageMeta["legacyLibraries"]=new JsonArray();
        pageMeta["carouselRules"]=JsonSerializer.SerializeToNode(new{genreOrder=new[]{genre},genreLanguages=new Dictionary<string,string[]>{{genre,["pl_audio"]}},
            customCarousels=new[]{new{key=custom,libraries=new[]{library.ToString("N")}}}});
        var pageRow=JsonNode.Parse(media)!.AsObject();
        pageRow["library_ids"]=JsonSerializer.SerializeToNode(new[]{library.ToString("N")});
        pageRow["shelf_ids"]=JsonSerializer.SerializeToNode(new[]{library.ToString("N")});
        pageRow["card"]!["id"]=root.ToString("N");
        pageRow["card"]!["serverId"]=scope.Server.ToString("N");
        pageRow["history"]=JsonSerializer.SerializeToNode(new{id=root.ToString("N"),libraryIds=new[]{library.ToString("N")}});
        pageRow["localWatch"]!["rootId"]=root.ToString("N");
        pageRow["flags"]=JsonSerializer.SerializeToNode(new{id=root.ToString("N")});
        string libraryKey="library:"+library.ToString("N");
        string? Page(string? key=null,bool empty=false)=>StartupAccessInput.PageVerificationHeader(scope,123,pageMeta.ToJsonString(),
            empty?[]:[new(root,pageRow.ToJsonString())],key);
        Check(Page() is not null,"bounded explicit roots accepted");
        Check(Page(libraryKey) is not null,"known library page accepted");
        Check(Page(libraryKey,true) is not null,"known empty library page accepted");
        Check(Page("library:"+foreign.ToString("N"),true) is null,"foreign empty library refused");
        Check(Page("library:collections",true) is null,"global collection view not yet supported");
        Check(Page(genre) is not null&&Page("genre-lang:"+genre) is not null,"saved genre and language views accepted");
        Check(Page(custom,true) is not null,"saved empty custom view accepted");
        Check(Page("custom:"+foreign.ToString("N"),true) is null,"unknown custom view refused even empty");
        Check(Page("genre:[[\"unknown\"],false,true,[],[]]",true) is null,"unknown genre refused even empty");
        pageMeta["legacyLibraries"]=JsonSerializer.SerializeToNode(new[]{library.ToString("N")});
        Check(Page(libraryKey,true) is null,"legacy library refused");
        pageMeta["legacyLibraries"]=new JsonArray();
        pageRow["shelf_ids"]=new JsonArray();
        Check(Page(libraryKey) is null,"missing requested shelf edge refused");
        pageRow["shelf_ids"]=JsonSerializer.SerializeToNode(new[]{foreign.ToString("N")});
        Check(Page() is null,"foreign shelf edge refused");
        pageRow["shelf_ids"]=JsonSerializer.SerializeToNode(new[]{library.ToString("N")});
        pageRow["collection_ids"]=JsonSerializer.SerializeToNode(new[]{foreign.ToString("N")});
        Check(Page() is null,"collection dependency refused");
        pageRow["collection_ids"]=new JsonArray();
        pageRow["card"]!["memberCollectionCount"]=1;
        Check(Page() is null,"collection badge refused");
        pageRow["card"]!["memberCollectionCount"]=0;
        pageRow["card"]!["id"]=foreign.ToString("N");
        Check(Page() is null,"foreign card identity refused");
        pageRow["card"]!["id"]=root.ToString("N");
        pageRow["card"]!["serverId"]=foreign.ToString("N");
        Check(Page() is null,"foreign card server refused");
        pageRow["card"]!["serverId"]=scope.Server.ToString("N");
        pageRow["history"]!["libraryIds"]=JsonSerializer.SerializeToNode(new[]{foreign.ToString("N")});
        Check(Page() is null,"foreign production history libraryIds refused");
        pageRow["history"]!["libraryIds"]=JsonSerializer.SerializeToNode(new[]{library.ToString("N")});
        pageRow["localWatch"]!["rootId"]=foreign.ToString("N");
        Check(Page() is null,"foreign local watch root refused");
        pageRow["localWatch"]!["rootId"]=root.ToString("N");
        pageRow["flags"]!["id"]=foreign.ToString("N");
        Check(Page() is null,"foreign language flags refused");
        pageRow["flags"]!["id"]=root.ToString("N");
        pageRow["type"]="Season";
        Check(Page() is null,"season requires separate parent closure");
        pageRow["type"]="Series";
        pageMeta["malAccount"]=456;
        Check(Page() is null,"foreign account context refused");
        pageMeta["malAccount"]=123;pageMeta["profile"]=foreign.ToString("N");
        Check(Page() is null,"foreign scope context refused");
        pageMeta["profile"]=scope.P;
        pageMeta["libraries"]=JsonSerializer.SerializeToNode(new[]{new{id=library.ToString("N"),category="series"},
            new{id=foreign.ToString("N"),category="collections"}});
        var season=Guid.NewGuid();var box=Guid.NewGuid();
        var seasonRow=JsonSerializer.SerializeToNode(new{id=season.ToString("N"),type="Season",nativeType="Season",
            parent_series_id=root.ToString("N"),library_ids=new[]{library.ToString("N")},shelf_ids=Array.Empty<string>(),
            localWatch=new{id=season.ToString("N"),rootId=root.ToString("N")}})!.AsObject();
        var boxRow=JsonSerializer.SerializeToNode(new{id=box.ToString("N"),type="BoxSet",nativeType="BoxSet",
            library_ids=new[]{foreign.ToString("N")},shelf_ids=new[]{foreign.ToString("N")},member_ids=new[]{root.ToString("N")},
            card=new{id=box.ToString("N"),serverId=scope.S,collectionCount=1}})!.AsObject();
        pageRow["collection_ids"]=JsonSerializer.SerializeToNode(new[]{box.ToString("N")});
        pageRow["card"]!["memberCollectionCount"]=1;
        pageRow["card"]!["memberCollectionName"]="Fixture";
        ReadProjectionRow Root()=>new(root,pageRow.ToJsonString());
        ReadProjectionRow Season()=>new(season,seasonRow.ToJsonString());
        ReadProjectionRow Box()=>new(box,boxRow.ToJsonString());
        string? Graph(ReadProjectionRow[] requested,ReadProjectionRow[] closure,string? key=null)
            =>StartupAccessInput.PageVerificationHeader(scope,123,pageMeta.ToJsonString(),requested,key,closure);
        Check(Graph([Season()],[Season(),Root(),Box()]) is not null,"season parent and collection closure accepted");
        Check(Graph([Root()],[Root(),Box()]) is not null,"reciprocal collection and badge closure accepted");
        Check(Graph([Box()],[Box(),Root()],"library:collections") is not null,"global collection page accepted");
        Check(Graph([Box()],[Box(),Root()],"library:"+foreign.ToString("N")) is not null,"native collection page accepted");
        Check(Graph([],[],"library:collections") is not null,"known empty collection view accepted");
        Check(Graph([Season()],[Season()]) is null,"missing season parent refused");
        Check(Graph([Root()],[Root()]) is null,"missing collection refused");
        Check(Graph([Root()],[Root(),Box(),Season()]) is null,"unreachable extra row refused");
        Check(Graph([Root()],[Root(),Box(),Box()]) is null,"duplicate dependency refused");
        boxRow["member_ids"]=new JsonArray();
        Check(Graph([Root()],[Root(),Box()]) is null,"nonreciprocal box edge refused");
        boxRow["member_ids"]=JsonSerializer.SerializeToNode(new[]{root.ToString("N")});
        seasonRow["localWatch"]!["rootId"]=foreign.ToString("N");
        Check(Graph([Season()],[Season(),Root(),Box()]) is null,"foreign season watch root refused");
        seasonRow["localWatch"]!["rootId"]=root.ToString("N");
        seasonRow["parent_series_id"]=box.ToString("N");
        Check(Graph([Season()],[Season(),Root(),Box()]) is null,"nonseries season parent refused");
        Console.WriteLine("All C# bounded page access input tests passed.");
        JsonElement Restricted(bool all=false,bool admin=false,bool disabled=false,bool playback=true,
            int? rating=null,string[]? tags=null,string[]? allowedTags=null,string[]? schedule=null,
            string[]? folders=null,string[]? blocked=null,string[]? unrated=null,string[]? excluded=null,Guid? user=null)
            =>JsonSerializer.SerializeToElement(new{Id=user??scope.Profile,Policy=new{IsAdministrator=admin,
                IsDisabled=disabled,EnableMediaPlayback=playback,EnableAllFolders=all,MaxParentalRating=rating,
                EnabledFolders=folders??[library.ToString("D")],BlockedTags=tags??[],AllowedTags=allowedTags??[],
                AccessSchedules=schedule??[],BlockedMediaFolders=blocked??[],BlockUnratedItems=unrated??[],ExcludedFolders=excluded??[]}});
        var grants=StartupAccessInput.RestrictedFolders(Restricted(),scope.Profile);
        Check(grants is not null&&grants.SetEquals([library.ToString("N")]),"folder-only restriction normalized");
        Check(StartupAccessInput.RestrictedFolders(Restricted(all:true),scope.Profile) is null,"all-folders not restricted mode");
        Check(StartupAccessInput.RestrictedFolders(Restricted(admin:true),scope.Profile) is null,"restricted admin declined");
        Check(StartupAccessInput.RestrictedFolders(Restricted(disabled:true),scope.Profile) is null,"restricted disabled refused");
        Check(StartupAccessInput.RestrictedFolders(Restricted(playback:false),scope.Profile) is null,"restricted playback denied");
        Check(StartupAccessInput.RestrictedFolders(Restricted(rating:12),scope.Profile) is null,"rating restrictions deferred");
        Check(StartupAccessInput.RestrictedFolders(Restricted(tags:["blocked"]),scope.Profile) is null,"blocked tags deferred");
        Check(StartupAccessInput.RestrictedFolders(Restricted(allowedTags:["safe"]),scope.Profile) is null,"allowed tags deferred");
        Check(StartupAccessInput.RestrictedFolders(Restricted(schedule:["night"]),scope.Profile) is null,"schedule deferred");
        Check(StartupAccessInput.RestrictedFolders(Restricted(blocked:["folder"]),scope.Profile) is null,"blocked media folders deferred");
        Check(StartupAccessInput.RestrictedFolders(Restricted(unrated:["Movie"]),scope.Profile) is null,"unrated policy deferred");
        Check(StartupAccessInput.RestrictedFolders(Restricted(excluded:["folder"]),scope.Profile) is null,"excluded folders deferred");
        Check(StartupAccessInput.RestrictedFolders(Restricted(folders:[]),scope.Profile) is null,"empty grant denied");
        Check(StartupAccessInput.RestrictedFolders(Restricted(folders:["not-a-guid"]),scope.Profile) is null,"malformed grant denied");
        Check(StartupAccessInput.RestrictedFolders(Restricted(folders:[library.ToString("N"),library.ToString("D")]),scope.Profile) is null,"duplicate grant denied");
        Check(StartupAccessInput.RestrictedFolders(Restricted(user:foreign),scope.Profile) is null,"foreign restricted user denied");
        var movie=Guid.NewGuid();
        var movieRow=JsonSerializer.SerializeToNode(new{id=movie.ToString("N"),type="Movie",nativeType="Movie",anime=false,
            library_ids=new[]{library.ToString("N")},shelf_ids=new[]{library.ToString("N")},collection_ids=Array.Empty<string>(),
            card=new{id=movie.ToString("N"),type="Movie",anime=false,serverId=scope.S},
            facts=new{id=movie.ToString("N"),type="Movie",anime=false,library_ids=new[]{library.ToString("N")}},
            history=new{id=movie.ToString("N"),type="Movie",anime=false,libraryIds=new[]{library.ToString("N")}},
            watch=new{anime=false},localWatch=new{id=movie.ToString("N"),rootId=movie.ToString("N")}})!.AsObject();
        ReadProjectionRow Movie()=>new(movie,movieRow.ToJsonString());
        bool RestrictedRead(string? key=null)=>StartupAccessInput.RestrictedMovieRows([Movie()],[Movie()],grants!,key);
        Check(RestrictedRead(),"standalone native movie eligible");
        Check(!RestrictedRead("library:"+library.ToString("N")),"restricted pagination deferred");
        Check(!StartupAccessInput.RestrictedMovieRows([Movie()],[Movie(),Root()],grants!,null),"extra dependency refused");
        movieRow["library_ids"]=JsonSerializer.SerializeToNode(new[]{foreign.ToString("N")});
        Check(!RestrictedRead(),"movie in ungranted folder refused");
        movieRow["library_ids"]=JsonSerializer.SerializeToNode(new[]{library.ToString("N")});
        movieRow["facts"]!["library_ids"]=JsonSerializer.SerializeToNode(new[]{foreign.ToString("N")});
        Check(!RestrictedRead(),"foreign facts membership refused");
        movieRow["facts"]!["library_ids"]=JsonSerializer.SerializeToNode(new[]{library.ToString("N")});
        movieRow["card"]!["episodes"]=5;
        Check(!RestrictedRead(),"derived episode count refused");
        movieRow["card"]!.AsObject().Remove("episodes");
        movieRow["collection_ids"]=JsonSerializer.SerializeToNode(new[]{box.ToString("N")});
        Check(!RestrictedRead(),"collection relation refused");
        movieRow["collection_ids"]=new JsonArray();
        movieRow["localWatch"]!["nextItem"]=foreign.ToString("N");
        Check(!RestrictedRead(),"foreign native next item refused");
        movieRow["localWatch"]!.AsObject().Remove("nextItem");
        movieRow["anime"]=true;
        Check(!RestrictedRead(),"anime aggregate deferred");
        movieRow["anime"]=false;movieRow["nativeType"]="Folder";
        Check(!RestrictedRead(),"folder surrogate deferred");
        movieRow["nativeType"]="Movie";movieRow["type"]="Series";
        Check(!RestrictedRead(),"series aggregate deferred");
        movieRow["type"]="Movie";
        movieRow["facts"]!.AsObject().Remove("library_ids");
        Check(RestrictedRead(),"production facts without library_ids accepted");
        Console.WriteLine("All C# restricted movie access input tests passed.");
        var familyGrants=new HashSet<string>{library.ToString("N"),foreign.ToString("N")};
        pageRow["card"]!["type"]="Series";
        pageRow["history"]!["type"]="Series";
        boxRow["card"]!["type"]="BoxSet";
        seasonRow["parent_series_id"]=root.ToString("N");
        bool Family(ReadProjectionRow[] requested,ReadProjectionRow[] closure,string? key=null)
            =>StartupAccessInput.RestrictedFamilyRows(requested,closure,familyGrants,key);
        Check(Family([Season()],[Season(),Root(),Box()]),"restricted native season closure eligible");
        Check(Family([Box()],[Box(),Root()]),"restricted collection closure eligible");
        Check(!Family([Box()],[Box(),Root()],"library:collections"),"restricted collection view deferred");
        Check(!StartupAccessInput.RestrictedFamilyRows([Box()],[Box(),Root()],grants!,null),"ungranted collection library refused");
        pageRow["anime"]=true;pageRow["card"]!["anime"]=true;
        Check(Family([Root()],[Root(),Box()]),"native anime eligible for full family proof");
        pageRow["nativeType"]="Folder";
        Check(!Family([Root()],[Root(),Box()]),"folder surrogate family refused");
        pageRow["nativeType"]="Series";
        pageRow["season_count"]=1;pageRow["episode_count"]=12;
        pageRow["card"]!["seasons"]=1;pageRow["card"]!["episodes"]=12;
        pageRow["facts"]=JsonSerializer.SerializeToNode(new{id=root.ToString("N"),type="Series",season_count=1,episode_count=12,remaining=6});
        bool Counts(JsonNode row,int s,int e,int m)=>StartupAccessInput.RestrictedCounts(JsonSerializer.SerializeToElement(row),s,e,m);
        Check(Counts(pageRow,1,12,0),"exact family counts accepted");
        Check(!Counts(pageRow,1,11,0),"hidden or removed episode count refused");
        pageRow["facts"]!["remaining"]=13;
        Check(!Counts(pageRow,1,12,0),"remaining cannot exceed visible episodes");
        pageRow["facts"]!["remaining"]=6;
        pageRow["card"]!["episodes"]=13;
        Check(!Counts(pageRow,1,12,0),"card count mismatch refused");
        pageRow["card"]!["episodes"]=12;
        seasonRow["episode_count"]=12;
        Check(Counts(seasonRow,0,12,0)&&!Counts(seasonRow,0,11,0),"season counts checked independently");
        Check(Counts(boxRow,0,0,1)&&!Counts(boxRow,0,0,2),"collection count checked independently");
        Check(StartupAccessInput.SameFamilyMembers([root,season],[season,root]),"exact family identities independent of order");
        Check(!StartupAccessInput.SameFamilyMembers([root,season],[root,foreign]),"same-size substituted child refused");
        Check(!StartupAccessInput.SameFamilyMembers([root,season],[root,root]),"duplicate child refused");
        Check(!StartupAccessInput.SameFamilyMembers([root],[root,season]),"extra child refused");
        var large=Enumerable.Range(0,StartupAccessInput.RestrictedFamilyMemberLimit+1).Select(_=>Guid.NewGuid()).ToArray();
        Check(!StartupAccessInput.SameFamilyMembers(large,large),"family inventory cap enforced");
        Console.WriteLine("All C# restricted family access input tests passed.");
        var visible=new[]{library.ToString("N"),foreign.ToString("N")};
        StartupAccessInput.ContentRestrictions? Content(JsonElement user)=>StartupAccessInput.RestrictedContentPolicy(user,scope.Profile);
        JsonElement Change(JsonElement user,string field,object? value)
        {
            var n=JsonNode.Parse(user.GetRawText())!.AsObject();
            n["Policy"]![field]=JsonSerializer.SerializeToNode(value);
            return JsonSerializer.SerializeToElement(n);
        }
        Check(Content(Restricted()) is null,"plain folder restrictions retain original mode");
        var age=Content(Restricted(all:true,rating:12));
        Check(age is not null&&age.GrantedFolders(visible)!.SetEquals(visible),"age restricted all-folder policy uses live views");
        var tagged=Content(Restricted(tags:["blocked"],allowedTags:["safe"]));
        Check(tagged is not null&&tagged.GrantedFolders(visible)!.SetEquals([library.ToString("N")]),"combined tag and library restriction");
        Check(Content(Restricted(unrated:["Movie"])) is not null,"unrated restriction recognized");
        Check(Content(Restricted(admin:true,rating:12)) is null&&Content(Restricted(disabled:true,rating:12)) is null&&
            Content(Restricted(playback:false,rating:12)) is null,"content mode requires active non-admin playback");
        Check(Content(Restricted(rating:-1)) is null,"malformed rating rejected");
        Check(Content(Change(Restricted(all:true),"MaxParentalRating","12")) is null,"string rating rejected");
        foreach(var name in new[]{"MaxParentalAgeRating","MaxParentalSubRating"})
        {
            var user=Change(Restricted(all:true),name,12);
            Check(Content(user) is not null&&!StartupAccessInput.EligibleUnrestrictedUser(user,scope.Profile),"additional rating field "+name+" is restricted");
            Check(StartupAccessInput.RestrictedFolders(Change(Restricted(),name,12),scope.Profile) is null,"folder-only gate rejects "+name);
        }
        var excluded=Content(Restricted(all:true,blocked:[foreign.ToString("D")]));
        Check(excluded is not null&&excluded.GrantedFolders(visible)!.SetEquals([library.ToString("N")]),"blocked folder removed from live grants");
        var exclusion=Content(Restricted(all:true,excluded:[foreign.ToString("N")]));
        Check(exclusion is not null&&exclusion.GrantedFolders(visible)!.SetEquals([library.ToString("N")]),"explicit exclusion removed");
        Check(Content(Restricted(blocked:["invalid"])) is null,"malformed exclusion rejected");
        Check(Content(Restricted(rating:12,folders:[])) is null,"no explicit folder grant refused");
        Check(age!.GrantedFolders([visible[0],visible[0]]) is null&&age.GrantedFolders(["invalid"]) is null,"malformed or duplicate live registry refused");
        Check(exclusion!.GrantedFolders([visible[1]]) is null,"no remaining visible grant refused");
        var scheduled=Change(Restricted(all:true),"AccessSchedules",new[]{new{DayOfWeek="Monday",StartHour=8,EndHour=20}});
        Check(Content(scheduled) is not null,"schedule shape recognized without local time emulation");
        Check(Content(Restricted(schedule:["night"])) is null,"malformed schedule refused");
        Check(Content(Change(scheduled,"AccessSchedules",new[]{new{DayOfWeek="Monday",StartHour=-1,EndHour=20}})) is null,"invalid schedule hour refused");
        Check(Content(Restricted(tags:[" "])) is null,"empty tag refused");
        Check(Content(Restricted(rating:12,user:foreign)) is null,"foreign content policy refused");
        bool ContentRead(bool pending=false,string? key=null)=>StartupAccessInput.ContentRestrictedMovieRows([Movie()],[Movie()],grants!,key,pending);
        Check(ContentRead(),"content restricted standalone movie candidate");
        Check(!ContentRead(pending:true),"pending content projection refused");
        Check(!ContentRead(key:"library:"+library.ToString("N")),"content restricted pagination deferred");
        movieRow["remaining"]=1;
        Check(!ContentRead(),"unexpected derived remainder refused");
        movieRow.AsObject().Remove("remaining");
        movieRow["anime"]=true;
        Check(!ContentRead(),"anime aggregate remains deferred under parental policy");
        movieRow["anime"]=false;
        Check(!StartupAccessInput.ContentRestrictedMovieRows([Root()],[Root(),Box()],familyGrants,null,false),"content restricted family remains deferred");
        Console.WriteLine("All C# content restricted access input tests passed.");
        var metadataOnly=JsonNode.Parse(pageMeta.ToJsonString())!.AsObject();
        metadataOnly.Remove("resumeItems");metadataOnly.Remove("resumeHasMore");
        var metadataGrants=new HashSet<string>{library.ToString("N"),foreign.ToString("N")};
        var startup=new ProjectionStartup(scope,"fixture",123,metadataOnly.ToJsonString(),[],false,true);
        Check(StartupAccessInput.RestrictedStartupHeader(startup,metadataGrants) is not null,"restricted metadata-only startup accepted");
        Check(StartupAccessInput.RestrictedStartupHeader(startup with {ResumeDeferred=false},metadataGrants) is null,"missing resume deferred marker refused");
        Check(StartupAccessInput.RestrictedStartupHeader(startup,grants!) is null,"revoked library metadata refused");
        metadataOnly["resumeHasMore"]=true;
        Check(StartupAccessInput.RestrictedStartupHeader(startup with {MetadataJson=metadataOnly.ToJsonString()},metadataGrants) is null,"cached resume continuation refused");
        metadataOnly.Remove("resumeHasMore");
        Check(StartupAccessInput.RestrictedViewHeader(scope,123,metadataOnly.ToJsonString(),"library:collections",[Box()],[Box(),Root()],metadataGrants,false,false) is not null,
            "restricted whole collection view accepted");
        Check(StartupAccessInput.RestrictedViewHeader(scope,123,metadataOnly.ToJsonString(),"library:collections",[Box()],[Box(),Root()],metadataGrants,false,true) is null,
            "pending restricted whole view refused");
        Check(StartupAccessInput.RestrictedViewHeader(scope,123,metadataOnly.ToJsonString(),"library:collections",[Box()],[Box(),Root()],metadataGrants,true,false) is null,
            "parental collection aggregate refused");
        Check(StartupAccessInput.RestrictedViewHeader(scope,123,metadataOnly.ToJsonString(),"library:collections",[],[],metadataGrants,true,false) is not null,
            "known empty restricted view accepted");
        Check(StartupAccessInput.RestrictedViewHeader(scope,123,metadataOnly.ToJsonString(),"library:"+Guid.NewGuid().ToString("N"),[],[],metadataGrants,false,false) is null,
            "unknown empty restricted view refused");
        Console.WriteLine("All C# restricted startup/view access input tests passed.");
    }
}
