using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace MisioFlix.United.Development;

// Production codec copied verbatim where possible; source parity test protects
// this experimental adapter. Integration must share the codec, not fork it.
internal static class ProjectionRowCodec
{
    internal static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static bool GuidN(string? id)=>id is {Length:32}&&Guid.TryParseExact(id,"N",out var g)&&g!=Guid.Empty&&g.ToString("N")==id;
    private static void Require(bool ok,string message){if(!ok)throw new InvalidDataException(message);}
    private static string CanonicalNode(JsonNode node)=>Canonical(JsonSerializer.SerializeToElement(node));
    private static string Canonical(JsonElement element)
    {
        using var buffer = new MemoryStream();
        using(var writer = new Utf8JsonWriter(buffer,new JsonWriterOptions { MaxDepth=48 })) Write(element,writer);
        return Encoding.UTF8.GetString(buffer.ToArray());
        static void Write(JsonElement e, Utf8JsonWriter w)
        {
            switch(e.ValueKind)
            {
                case JsonValueKind.Object:
                    w.WriteStartObject();
                    var keys=new HashSet<string>(StringComparer.Ordinal);
                    foreach(var p in e.EnumerateObject().OrderBy(x=>x.Name,StringComparer.Ordinal))
                    {
                        Require(keys.Add(p.Name),"Duplicate United field");
                        // Deliberately refuse credential/path fields even in nested objects.
                        Require(p.Name.ToLowerInvariant() is not ("token" or "accesstoken" or "access_token" or "authorization" or "refreshtoken" or "refresh_token" or "path" or "mediapath" or "password" or "secret"),"Private credential/path in United projection");
                        w.WritePropertyName(p.Name);Write(p.Value,w);
                    }
                    w.WriteEndObject();break;
                case JsonValueKind.Array:
                    w.WriteStartArray();foreach(var v in e.EnumerateArray())Write(v,w);w.WriteEndArray();break;
                default:e.WriteTo(w);break;
            }
        }
    }
    private static readonly HashSet<string> TechnicalFields=new(StringComparer.Ordinal)
    {
        "id","type","nativeType","title","search_titles","year","air_year","air_season","plot","kind","genres","has_image","date_added","season_number","mal_id","parent_series_id","pl_audio","pl_subtitles","en_subtitles","other_audio","other_subtitles","community_rating","duration_minutes","flags"
    };
    private static readonly HashSet<string> TechnicalCardFields=new(StringComparer.Ordinal)
    {"id","serverId","type","title","year","format","description","genres","hasPrimary","malId"};
    private static readonly HashSet<string> TechnicalFactFields=new(StringComparer.Ordinal)
    {"id","type","title","year","parent_series_id","community_rating","duration_minutes"};
    internal static (string Technical,string Personal) SplitRow(string json)
    {
        var personal=JsonNode.Parse(json)!.AsObject();var technical=new JsonObject();
        static void Move(JsonObject from,JsonObject to,IEnumerable<string> names)
        {
            foreach(var name in names)if(from.TryGetPropertyValue(name,out var value)){to[name]=value?.DeepClone();from.Remove(name);}
        }
        Move(personal,technical,TechnicalFields);
        if(personal["facts"] is JsonObject facts){var shared=new JsonObject();Move(facts,shared,TechnicalFactFields);technical["facts"]=shared;}
        if(personal["card"] is JsonObject card){var shared=new JsonObject();Move(card,shared,TechnicalCardFields);technical["card"]=shared;}
        if(personal["cardVariants"] is JsonObject variants)
        {
            var sharedVariants=new JsonObject();foreach(var (key,value) in variants)if((key is "anime" or "movies") && value is JsonObject variant)
            {var shared=new JsonObject();Move(variant,shared,TechnicalCardFields);sharedVariants[key]=shared;}
            if(sharedVariants.Count>0)technical["cardVariants"]=sharedVariants;
        }
        return (Canonical(JsonSerializer.SerializeToElement(technical)),Canonical(JsonSerializer.SerializeToElement(personal)));
    }
    internal static string JoinRow(string shared,JsonObject row)
    {
        var common=JsonNode.Parse(shared)!.AsObject();
        static void Merge(JsonObject target,JsonObject source,IReadOnlySet<string> allowed)
        {
            foreach(var (key,value) in source){Require(allowed.Contains(key)&&!target.ContainsKey(key),"Invalid shared United field");target[key]=value?.DeepClone();}
        }
        foreach(var (key,value) in common)
        {
            if(key=="facts") {Require(value is JsonObject&&row["facts"] is JsonObject,"Invalid shared United facts");Merge(row["facts"]!.AsObject(),value!.AsObject(),TechnicalFactFields);}
            else if(key=="card") {Require(value is JsonObject&&row["card"] is JsonObject,"Invalid shared United card");Merge(row["card"]!.AsObject(),value!.AsObject(),TechnicalCardFields);}
            else if(key=="cardVariants")
            {
                Require(value is JsonObject&&row["cardVariants"] is JsonObject,"Invalid shared United variants");
                foreach(var (category,variant) in value!.AsObject())
                {Require((category is "anime" or "movies")&&variant is JsonObject&&row["cardVariants"]![category] is JsonObject,"Invalid shared United variant");Merge(row["cardVariants"]![category]!.AsObject(),variant!.AsObject(),TechnicalCardFields);}
            }
            else {Require(TechnicalFields.Contains(key)&&!row.ContainsKey(key),"Invalid shared United property");row[key]=value?.DeepClone();}
        }
        return Canonical(JsonSerializer.SerializeToElement(row));
    }
    private static readonly string[] RelationFields={"library_ids","shelf_ids","collection_ids","member_ids"};
    internal sealed record DatabaseRelation(string Kind,int Ordinal,string Target);
    internal static (string State,List<DatabaseRelation> Links) SplitRelations(string json)
    {
        var row=JsonNode.Parse(json)!.AsObject();var links=new List<DatabaseRelation>();
        foreach(var field in RelationFields)if(row[field] is JsonArray ids)
        {
            for(var i=0;i<ids.Count;i++){var target=ids[i]?.GetValue<string>();Require(GuidN(target),"Invalid United relation");links.Add(new(field,i,target!));}
            row[field]=new JsonArray();
        }
        return(CanonicalNode(row),links);
    }
    internal static JsonObject RestoreRelations(string json,List<DatabaseRelation>? links)
    {
        var row=JsonNode.Parse(json)!.AsObject();
        if(links is not null)foreach(var link in links)
        {
            Require(RelationFields.Contains(link.Kind)&&row[link.Kind] is JsonArray&&GuidN(link.Target),"Invalid United relation");
            var array=row[link.Kind]!.AsArray();Require(array.Count==link.Ordinal,"Invalid United relation order");array.Add(link.Target);
        }
        return row;
    }

}
