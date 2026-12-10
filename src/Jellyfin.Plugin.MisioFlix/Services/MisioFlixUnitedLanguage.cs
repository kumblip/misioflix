using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    // Language index edits are independent of metadata, history and MAL. The
    // previous RAM proof contains only the authorized flag values. A changed
    // item updates its filter fields and badge, not the media projection.
    private async Task<UnitedWatchlistPatch?> TryUnitedLanguagePatchAsync(HttpRequest caller,Uri origin,string auth,string uid,UnitedCatalogScope scope,
        UnitedInputPages input,UnitedProof previous,UnitedPatchBaseline baseline,UnitedSourceClock.Stamp clock,CancellationToken cancel)
    {
        var flags=_languageIndex;var expected=UnitedExternalStamp(uid);
        if(expected is null||flags.Revision==previous.LanguageRevision||previous.LanguageIndependent is null||UnitedExternalStamp(uid,exceptLanguage:true)!=previous.LanguageIndependent)return null;
        // Registry revisions include the language revision. Advance only that suffix;
        // all other registry fields must still match fresh authorized views.
        var header=JsonNode.Parse(baseline.HeaderJson)!.AsObject();
        if(!UnitedCatalogStore.AdvanceLanguageHeader(header,flags.Revision))return null;
        var expectedViews=header["libraries"]?.Deserialize<HomeLibrary[]>();
        if(expectedViews is null)return null;
        var viewsDigest=ViewsDigest(expectedViews);
        if(!await VerifyUnitedSourcesAsync(caller,origin,auth,uid,scope,input,previous with {Views=viewsDigest},expected,cancel).ConfigureAwait(false))return null;
        var current=new Dictionary<string,LanguageFlagInfo>(StringComparer.Ordinal);
        var rows=new Dictionary<Guid,UnitedLanguageFields>();
        foreach(var id in baseline.Entries.Keys)
        {
            cancel.ThrowIfCancellationRequested();
            if(!Guid.TryParse(id,out var guid)||!previous.NativeRows.TryGetValue(guid,out var native))return null;
            if(native.Type=="BoxSet")continue;
            if(native.Type is not ("Movie" or "Series" or "Season" or "Folder"))return null;
            flags.Items.TryGetValue(id,out var flag);
            if(flag is not null)current[id]=flag;
            if(previous.LanguageFlags.GetValueOrDefault(id)==flag)continue;
            JsonElement? badge=native.Type=="Folder"?null:JsonSerializer.SerializeToElement(flag??new LanguageFlagInfo(id,null,null,true));
            rows[guid]=new(KnownPolishAudio(flag),KnownSubtitles(flag,"pl"),KnownSubtitles(flag,"en"),KnownOtherLanguage(flag,false),KnownOtherLanguage(flag,true),badge);
        }
        var bytes=previous.EstimatedBytes+256L*(current.Count-previous.LanguageFlags.Count);
        var manual=UnitedExternalStamp(uid,true);var nativeIndependent=UnitedExternalStamp(uid,exceptNativeRatings:true);var family=UnitedExternalStamp(uid,exceptFamily:true);
        if(bytes>8L*1024*1024||!ReferenceEquals(flags,_languageIndex)||UnitedSourceClock.Current(scope.Profile)!=clock||UnitedExternalStamp(uid)!=expected||UnitedExternalStamp(uid,exceptLanguage:true)!=previous.LanguageIndependent||previous.Files.Any(x=>UnitedFile(x.Key)!=x.Value)){input.Clear();return null;}
        var proof=previous with {External=expected,Views=viewsDigest,ManualIndependent=previous.ManualIndependent is null?null:manual,NativeIndependent=previous.NativeIndependent is null?null:nativeIndependent,FamilyIndependent=previous.FamilyIndependent is null?null:family,LanguageRevision=flags.Revision,LanguageFlags=current,MalIndependent=previous.MalProof is null?null:UnitedMalIndependent(uid,expected),EstimatedBytes=bytes};
        return new(scope,new Dictionary<Guid,DateTimeOffset?>(),proof,LanguageRows:rows,LanguageRevision:flags.Revision);
    }
}
