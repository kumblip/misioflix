from pathlib import Path
import unittest

R=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
class PlaybackMaintenance293(unittest.TestCase):
 def test_presentation_guards_and_return(self):
  client=(R/'Web/client.js').read_text()
  self.assertIn('window.MisioFlixPresentationPaused=()=>previouslyPlaying||',client)
  self.assertLess(client.index('previouslyPlaying=playing;'),client.index("if(returned)window.dispatchEvent(new Event('misioflix-player-returned'))"))
  for name in ('mal','home','library-scroll','details','language-flags','local-watch'):
   code=(R/f'Web/{name}.js').read_text()
   self.assertIn('MisioFlixPresentationPaused?.()',code,name)
   self.assertIn('misioflix-player-returned',code,name)
  self.assertIn('same(identity(),owner))return;', (R/'Web/local-watch.js').read_text())
 def test_persist_attempt_before_scan_preserve_pruning(self):
  code=(R/'Services/MisioFlixNfoCollectionsService.cs').read_text()
  self.assertIn('RetryAllowed(_lastAutomaticAttemptUtc ?? ledger.LastAutomaticAttemptUtc, now)',code)
  self.assertLess(code.index('ledger.LastAutomaticAttemptUtc = now;'),code.index('var fullParse ='))
  self.assertLess(code.index('await SaveLedgerAsync(ledger, cancellationToken)'),code.index('var fullParse ='))
  self.assertIn('if (canRemove && invalidNfo == 0) ledger.LastSuccessfulSyncUtc',code)
  self.assertIn('missingRequiredNfo++',code)
  self.assertIn('MisioFlix NFO sync incomplete:',code)
 def test_bounded_memory_samples(self):
  code=(R/'Services/MisioFlixDiagnostics.cs').read_text()
  for token in ('ProcessSamples.Clear()', 'ProcessSamples.Count < 120', 'ProcessSampleInterval = TimeSpan.FromSeconds(30)', 'allocatedBytesSinceStart', 'gcCommittedBytes', 'processSamples = ProcessSamples.ToArray()', 'if (!_enabled || generation != _generation) return;'):
   self.assertIn(token,code)
  self.assertNotIn('GC.Collect(',code)
