"""MisioFlix MAL v0.4.30: lightweight source regression tests, no secrets or Internet."""
import json
import re
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / 'src' / 'Jellyfin.Plugin.MisioFlix'
CTRL = (SRC/'Controllers/MisioFlixController.cs').read_text(encoding='utf8')
WEB = (SRC/'Web/mal.js').read_text(encoding='utf8')
INJECT = (SRC/'Services/ScriptInjection.cs').read_text(encoding='utf8')
SERVICE = (SRC/'Services/MisioFlixMalService.cs').read_text(encoding='utf8')
REFRESH = (SRC/'Services/MisioFlixMalRefreshHostedService.cs').read_text(encoding='utf8')


class MAL0430(unittest.TestCase):
    def test_connection_is_lightweight(self):
        section = CTRL.split('MalConnection(CancellationToken cancel)',1)[1].split('MalItem(',1)[0]
        self.assertIn('GetConnectionAsync',section)
        self.assertNotIn('ReadAllAsync',section)

    def test_id_from_authorized_nfo(self):
        section = CTRL.split('MalItem(',1)[1].split('[HttpGet("api/mal/connect")]',1)[0]
        self.assertIn('AuthorizedMalIdAsync',section)
        self.assertIn('GetAuthenticatedUserIdAsync',section)
        self.assertIn('refresh',section)
        self.assertIn('ReadItemAsync',section)
        self.assertNotIn('ReadAllAsync',section)

    def test_plugin_serves_module(self):
        self.assertIn('"mal.js" => ("Web.mal.js"',CTRL)
        self.assertIn('assets/mal.js?v=',INJECT)

    def test_home_only_checks_connection(self):
        home=WEB.split('function mountHomeButton()',1)[1].split('function closeDialog()',1)[0]
        self.assertIn('connectionStatus()',home)
        self.assertNotIn("request('/item",home)
        self.assertNotIn('ReadAll',home)

    def test_login_per_user(self):
        self.assertIn('getCurrentUserId',WEB)
        self.assertIn('misioflix-mal-v1:',WEB)
        self.assertIn('onUserSwitch()',WEB)

    def test_manual_pkce_callback(self):
        self.assertIn("window.open(result.url", WEB)
        self.assertIn("'/complete','POST'",WEB)
        self.assertIn("'/callback'",WEB)
        self.assertNotIn('client_secret',WEB)

    def test_oauth_state_and_manual_callback_scope(self):
        start = SERVICE.split('public (string url, string message, bool manual) Start(',1)[1].split('public Task FinishAsync',1)[0]
        self.assertIn('RandomUrlSafe(32)',start)
        self.assertIn('RandomUrlSafe(48)',start)
        self.assertIn('Pending[state] = new AuthPending(UserId(userId)',start)
        self.assertIn('DateTimeOffset.UtcNow.AddMinutes(10)',start)
        self.assertIn('["code_challenge_method"] = "plain"',start)
        manual = SERVICE.split('public async Task FinishManualAsync(',1)[1].split('private async Task FinishCoreAsync(',1)[0]
        for guard in ('UserId(userId)', 'ManualRedirect(redirect)', 'pasted.GetLeftPart(UriPartial.Path)',
                      'pasted.Fragment', 'pasted.UserInfo', 'QueryHelpers.ParseQuery(pasted.Query)',
                      'codes.Count != 1', 'states.Count != 1', 'user, manual: true, cancel'):
            self.assertIn(guard,manual)
        core = SERVICE.split('private async Task FinishCoreAsync(',1)[1].split('private async Task EnsureAccountNotLinkedElsewhereAsync',1)[0]
        for guard in ('pending.Expires < DateTimeOffset.UtcNow', 'pending.UserId != expectedUser',
                      'ManualRedirect(pending.Redirect) != manual', 'currentRedirect, pending.Redirect'):
            self.assertLess(core.index(guard),core.index('Pending.TryRemove(state'))
        self.assertLess(core.index('Pending.TryRemove(state'),core.index('await ExchangeAsync'))
        self.assertRegex(CTRL,r'\[HttpPost\("api/mal/complete"\)\]\s*\[Authorize\]')
        controller = CTRL.split('public async Task<IActionResult> MalComplete(',1)[1].split('[HttpGet("api/mal/callback")]',1)[0]
        self.assertLess(controller.index('GetAuthenticatedUserIdAsync(Request, cancel)'),controller.index('_mal.FinishManualAsync(user, input.RedirectUrl'))
        self.assertIn('expectedUser: null, manual: false',SERVICE)

    def test_oauth_credentials_are_private_and_account_bound(self):
        for guard in ('UserId(userId) + ".json"', 'TokenLocks.GetOrAdd(user', 'ListLocks.GetOrAdd(user',
                      'RandomNumberGenerator.GetBytes', 'File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite)',
                      'File.Move(temp, filename, true)', '"users/@me"'):
            self.assertIn(guard,SERVICE)
        core = SERVICE.split('private async Task FinishCoreAsync(',1)[1].split('private async Task EnsureAccountNotLinkedElsewhereAsync',1)[0]
        self.assertLess(core.index('await AccountLinkGate.WaitAsync'),core.index('EnsureAccountNotLinkedElsewhereAsync(pending.UserId, identity.Id'))
        self.assertLess(core.index('EnsureAccountNotLinkedElsewhereAsync(pending.UserId, identity.Id'),core.index('WriteTokenAsync(pending.UserId'))
        self.assertIn('MalUserId = identity.Id, MalUsername = identity.Username',core)
        self.assertIn('else if (token.MalUserId == malId)',SERVICE)
        switch = WEB.split('function onUserSwitch()',1)[1].split('async function connectionStatus',1)[0]
        for guard in ('connection=null', 'connectionPromise=null', 'detailSessions.clear()', 'detailGeneration++', 'closeDialog()'):
            self.assertIn(guard,switch)

    def test_background_refresh_only_renews_credentials(self):
        refresh = SERVICE.split('public async Task<BackgroundRefreshResult> RefreshInactiveAccountsAsync(',1)[1].split('private async Task<MalIdentity> IdentifyAsync',1)[0]
        for guard in ('TokenLock(user)', 'DateTimeOffset.UtcNow.AddDays(7)', '"refresh_token"',
                      'WriteTokenAsync(user', 'MalUserId = token.MalUserId, MalUsername = token.MalUsername'):
            self.assertIn(guard,refresh)
        for forbidden in ('UpdateAsync(', 'HttpMethod.Patch', 'my_list_status'):
            self.assertNotIn(forbidden,refresh)
        self.assertIn('TimeSpan.FromHours(12)',REFRESH)
        self.assertIn('RefreshInactiveAccountsAsync(stoppingToken)',REFRESH)
        self.assertIn('AddHostedService<MisioFlixMalRefreshHostedService>()',INJECT)

    def test_season_uses_own_mal_id(self):
        # The active resolver verifies the requested season against its parent
        # and reads the season's own season.nfo, rather than selecting an ID in JS.
        self.assertIn("metadata.Type==='Season'?compact(metadata.SeriesId):id",WEB)
        self.assertIn("metadata.Type==='Season'?id:''",WEB)
        self.assertIn('api/mal/resolve?catalogId=',WEB)
        self.assertIn('seasonId:ctx.seasonId||null',WEB)
        self.assertIn('AuthorizedMalIdAsync',CTRL)

    def test_mal_list_write_has_one_authorized_entry_point(self):
        sources={p.relative_to(SRC).as_posix():p.read_text(encoding='utf8')
                 for p in SRC.rglob('*.cs')}
        # Check the whole production tree, not a frozen digest of read-side code.
        for pattern in (r'\.\s*UpdateAsync\s*\([^;]*?\bnew\s+MalUpdate\s*\(',
                        r'\bnew\s+MalUpdate\s*\(',
                        r'\b_mal\s*\.\s*UpdateAsync\s*\('):
            hits=[name for name,text in sources.items() for _ in re.finditer(pattern,text)]
            self.assertEqual(hits,['Controllers/MisioFlixController.cs'],pattern)
        self.assertRegex(CTRL,r'\[HttpPost\("api/mal/update"\)\]\s*\[Authorize\]')
        edit=CTRL.split('public async Task<IActionResult> MalUpdate(',1)[1].split('[HttpGet',1)[0]
        write=edit.index('_mal.UpdateAsync(user,malId,')
        for guard in ('AuthorizedMalIdAsync(Request,input.CatalogId,input.SeasonId,cancel)',
                      'GetAuthenticatedUserIdAsync(Request,cancel)'):
            self.assertLess(edit.index(guard),write)
        self.assertIn('new MalUpdate(input.Status,input.Score,input.EpisodesWatched,input.TimesRewatched)',edit)
        self.assertLess(write,edit.index('_malArchive.CheckDue(user, force:true)'))
        self.assertIn('catch(UnauthorizedAccessException){return Forbid();}',edit)

    def test_mal_transport_mutates_list_only_in_explicit_update(self):
        update=SERVICE.split('public async Task<MalEntry> UpdateAsync(',1)[1].split('private static MalEntry ReadEntry(',1)[0]
        outside=SERVICE.replace(update,'')
        self.assertEqual(re.findall(r'SendJsonAsync\s*\(\s*HttpMethod\.(\w+)',update),['Patch'])
        self.assertIn('$"anime/{malId}/my_list_status", token, fields, cancel',update)
        self.assertGreater(len(re.findall(r'SendJsonAsync\s*\(\s*HttpMethod\.Get',outside)),0)
        self.assertTrue(all(m=='Get' for m in re.findall(r'SendJsonAsync\s*\(\s*HttpMethod\.(\w+)',outside)))
        # Every call must declare its verb explicitly; the declaration is the only exception.
        args=re.findall(r'SendJsonAsync\s*\(\s*([^,\n]+)',SERVICE)
        self.assertEqual(args.count('HttpMethod method'),1)
        self.assertTrue(all(a in ('HttpMethod method','HttpMethod.Get','HttpMethod.Patch') for a in args),args)
        self.assertEqual(args.count('HttpMethod.Patch'),1)
        # POST is OAuth only. No alternative HTTP client write path is allowed here.
        self.assertEqual(re.findall(r'new\s+HttpRequestMessage\s*\(\s*(\w+(?:\.\w+)?)',SERVICE),['HttpMethod.Post','method'])
        exchange=SERVICE.split('private async Task<TokenRecord> ExchangeAsync(',1)[1].split('private async Task WriteTokenAsync(',1)[0]
        self.assertIn('new HttpRequestMessage(HttpMethod.Post, TokenUrl)',exchange)
        self.assertIn('TokenUrl = "https://myanimelist.net/v1/oauth2/token"',SERVICE)
        self.assertIn('ApiUrl = "https://api.myanimelist.net/v2/"',SERVICE)
        self.assertEqual(re.findall(r'_client\s*\.\s*(\w+)\s*\(',SERVICE),['SendAsync','SendAsync'])
        for guard in ('UserId(userId)','ListLock(user)','AccessAsync(user, cancel)','await gate.WaitAsync(cancel)'):
            self.assertLess(update.index(guard),update.index('SendJsonAsync(HttpMethod.Patch'))
        self.assertLess(update.index('SendJsonAsync(HttpMethod.Patch'),update.index('finally { gate.Release(); }'))
        self.assertIn('if (fields.Count == 0) throw',update)
        for field in ('Score','EpisodesWatched','TimesRewatched'):
            self.assertIn('if (value.'+field+'.HasValue)',update)
        for p in SRC.rglob('*.cs'):
            if p.name!='MisioFlixMalService.cs':
                text=p.read_text(encoding='utf8')
                self.assertNotIn('api.myanimelist.net',text,p)
                self.assertNotRegex(text,r'/my_list_status\b',str(p))

    def test_browser_only_calls_list_update_from_form_submit(self):
        editor=WEB.split('  function renderEntry(',1)[1].split('  window.MisioFlixMountPopupMal=',1)[0]
        submit=editor.split("form.addEventListener('submit',async event=>{",1)[1].split("refresh.addEventListener('click'",1)[0]
        self.assertIn("save.type='submit'",editor)
        self.assertIn("if(!form.isConnected||!isSame()||save.disabled)return;",submit)
        self.assertIn("request('/update','POST'",submit)
        self.assertEqual(WEB.count("request('/update','POST'"),1)
        self.assertNotRegex(WEB,r'\.\s*(?:requestSubmit|submit)\s*\(')
        for p in (SRC/'Web').rglob('*'):
            if p.suffix not in ('.js','.html'): continue
            text=p.read_text(encoding='utf8')
            self.assertNotIn('api.myanimelist.net',text,p)
            self.assertNotIn('api/mal/update',text,p)
            if p.name!='mal.js':
                self.assertNotRegex(text,r"""['"]/update['"]\s*,\s*['"]POST['"]""",str(p))

    def test_explicit_write_refresh_only(self):
        self.assertIn("'/update','POST'",WEB)
        self.assertIn('&refresh=true',WEB)
        self.assertIn('&refresh=false',WEB)
        self.assertIn('cacheTime=60*60*1000',WEB)

    def test_no_rewrite_of_nfo_or_player(self):
        self.assertNotIn('File.WriteAllText',CTRL)
        self.assertNotIn('playback/set',WEB)
        self.assertNotIn('markPlayed',WEB)


if __name__ == '__main__':
    unittest.main()
