from pathlib import Path
import unittest
ROOT=Path(__file__).resolve().parents[2]/'src/Jellyfin.Plugin.MisioFlix'
C=(ROOT/'Services/MisioFlixCatalogService.cs').read_text()
W=(ROOT/'Services/MisioFlixCatalogWarmupHostedService.cs').read_text()
D=(ROOT/'Services/MisioFlixDiagnostics.cs').read_text()
S=(ROOT/'Services/MisioFlixStartupCatalog.cs').read_text()
STORE=(ROOT/'Services/StartupCatalogStore.cs').read_text()
CHANGES=(ROOT/'Services/SharedHomeChanges.cs').read_text()
class SharedHomeFinal(unittest.TestCase):
 def test_ready_rows_still_authorized_and_current_nfo(self):
  b=C.split('public async Task<CatalogResponse> ReadForAuthenticatedUserAsync(',1)[1].split('// An unknown/incomplete index',1)[0]
  self.assertLess(b.index('"Users/Me"'),b.index('_sharedHomeCatalog.ReadShared'))
  self.assertLess(b.index('GetJsonAsync(origin, path, auth, cancel)'),b.index('cachedHome.MatchesAuthorized'))
  self.assertIn('ReadCompactNfo(guid, currentItem!.Path, currentType, technicalGeneration, work: sharedNfoWork)',b)
  self.assertLess(b.index('changes.ReadyRevision != sharedTicket'),b.index('await ImportMalWatchlistAsync'))
  self.assertIn('allowSharedHome: false',b)
 def test_restart_hints_not_consumed_as_authoritative_nfo(self):
  self.assertIn('previousRows?.TryGetValue',W)
  self.assertIn('_library.GetCollectionFolders(item)',W)
  self.assertIn('freshNfo?.MalId, Text(Get(json, "DateCreated"))',C)
  self.assertIn('mal_id = currentMal',STORE)
  self.assertIn('rememberParsed: false',C.split('private LocalNfo? ReadCompactNfo',1)[1].split('private static LocalNfo? ReadNfo',1)[0])
 def test_disk_preflight_backoff_and_measurement(self):
  self.assertIn('!_sharedHomeCatalog.CanWriteShared()',W)
  self.assertIn('Math.Min(900, 60 *',W)
  self.assertIn('PauseAfterDiagnosticReset()',C)
  self.assertIn('ResetPause || _sessions.Sessions',W)
  for key in ('sharedHomeDiskRead','sharedHomePrepare','sharedHomeUpdate','sharedHomePublished','sharedHomeDeferredOrFailed'):
   self.assertIn(key,D)
 def test_library_quiet_period_and_fenced_publication(self):
  self.assertIn('TimeSpan.FromMinutes(5)',CHANGES)
  self.assertIn('if (!QuietLocked || _working',CHANGES)
  self.assertIn('QuietLocked && _published',CHANGES)
  self.assertIn('if (!CanContinueLocked(batch)) return false',CHANGES)
  self.assertIn('Changes.ObserveScan(scan)',W)
  self.assertIn('var scan = _library.IsScanRunning',W)
  self.assertIn('Changes.TryCommit(batch, commit)',W)
  self.assertIn('Changes.Add(episode.SeriesId)',W)
  self.assertIn('args.Item is BoxSet) Changes.NoteLibraryChange()',W)
  self.assertIn('args.Item is Folder) Changes.ReconcileLibrary()',W)
  self.assertNotIn('args.Item is Folder) Changes.RequestFull',W)
  self.assertIn('UpdateSharedHomeCatalogAsync(batch.Ids',W)
  self.assertIn('SameSharedRows(old.Rows, snapshot.Rows)',STORE)
  self.assertIn('publish(() => File.Move(tmp, path, true))',STORE)
  self.assertIn('changes.ObserveScan(_library.IsScanRunning)',C)
 def test_folder_reconciliation_checks_inventory_without_reprojecting_unchanged_rows(self):
  b=W.split('UpdateSharedHomeCatalogAsync(Guid[] ids',1)[1].split('public sealed partial class MisioFlixCatalogWarmupHostedService',1)[0]
  self.assertIn('if (reconcile)',b)
  self.assertIn('SharedHomeChanges.ReconcileIds(rows, revisions, ids)',b)
  self.assertIn('foreach (var id in pending)',b)
  self.assertIn('ProjectSharedHomeRow(item, language, generation)',b)
  self.assertIn('currentSeasonsByParent[id]',b)
  self.assertIn('SharedTopologyStamp()',b)
  self.assertIn('SharedNativeRevision',STORE)
  self.assertIn('old.SharedTopology == snapshot.SharedTopology',STORE)
  self.assertIn('_reconcile |= batch.Reconcile',CHANGES)
  self.assertIn('!_reconcile && _ids.Count == 0',CHANGES)
  self.assertIn('reconciled={Reconciled}, inventory={Inventory}',W)
 def test_active_startup_and_refresh_can_consume_shared_rows(self):
  eligible=C.split('var sharedEligible =',1)[1].split(';',1)[0]
  self.assertNotIn('!includeStartupPersonal',eligible)
  self.assertIn('light && !libraryId.HasValue',eligible)
  self.assertIn('!carouselFacts && !watchlistMapping',eligible)
  self.assertEqual(S.count('light:true, includeWatchlist:true, includeStartupPersonal:true'),2)
  fast=C.split('if (sharedRows is not null)',1)[1].split('var membershipStarted',1)[0]
  self.assertIn('startupGeneration >= 0 ? ReadStartupNative(json, cachedHome.anime) : null',fast)
  self.assertIn('includeStartupPersonal: includeStartupPersonal,',C)
  self.assertIn('StartupPersonal = currentPersonal',STORE)
  for key in ('startupProfileHits','startupProfileMisses','sharedHomeStartupAttempts','sharedHomeNotReady','sharedHomeMissingInvalidOrRevision','sharedHomePreferredStorage','sharedHomeDefaultStorage'):
   self.assertIn(key,D)
 def test_warm_reads_reduce_round_trips_without_skipping_permissions(self):
  self.assertIn('WarmCatalogPageSize = 800',S)
  for name,end in [('ReadCachedCatalogAccessAsync','ReadCachedShelfAccessAsync'),('ReadStartupCatalogAsync','RefreshStartupMalAsync')]:
   b=S.split('public async Task<object> '+name,1)[1].split('public async Task<object> '+end,1)[0]
   for term in ('Limit={WarmCatalogPageSize}','if (count == 0) break','start = checked(start + count)','AuthenticatedUserAsync','GetHomeLibrariesAsync','pagination did not advance'):
    self.assertIn(term,b)
  for key in ('startupAccessQuery','startupProfileQuery','startupAccessPages','startupProfilePages','sharedHomeNfo','sharedNfoCompactHits','sharedNfoXmlReads'):
   self.assertIn(key,D)
 def test_technical_startup_omits_personal_only_when_explicit_and_saved(self):
  b=S.split('public async Task<object> ReadStartupCatalogAsync',1)[1].split('public async Task<object> RefreshStartupMalAsync',1)[0]
  for term in ('bool technicalOnly = false','if (stored is not null)','var includePersonal = !technicalOnly || known is not null','ParentId&EnableUserData=false','ParentId,RecursiveItemCount&EnableUserData=true','if (includePersonal && storedById!','personal = authorized[Guid.Parse(row.id)].Personal','if (includePersonal) rows = AttachStartupHistory','personalIncluded: includePersonal','fresh.StartupProfile'):
   self.assertIn(term,b)
  for term in ('AuthenticatedUserAsync','GetHomeLibrariesAsync','authorized.TryGetValue','allowedViews.Contains(view)','parent == currentParent','revision == _languageIndex.Revision'):
   self.assertIn(term,b)
  self.assertIn('light:true, includeWatchlist:true, includeStartupPersonal:true',b)
  A=(ROOT/'Controllers/MisioFlixController.cs').read_text()
  H=(ROOT/'Web/home.js').read_text()
  self.assertIn('[FromQuery] bool technicalOnly = false',A)
  self.assertIn('technicalOnly: technicalOnly',A)
  self.assertIn("request('/catalog/startup?technicalOnly=true','GET'",H)
  self.assertIn('startupRestoreAccepted++',H)
  self.assertIn('startupProfileTechnicalReads',D)
  self.assertIn('startupProfilePersonalReads',D)

 def test_allocation_reduction_preserves_catalog_protocol_and_fresh_reads(self):
  self.assertIn('new HashSet<Guid>(doc.Rows.Length)',STORE)
  self.assertIn('!seen.Add(id)',STORE)
  self.assertIn('new ArrayBufferWriter<byte>(1024)',STORE)
  self.assertIn('writer.Reset(buffer)',STORE)
  self.assertIn('SHA256.HashData(buffer.WrittenSpan, digest)',STORE)
  self.assertIn('StartupCatalogStore.Versions(entries.Values, entry => entry.mal_id)',S)
  self.assertIn('if (updated != personal) rows[i]',S)
  self.assertIn('old.Started > snapshot.Started',STORE)
  self.assertIn('File.Move(tmp, path, true)',STORE)
