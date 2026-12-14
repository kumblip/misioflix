using System.Text.Json;
namespace MisioFlix.United.Development;
internal static class ExternalCatalogObservationTests
{
    internal static void Run(string directory)
    {
        void Check(bool yes,string label){if(!yes)throw new Exception("External content: "+label);Console.WriteLine("PASS external content: "+label);}
        var folder=Path.Combine(directory,"external-content-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        try
        {
            var path=Path.Combine(folder,"movie.nfo");var absent=Path.Combine(folder,"season.nfo");
            File.WriteAllText(path,"<movie>A</movie>");
            NfoContentObservation New()=>new(CancellationToken.None);
            NfoContentEvidence? Complete(){var o=New();o.Track(absent);o.Track(path);_=o.Read(path);return o.Seal();}
            var first=Complete();Check(first is {Candidates:2,Present:1}&&first==Complete(),"NFO content and absent candidate stable");
            var changed=New();changed.Track(path);var stamp=File.GetLastWriteTimeUtc(path);
            File.WriteAllText(path,"<movie>B</movie>");File.SetLastWriteTimeUtc(path,stamp);
            Check(changed.Seal() is null&&Complete()!=first,"same-size same-timestamp NFO edit detected");
            var during=New();during.Track(path);File.WriteAllText(path,"<movie>C</movie>");bool refused=false;
            try{_=during.Read(path);}catch(IOException){refused=true;}
            Check(refused,"NFO bytes must match prior observation");
            var created=New();created.Track(absent);File.WriteAllText(absent,"<season/>");
            Check(created.Seal() is null,"new fallback candidate detected");
            var deleted=New();deleted.Track(absent);File.Delete(absent);Check(deleted.Seal() is null,"removed candidate detected");
            var recheck=New();recheck.Track(path);recheck.Track(absent);Check(recheck.Seal() is not null,"recheck fixture sealed");
            var verifiedFiles=recheck.VerifiedFiles();var verifiedPaths=recheck.VerifiedPaths();
            Check(New().RecheckFiles(verifiedFiles,verifiedPaths),"all candidate contents rechecked");
            Check(!New().RecheckFiles(verifiedFiles,[path]),"missing candidate path refused");
            File.WriteAllText(absent,"<season/>");
            Check(!New().RecheckFiles(verifiedFiles,verifiedPaths),"profile-only candidate creation refused");
            File.Delete(absent);
            var folderId=Guid.NewGuid();var folderPath=Path.Combine(folder,"classified");Directory.CreateDirectory(folderPath);
            var negative=New();Check(negative.ClassifyFolder(folderId,folderPath)==""&&negative.Seal() is {Candidates:2,Present:0}&&
                negative.VerifiedFolders().Single().Type=="","absent files yield observed negative folder classification");
            var creating=New();_=creating.ClassifyFolder(folderId,folderPath);File.WriteAllText(Path.Combine(folderPath,"movie.nfo"),"<movie/>");
            Check(creating.Seal() is null,"new NFO invalidates negative folder observation");
            var movieCheck=New();Check(movieCheck.ClassifyFolder(folderId,folderPath)=="Movie"&&movieCheck.Seal() is not null,"movie folder classification observed");
            File.WriteAllText(Path.Combine(folderPath,"tvshow.nfo"),"<tvshow/>");
            var seriesCheck=New();Check(seriesCheck.ClassifyFolder(folderId,folderPath)=="Series"&&seriesCheck.Seal() is not null,"series classifier retains priority with both files");
            var id=Guid.NewGuid();var at=DateTimeOffset.UnixEpoch;
            var row=new LanguageSourceRow(id,"audio",null,true,null,false);
            string Disk(string? pl="audio",bool partial=true,DateTimeOffset? updated=null)=>JsonSerializer.Serialize(new{Schema=2,UpdatedUtc=updated??at,Items=new Dictionary<Guid,object>{{id,new{id=id.ToString("N"),pl,en=(string?)null,partial,other_audio=(bool?)null,other_subtitles=false}}}});
            var language=LanguageContentObservation.Observe(Disk(),at,[row]);
            Check(language is {Count:1,FilePresent:true}&&language==LanguageContentObservation.Observe(Disk(),at,[row]),"language disk and RAM match");
            Check(LanguageContentObservation.Observe(Disk("both"),at,[row]) is null&&LanguageContentObservation.Observe(Disk(partial:false),at,[row]) is null,"same revision differing language content refused");
            Check(LanguageContentObservation.Observe(Disk(updated:at.AddSeconds(1)),at,[row]) is null,"different language generation refused");
            Check(LanguageContentObservation.Observe(Disk(),at,[]) is null&&LanguageContentObservation.Observe(null,at,[row]) is null,"missing source or missing memory row refused");
            Check(LanguageContentObservation.Observe("{",null,[]) is null&&LanguageContentObservation.Observe("{}",null,[]) is null,"malformed language file is not empty");
            Check(LanguageContentObservation.Observe(null,null,[]) is {Count:0,FilePresent:false},"absent initial empty index allowed");
            Check(LanguageContentObservation.Observe(Disk(),at,[row,row]) is null,"duplicate language IDs refused");
            var emptyId=Guid.NewGuid();
            var index=new Dictionary<Guid,LanguageSourceRow>{{id,row}};
            JsonElement Project(Guid key,string? pl,bool partial,bool? audio,bool? subs,bool? otherSubs)
                =>JsonSerializer.SerializeToElement(new{id=key.ToString("N"),nativeType="Movie",
                    pl_audio=audio,pl_subtitles=subs,en_subtitles=subs,other_audio=(bool?)null,other_subtitles=otherSubs,
                    flags=new{id=key.ToString("N"),pl,en=(string?)null,partial,other_audio=(bool?)null,other_subtitles=otherSubs}});
            var projected=Project(id,"audio",true,true,null,false);
            var unknown=Project(emptyId,null,true,null,null,null);
            Check(LanguageProjectionConsumption.Check([projected,unknown],index) is {Rows:2,Indexed:1,Unknown:1},"projection consumes indexed and absent flags");
            Check(LanguageProjectionConsumption.Check([Project(id,"audio",true,false,null,false)],index) is null,"incorrect derived audio rejected");
            Check(LanguageProjectionConsumption.Check([Project(id,"both",true,true,null,false)],index) is null,"incorrect nested flags rejected");
            Check(LanguageProjectionConsumption.Check([Project(emptyId,null,true,false,null,null)],index) is null,"unknown flag cannot become false");
            Check(LanguageProjectionConsumption.Check([projected,projected],index) is null,"duplicate projected identity rejected");
            var nfo=new NfoProjectionFields("Original","Display","2020","Plot","TV",["Drama"],42,2,2020,"spring");
            JsonElement AnimeRow(string title="Original",string cardTitle="Original",int? mal=42,int? season=2,string air="spring",string[]? genres=null,bool withCard=false)
            {
                var node=System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(new{id=id.ToString("N"),type=withCard?"Series":"Season",nativeType=withCard?"Series":"Season",anime=true,
                    title,search_titles=new[]{"Original","Display"},year="2020",plot="Plot",kind="TV",genres=genres??new[]{"Drama"},mal_id=mal,season_number=withCard?null:season,air_year=2020,air_season=air}))!.AsObject();
                if(withCard)node["card"]=JsonSerializer.SerializeToNode(new{id=id.ToString("N"),type="Series",anime=true,title=cardTitle,year="2020",format="TV",description="Plot",genres=new[]{"Drama"},malId=42});
                return JsonSerializer.SerializeToElement(node);
            }
            (bool,NfoProjectionFields?) Lookup(Guid key,string type)=>(key==id,nfo);
            Check(NfoProjectionConsumption.Check([AnimeRow()],Lookup) is {CatalogRows:1,Cards:0,Present:1},"NFO search projection consumes parsed values");
            Check(NfoProjectionConsumption.Check([AnimeRow(withCard:true)],Lookup) is {CatalogRows:1,Cards:1,Present:2},"NFO card consumes parsed values");
            Check(NfoProjectionConsumption.Check([AnimeRow(title:"native title")],Lookup) is null,"NFO title cannot fall back to Jellyfin");
            Check(NfoProjectionConsumption.Check([AnimeRow(cardTitle:"native title",withCard:true)],Lookup) is null,"incorrect NFO card rejected");
            Check(NfoProjectionConsumption.Check([AnimeRow(mal:43)],Lookup) is null&&NfoProjectionConsumption.Check([AnimeRow(season:3)],Lookup) is null,"NFO MAL identity and season ordinal cannot be replaced");
            Check(NfoProjectionConsumption.Check([AnimeRow(air:"winter")],Lookup) is null&&NfoProjectionConsumption.Check([AnimeRow(genres:["Comedy"])],Lookup) is null,"NFO broadcast and genres cannot be replaced");
            Check(NfoProjectionConsumption.Check([AnimeRow()],(key,type)=>(false,null)) is null,"unobserved NFO is not an absent NFO");
            var noNfo=JsonSerializer.SerializeToElement(new{id=id.ToString("N"),type="Movie",nativeType="Movie",anime=true,title="Brak tytułu w NFO",search_titles=Array.Empty<string>(),year="",plot="",kind="",genres=Array.Empty<string>(),mal_id=(int?)null,season_number=(int?)null,air_year=(int?)null,air_season=""});
            Check(NfoProjectionConsumption.Check([noNfo],(key,type)=>(true,null)) is {Missing:1,Present:0},"observed absent NFO preserves empty metadata");
            // A missing NFO broadcast field used to bypass comparison as
            // long as a MAL id existed. Verify all branches of the fallback.
            var noAir=nfo with {AirYear=null,AirSeason=""};
            JsonElement Air(int? year,string season)
            {
                var node=System.Text.Json.Nodes.JsonNode.Parse(AnimeRow().GetRawText())!.AsObject();
                node["air_year"]=JsonSerializer.SerializeToNode(year);node["air_season"]=season;
                return JsonSerializer.SerializeToElement(node);
            }
            (bool,NfoProjectionFields?) MissingAir(Guid key,string type)=>(key==id,noAir);
            var dates=new Dictionary<int,string>{{42,"2024-07"}};
            Check(NfoProjectionConsumption.Check([Air(2024,"summer")],MissingAir,premieres:dates) is {MalAirCandidates:1,MalAirEnriched:1},"MAL partial premiere date fills missing NFO broadcast");
            Check(NfoProjectionConsumption.Check([Air(2025,"summer")],MissingAir,premieres:dates) is null&&
                NfoProjectionConsumption.Check([Air(2024,"winter")],MissingAir,premieres:dates) is null,"invented MAL broadcast year or season rejected");
            Check(NfoProjectionConsumption.Check([Air(null,"")],MissingAir) is {MalAirCandidates:1,MalAirEnriched:0}&&
                NfoProjectionConsumption.Check([Air(2024,"summer")],MissingAir) is null,"absent archive cannot invent a broadcast date");
            Check(NfoProjectionConsumption.Check([Air(null,"")],MissingAir,premieres:new Dictionary<int,string>{{42,"2024-02-31"}}) is {MalAirEnriched:0},"invalid MAL date remains unknown");
            Check(NfoProjectionConsumption.Check([Air(2020,"")],(key,type)=>(true,noAir with {AirYear=2020}),premieres:dates) is {MalAirEnriched:0}&&
                NfoProjectionConsumption.Check([Air(2020,"summer")],(key,type)=>(true,noAir with {AirYear=2020}),premieres:dates) is null,"conflicting MAL year cannot override NFO");
            Check(NfoProjectionConsumption.Check([Air(2020,"spring")],Lookup,premieres:dates) is {MalAirCandidates:0},"complete NFO broadcast takes precedence");

            var dto=JsonSerializer.SerializeToElement(new{Id=id.ToString("N"),Type="Movie",Name="Native",ProductionYear=2024,Overview="Description",Genres=new[]{"Drama"},
                DateCreated="2026-01-01T00:00:00Z",RunTimeTicks=TimeSpan.TicksPerMinute*90,CommunityRating=7.25,ServerId="server",
                ImageTags=new{Primary="tag"},UserData=new{Rating=8.5,IsFavorite=true,PlaybackPositionTicks=TimeSpan.TicksPerMinute*30,
                    Played=false,LastPlayedDate="2026-01-02T00:00:00Z",UnplayedItemCount=0}});
            var native=new Dictionary<Guid,JsonElement>{{id,dto}};
            JsonElement NativeRow()=>JsonSerializer.SerializeToElement(new{id=id.ToString("N"),nativeType="Movie",type="Movie",anime=false,title="Native",year="2024",
                plot="Description",kind="Film",genres=new[]{"Drama"},date_added="2026-01-01T00:00:00Z",has_image=true,parent_series_id="",
                season_count=(int?)null,episode_count=(int?)null,community_rating=7.2,duration_minutes=90.0,progress_percent=33.3,rating=8.5,
                rating_known=true,favorite=true,last_played="2026-01-02T00:00:00Z",remaining=0,watch_status="started",
                search_titles=Array.Empty<string>(),air_year=(int?)null,air_season="",season_number=(int?)null,mal_id=(int?)null,
                facts=new{id=id.ToString("N"),type="Movie",title="Native",year="2024",parent_series_id="",community_rating=7.2,duration_minutes=90.0},
                card=new{id=id.ToString("N"),type="Movie",anime=false,title="Native",year="2024",description="Description",format="",genres=new[]{"Drama"},
                    serverId="server",hasPrimary=true,seasons=(int?)null,episodes=(int?)null,collectionCount=(int?)null,userRating=8.5,
                    positionTicks=TimeSpan.TicksPerMinute*30,watchStatus="started",malId=(int?)null}});
            JsonElement Edit(string field,object? value,bool card=false)
            {
                var node=System.Text.Json.Nodes.JsonNode.Parse(NativeRow().GetRawText())!.AsObject();
                var target=card?node["card"]!.AsObject():node;target[field]=JsonSerializer.SerializeToNode(value);
                return JsonSerializer.SerializeToElement(node);
            }
            Check(NativeProjectionConsumption.Check([NativeRow()],native) is {Rows:1,NativeMedia:1,Cards:1,NativeCards:1},"authorized native catalog and card values match");
            Check(NativeProjectionConsumption.Check([Edit("title","Other")],native) is null&&
                NativeProjectionConsumption.Check([Edit("genres",new[]{"Comedy"})],native) is null,"native descriptive mismatch rejected");
            Check(NativeProjectionConsumption.Check([Edit("description","Other",true)],native) is null&&
                NativeProjectionConsumption.Check([Edit("positionTicks",0,true)],native) is null,"native card metadata and personal mismatch rejected");
            Check(NativeProjectionConsumption.Check([Edit("favorite",false)],native) is null&&
                NativeProjectionConsumption.Check([Edit("rating",null)],native) is null&&
                NativeProjectionConsumption.Check([Edit("watch_status","watched")],native) is null,"native personal values cannot be replaced");
            Check(NativeProjectionConsumption.Check([Edit("duration_minutes",91)],native) is null&&
                NativeProjectionConsumption.Check([Edit("date_added","2026-02-01")],native) is null,"native duration and date mismatch rejected");
            Check(NativeProjectionConsumption.Check([NativeRow()],new Dictionary<Guid,JsonElement>()) is null&&
                NativeProjectionConsumption.Check([NativeRow(),NativeRow()],native) is null&&
                NativeProjectionConsumption.Check([Edit("nativeType","Folder")],native) is null,"missing duplicate or reclassified native identity rejected");
            var metadataScope=new Scope(Guid.NewGuid(),Guid.NewGuid());
            var metadataProof=NativeProjectionConsumption.Check([NativeRow()],native,scope:metadataScope)!.Shared!;
            var core=NativeProjectionConsumption.GlobalCore(dto);
            string Core(string title="Native",string description="Description",string genre="Drama",string year="2024",
                string date="2026-01-01T00:00:00Z",long duration=90*TimeSpan.TicksPerMinute,double rating=7.25)
                =>SharedMetadataConsumption.Core("Movie",title,description,[genre],year,date,duration,rating);
            var common=ProjectionRowCodec.Hash(ProjectionRowCodec.SplitRow(NativeRow().GetRawText()).Technical);
            var allNative=new Dictionary<Guid,string>{{id,core},{Guid.NewGuid(),core}};
            var allCommon=new Dictionary<Guid,string>{{id,common}};
            bool MetadataRefused(SharedMetadataConsumptionAudit proof,IReadOnlyCollection<Guid> authorized,
                IReadOnlyDictionary<Guid,string> g,IReadOnlyDictionary<Guid,string> c,Scope? owner=null)
            {
                try{SharedMetadataConsumption.Verify(owner??metadataScope,proof,authorized,g,c);return false;}
                catch(InvalidDataException){return true;}
            }
            Check(!MetadataRefused(metadataProof,[id],allNative,allCommon),"shared metadata matches authorized subset of global family");
            var listingRows=new Dictionary<Guid,string>();
            NativeProjectionConsumption.ObserveListingMetadata(listingRows,JsonSerializer.SerializeToElement(new[]{dto}),default);
            var replay=new SharedMetadataReplay(metadataScope,listingRows);
            bool ListingRefused(SharedMetadataReplay observed,SharedMetadataConsumptionAudit? audit=null)
            {
                try{SharedMetadataConsumption.Verify(metadataScope,audit??metadataProof,[id],allNative,allCommon,observed);return false;}
                catch(InvalidDataException){return true;}
            }
            Check(!ListingRefused(replay),"fresh authorized DTO metadata matches exact consumed input");
            Check(ListingRefused(replay with{Scope=new(metadataScope.Server,Guid.NewGuid())}),"shared listing cannot cross profile");
            Check(ListingRefused(replay with{Rows=new Dictionary<Guid,string>()}),"shared listing rejects missing consumed identity");
            Check(ListingRefused(replay,metadataProof with{ListingFingerprint=null}),"old shared metadata proof cannot discharge new coverage");
            foreach(var (field,value) in new (string,object)[]{("ImageTags",new{Primary=""}),("ServerId","other"),
                ("ChildCount",9),("RecursiveItemCount",10),("RunTimeTicks",91*TimeSpan.TicksPerMinute)})
            {
                var changedDto=System.Text.Json.Nodes.JsonNode.Parse(dto.GetRawText())!.AsObject();changedDto[field]=JsonSerializer.SerializeToNode(value);
                var other=NativeProjectionConsumption.ListingFingerprint(JsonSerializer.SerializeToElement(changedDto));
                Check(ListingRefused(replay with{Rows=new Dictionary<Guid,string>{{id,other}}}),"shared listing rejects changed "+field);
            }
            var invalidFact=System.Text.Json.Nodes.JsonNode.Parse(NativeRow().GetRawText())!.AsObject();
            invalidFact["facts"]!["title"]="Unverified";
            Check(NativeProjectionConsumption.Check([JsonSerializer.SerializeToElement(invalidFact)],native,scope:metadataScope) is null,
                "shared carousel facts cannot substitute verified title");
            Check(NativeProjectionConsumption.Check([Edit("mal_id",42)],native,scope:metadataScope) is null,
                "native row cannot fabricate NFO identity");
            Check(metadataProof is {NativeRecords:1,CommonRows:1},"shared metadata counts native and common rows separately");
            foreach(var (label,changedCore) in new[]{
                ("title",Core(title:"Changed")),
                ("description",Core(description:"Changed")),
                ("genres",Core(genre:"Comedy")),
                ("year",Core(year:"2025")),
                ("date",Core(date:"2026-02-01T00:00:00Z")),
                ("runtime",Core(duration:91*TimeSpan.TicksPerMinute)),
                ("rating",Core(rating:8.25))})
                Check(MetadataRefused(metadataProof,[id],new Dictionary<Guid,string>{{id,changedCore}},allCommon),"shared metadata rejects changed "+label);
            Check(MetadataRefused(metadataProof,[id],allNative,new Dictionary<Guid,string>{{id,ProjectionRowCodec.Hash(ProjectionRowCodec.SplitRow(Edit("title","Changed").GetRawText()).Technical)}}),
                "shared metadata rejects same-count stored common substitution");
            Check(MetadataRefused(metadataProof,[],allNative,allCommon),"shared metadata rejects omitted authorized row");
            Check(MetadataRefused(metadataProof,[id],new Dictionary<Guid,string>(),allCommon),"shared metadata rejects missing global source");
            Check(MetadataRefused(metadataProof,[id],allNative,allCommon,new(metadataScope.Server,Guid.NewGuid())),"shared metadata rejects foreign profile");
            Check(ProjectionRowCodec.Hash(ProjectionRowCodec.SplitRow(Edit("favorite",false).GetRawText()).Technical)==common,
                "shared metadata digest excludes private favorite");
            var box=Guid.NewGuid();var outsideBox=Guid.NewGuid();var secondRoot=Guid.NewGuid();
            var graph=new CollectionProjectionInput(new Dictionary<Guid,(Guid Id,string Name)[]>
                {{id,[(box,"Z collection"),(outsideBox,"A collection")]},{secondRoot,[(box,"Z collection")]}},
                new Dictionary<Guid,int>{{outsideBox,5},{box,3}});
            JsonElement CollectionRoot(Guid root,string[] collectionIds,int? count,string? name,bool variant=false)
            {
                var card=JsonSerializer.SerializeToElement(new{memberCollectionCount=count,memberCollectionName=name});
                var node=System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(new{id=root.ToString("N"),type="Movie",collection_ids=collectionIds,card}))!.AsObject();
                if(variant)node["cardVariants"]=JsonSerializer.SerializeToNode(new{anime=card});
                return JsonSerializer.SerializeToElement(node);
            }
            JsonElement Box(params Guid[] members)=>JsonSerializer.SerializeToElement(new{id=box.ToString("N"),type="BoxSet",
                member_ids=members.Select(x=>x.ToString("N")).OrderBy(x=>x,StringComparer.Ordinal).ToArray(),
                card=new{memberCollectionCount=(int?)null,memberCollectionName=(string?)null}});
            var rootA=CollectionRoot(id,[box.ToString("N")],5,"A collection",true);
            var rootB=CollectionRoot(secondRoot,[box.ToString("N")],3,"Z collection");
            Check(CollectionProjectionConsumption.Check([rootA,rootB,Box(id,secondRoot)],graph) is
                {Roots:2,Collections:1,Edges:2,UnprojectedEdges:1,CountReads:2,Badges:2},"collection graph and chosen native badge count verified");
            Check(CollectionProjectionConsumption.Check([rootA,rootB,Box(id)],graph) is null,"missing reverse collection edge rejected");
            Check(CollectionProjectionConsumption.Check([CollectionRoot(id,[outsideBox.ToString("N")],5,"A collection"),rootB,Box(id,secondRoot)],graph) is null,
                "unprojected collection cannot appear as authorized edge");
            Check(CollectionProjectionConsumption.Check([CollectionRoot(id,[box.ToString("N")],2,"A collection"),rootB,Box(id,secondRoot)],graph) is null,
                "projected member degree cannot replace native badge count");
            Check(CollectionProjectionConsumption.Check([CollectionRoot(id,[box.ToString("N")],5,"Z collection"),rootB,Box(id,secondRoot)],graph) is null,
                "wrong chosen collection name rejected");
            Check(CollectionProjectionConsumption.Check([rootA,rootB,Box(id,secondRoot)],graph with{Counts=new Dictionary<Guid,int>{{box,3}}}) is null,
                "missing count observation rejected");
            var zeroGraph=graph with{Counts=new Dictionary<Guid,int>{{outsideBox,0},{box,3}}};
            Check(CollectionProjectionConsumption.Check([CollectionRoot(id,[box.ToString("N")],null,null),rootB,Box(id,secondRoot)],zeroGraph) is {ZeroCounts:1,Badges:1},
                "observed zero count explicitly unresolved and not fabricated badge");
            Console.WriteLine("All C# external catalog observation tests passed.");
        }
        finally{Directory.Delete(folder,true);}
    }
}
