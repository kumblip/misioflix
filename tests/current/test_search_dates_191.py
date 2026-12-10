from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]
S=ROOT/'src/Jellyfin.Plugin.MisioFlix'
HOME=(S/'Web/home.js').read_text()
CS=(S/'Services/MisioFlixCatalogService.cs').read_text()
ARCHIVE=(S/'Services/MisioFlixMalArchiveService.cs').read_text()
class SearchDates191(unittest.TestCase):
 def test_no_reload_for_date_or_visibility(self):
  self.assertIn("select.addEventListener('change',()=>paintSearchResults(state))",HOME)
  self.assertIn('state.advancedExpanded=!state.advancedExpanded;syncAdvancedSearch(state)',HOME)
  self.assertIn('state.genresExpanded=!state.genresExpanded;updateGenreSummary(state)',HOME)
  self.assertIn('advancedExpanded:false',HOME)
  self.assertIn('genresExpanded:true',HOME)
 def test_air_date_only_authoritative_metadata(self):
  self.assertIn('ReadNfoAirSeason(nfo)',CS)
  self.assertIn('Season(parts[0])',CS)
  self.assertIn('airArchive?.PremiereDates.TryGetValue(airMalId',CS)
  self.assertIn('animeNode.TryGetProperty("start_date"',ARCHIVE)
  self.assertIn('air_year = airYear',CS)
  self.assertIn('air_season = airSeason',CS)
 def test_season_and_year_are_independent(self):
  self.assertIn('const from=searchYear(state.yearFrom?.value),to=searchYear(state.yearTo?.value)',HOME)
  self.assertIn('if(state.kind!==\'anime\')return true;',HOME)
  self.assertIn('item.air_season===season',HOME)
