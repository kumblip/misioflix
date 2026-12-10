using System.Text.Json;
using System.Text.Json.Nodes;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    // One bounded, request-local metadata pool for an administrator's batch.
    // No persistent authorization, no cross-request reuse and no private fields.
    internal sealed class UnitedSharedInput
    {
        internal const string FullFields="&Fields=Genres,Overview,DateCreated,ChildCount,RecursiveItemCount,ParentId&EnableUserData=true";
        internal const string LightFields="&Fields=ChildCount,RecursiveItemCount,ParentId&EnableUserData=true";
        private static readonly string[] SharedFields=["Genres","Overview","DateCreated"];
        private readonly Dictionary<Guid,JsonElement> metadata=new();
        private long bytes;
        private readonly UnitedSourceClock.Stamp initial=UnitedSourceClock.Current(Guid.Empty);
        internal bool Reuse {get;set;}
        internal int FullPages {get;private set;}
        internal int LightPages {get;private set;}
        internal int TargetedPages {get;private set;}
        internal int ReusedRows {get;private set;}
        internal int UniqueRows=>metadata.Count;
        private bool Current(){var now=UnitedSourceClock.Current(Guid.Empty);return initial.Active&&now.Active&&initial.Shared==now.Shared;}
        private static bool QueryCompatibilityError(HttpRequestException ex)=>ex.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.UnprocessableEntity;
        private static bool Eligible(string path)=>path.Contains(FullFields,StringComparison.Ordinal)&&!path.Contains("&ParentId=",StringComparison.Ordinal)&&!path.Contains("&Ids=",StringComparison.Ordinal);
        private void Remember(JsonElement items)
        {
            if(!Current()||items.ValueKind!=JsonValueKind.Array)return;
            foreach(var row in items.EnumerateArray())
            {
                if(!Guid.TryParse(Text(Get(row,"Id")),out var id)||metadata.ContainsKey(id))continue;
                var shared=new JsonObject();
                foreach(var field in SharedFields)
                {
                    var value=Get(row,field);if(value.ValueKind!=JsonValueKind.Undefined)shared[field]=JsonNode.Parse(value.GetRawText());
                }
                var valueJson=JsonSerializer.SerializeToElement(shared);var cost=2L*valueJson.GetRawText().Length+160;
                if(bytes+cost>32L*1024*1024||metadata.Count>=UnitedCatalogStore.MaxRows)continue;
                metadata[id]=valueJson;bytes+=cost;
            }
        }
        internal async Task<JsonDocument> ReadAsync(string path,Func<string,Task<JsonDocument>> fetch)
        {
            if(!Eligible(path)||!Current())return await fetch(path).ConfigureAwait(false);
            // Even the first profile goes through its authenticated listing.
            // After a complete page is seen, other profiles can reuse only its
            // common optional fields, and only for IDs in their fresh response.
            if(Reuse&&metadata.Count!=0)
            {
              try
              {
                using var light=await fetch(path.Replace(FullFields,LightFields,StringComparison.Ordinal)).ConfigureAwait(false);LightPages++;
                var items=Get(light.RootElement,"Items");
                if(Current()&&items.ValueKind==JsonValueKind.Array&&items.EnumerateArray().All(row=>Guid.TryParse(Text(Get(row,"Id")),out _)))
                {
                    var missing=items.EnumerateArray().Select(row=>Guid.Parse(Text(Get(row,"Id")))).Distinct().Where(id=>!metadata.ContainsKey(id)).ToArray();
                    if(missing.Length>0)
                    {
                        // Hydrate only newly encountered authorized IDs. No full
                        // re-fetch of known rows just because libraries differ.
                        var pagination=path.LastIndexOf("&StartIndex=",StringComparison.Ordinal);
                        if(pagination>=0&&missing.Length<=400)
                        {
                            var target=path[..pagination]+"&Ids="+string.Join(',',missing.Select(id=>id.ToString("N")))+"&StartIndex=0&Limit="+missing.Length;
                            try
                            {
                                using var added=await fetch(target).ConfigureAwait(false);TargetedPages++;
                                var found=Get(added.RootElement,"Items");
                                if(Current()&&found.ValueKind==JsonValueKind.Array&&found.GetArrayLength()==missing.Length&&found.EnumerateArray().All(row=>Guid.TryParse(Text(Get(row,"Id")),out var id)&&missing.Contains(id))&&found.EnumerateArray().Select(row=>Guid.Parse(Text(Get(row,"Id")))).Distinct().Count()==missing.Length)
                                    Remember(found);
                            }
                            catch(HttpRequestException ex) when(QueryCompatibilityError(ex)){/* Original authenticated page remains the safe fallback. */}
                        }
                    }
                    if(Current()&&items.EnumerateArray().All(row=>metadata.ContainsKey(Guid.Parse(Text(Get(row,"Id"))))))
                    {
                    var envelope=JsonNode.Parse(light.RootElement.GetRawText())!.AsObject();
                    var array=(envelope["Items"]??envelope["items"])!.AsArray();
                    foreach(var node in array)
                    {
                        var row=node!.AsObject();var id=Guid.Parse((row["Id"]??row["id"])!.GetValue<string>());
                        foreach(var field in SharedFields)
                        {
                            var camel=char.ToLowerInvariant(field[0])+field[1..];
                            // Never replace a value that the authorized response actually supplied.
                            if(row.ContainsKey(field)||row.ContainsKey(camel))continue;
                            var value=Get(metadata[id],field);if(value.ValueKind!=JsonValueKind.Undefined)row[field]=JsonNode.Parse(value.GetRawText());
                        }
                    }
                    if(Current()){ReusedRows+=array.Count;return JsonDocument.Parse(envelope.ToJsonString());}
                    }
                }
                // A disjoint library, memory ceiling, malformed page or a
                // concurrent shared update requires the original full query.
              }
              catch(HttpRequestException ex) when(QueryCompatibilityError(ex)){/* Retry the same authorized full page. */}
            }
            var full=await fetch(path).ConfigureAwait(false);FullPages++;Remember(Get(full.RootElement,"Items"));return full;
        }
    }
}
