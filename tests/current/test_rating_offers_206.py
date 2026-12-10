from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
H=(ROOT/'Services/MisioFlixWatchHistoryService.cs').read_text()
C=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
A=(ROOT/'Controllers/MisioFlixController.cs').read_text()
D=(ROOT/'Web/details.js').read_text()
M=(ROOT/'Web/mal.js').read_text()
W=(ROOT/'Web/home.js').read_text()
CSS=(ROOT/'Web/theme.css').read_text()
class RatingOffers206(unittest.TestCase):
    def test_only_actual_completion_queues(self):
        playback=H.split('private void Playback(',1)[1].split('public int? CurrentRound',1)[0]
        self.assertEqual(playback.count('QueueRatingOffers('),2)
        self.assertIn('if(finaleCompleted)',playback)
        self.assertIn('else if(completed && !earlyFinale && item.State!="watched")',playback)
        self.assertEqual(H.count('QueueRatingOffers('),3)
        self.assertIn('!rootWasCompleted && round.Completed.HasValue',H)
        self.assertIn('!seasonWasCredited && round.CreditedSeasons.Contains(season)',H)
    def test_authorized_read_and_dismiss(self):
        read=C.split('ReadRatingOffersAsync(',1)[1].split('public async Task DismissRatingOfferAsync',1)[0]
        for s in ('AuthenticatedUserAsync(caller,cancel)','_history.ReadRatingOffers(Guid.Parse(userId))','AnimeSourceForItem','!config.WebMalEnabled','allowed.TryGetValue(target','allowed.TryGetValue(offer.RootId','ReadNfo(local.Path,"Season",requireMalId:true)?.MalId is not >0'):
            self.assertIn(s,read)
        self.assertIn('GetAuthenticatedUserIdAsync(caller, cancel)',C.split('public async Task DismissRatingOfferAsync',1)[1].split('ReadHistoryIndexAsync',1)[0].replace('caller,cancel','caller, cancel'))
        self.assertIn('[HttpGet("api/rating-offers")]\n    [Authorize]',A)
        self.assertIn('[HttpPost("api/rating-offers/{root:guid}/{offerId:guid}/dismiss")]\n    [Authorize]',A)
    def test_prompt_not_a_write_of_rating_or_status(self):
        self.assertIn('completionOffer:true,onSaved:()=>void dismiss()',D)
        self.assertIn('window.MisioFlixMountPopupRating(content,compact(row.id),current)',D)
        self.assertIn('if(options.completionOffer===true)renderEntry(panel,data.entry,ctx,false,true)',M)
        self.assertIn('ctx.completionOffer?\'completed\':data?.status||\'plan_to_watch\'',M)
        self.assertIn('ctx.popupOnSaved?.()',M)
        self.assertIn('offerPlayerVisible()',D)
        self.assertNotIn('setInterval(',D.split('// Rating offers are produced',1)[1])
    def test_completion_episode_count(self):
        read=C.split('ReadRatingOffersAsync(',1)[1].split('public async Task DismissRatingOfferAsync',1)[0]
        for snippet in ('x.Offer.TargetId','Fields=ChildCount,RecursiveItemCount','allowed.TryGetValue(offer.TargetId,out var completedSeason)','completedSeason.Type=="Season"','completedSeason.EpisodeCount : null'):
            self.assertIn(snippet,read)
        self.assertIn('episodeCount:item.episodeCount',M)
        self.assertIn("if(name==='Obejrzane odcinki'&&seasonEpisodeHint)cell.append",M)
        self.assertIn("inputRow(seasonEpisodeHint?`Obejrzane odcinki",M)
        self.assertIn('episodesWatched:fields[1]',M)
    def test_legend_existing_semantics_and_responsive_css(self):
        legend=W.split('function openLegend(){',1)[1].split('function paintFolderButtons',1)[0]
        for state in ('unwatched','started','watched','rewatch-waiting','rewatching','on_hold','dropped'):
            self.assertIn(state,legend)
        self.assertIn('pending.dataset.mfRoundPending',legend)
        self.assertIn('MisioFlixLegendLanguageFlag',legend)
        self.assertIn('2×',legend)
        self.assertIn('background:var(--mf-round-color)',CSS)
        self.assertIn('.mf-home-legend-grid{grid-template-columns:1fr}',CSS)
