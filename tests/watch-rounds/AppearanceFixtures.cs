using System.Text.Json;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class MisioFlixCatalogService
{
    internal static void VerifyHomeSwitchAppearance()
    {
        const string prefix = "{\"templates\":[{\"id\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"name\":\"Phone\",\"views\":";
        const string suffix = "}],\"active\":{\"phonePortrait\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}}";
        void Verify(string views, bool valid)
        {
            using var doc = JsonDocument.Parse(prefix + views + suffix);
            try
            {
                var result = ValidateAppearance(doc.RootElement);
                if (!valid) throw new Exception("Invalid Home switch appearance accepted: " + views);
                if (result.GetRawText() != doc.RootElement.GetRawText()) throw new Exception("Appearance not preserved");
            }
            catch (ArgumentException) when (!valid) { }
        }
        Verify("""{"phonePortrait":{"libraryRail":{"tile":110},"homeSwitches":{"wrap":true,"hideTrack":true}},"phoneLandscape":{"homeSwitches":{"wrap":false}}}""", true);
        Verify("""{"phonePortrait":{"libraryRail":{"tile":110}},"desktop":{"library":{"tile":95}}}""", true);
        Verify("""{"desktop":{"homeSwitches":{"wrap":true}}}""", false);
        Verify("""{"phonePortrait":{"homeSwitches":{"hideTrack":"true"}}}""", false);
        Verify("""{"phonePortrait":{"homeSwitches":{"color":true}}}""", false);
        Verify("""{"phonePortrait":{"homeSwitches":true}}""", false);
        Console.WriteLine("PASS Home switch appearance validation: phone-only booleans, round-trip, legacy compatibility");
    }
}
