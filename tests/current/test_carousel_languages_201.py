from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
C=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
A=(ROOT/'Controllers/MisioFlixController.cs').read_text()
H=(ROOT/'Web/home.js').read_text()
CSS=(ROOT/'Web/theme.css').read_text()
class CarouselLanguages201(unittest.TestCase):
 def test_preferences_contract_and_user_storage(self):
  self.assertIn('JsonPropertyName("genreLanguages")',C)
  self.assertIn('!genreKeys.Contains(pair.Key)',C)
  self.assertIn('GenreLanguages = languages',C)
  self.assertIn('genreLanguages = state.GenreLanguages',A)
  self.assertIn('genreLanguageMap(state.genreLanguages,edit.order||[])',H)
 def test_other_languages_in_same_index(self):
  self.assertEqual(C.count('other_audio = KnownOtherLanguage(itemId, false, languageSnapshot)'),3)
  self.assertIn('var otherAudio = KnownOtherLanguage(flags, false)',C)
  self.assertIn('other_audio = otherAudio',C)
  self.assertEqual(C.count('other_subtitles = KnownOtherLanguage(itemId, true, languageSnapshot)'),3)
  self.assertIn('var otherSubtitles = KnownOtherLanguage(flags, true)',C)
  self.assertIn('other_subtitles = otherSubtitles',C)
  self.assertIn('_otherAudio |= other._otherAudio; _otherSubs |= other._otherSubs;',C)
  self.assertIn('else if (lang=="other")',C)
  self.assertIn('union.OtherAudio, union.OtherSubtitles',C)
  self.assertIn('bool? other_audio = null, bool? other_subtitles = null',C)
  self.assertIn('return flags.other_subtitles;',C)
 def test_responsive_columns_and_local_filter(self):
  self.assertIn("section('Wybór karuzel gatunkowych',left)",H)
  self.assertIn("section('Kolejność karuzel',right)",H)
  self.assertIn('mf-home-genre-manager-footer',CSS)
  self.assertIn('overflow:auto;overscroll-behavior:contain',CSS)
  self.assertIn('inherited.some(key=>proposalTrackMatches(item,key))',H)
  self.assertIn('if(!matching.length)continue;',H)
