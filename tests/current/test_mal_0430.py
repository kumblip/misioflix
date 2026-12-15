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
    def test_version(self):
        # MAL account integration was introduced in 0.4.30; version advances
        # must not invalidate feature tests as long as sources are in sync.
        version = json.loads((ROOT/'meta.json').read_text(encoding='utf-8'))['version']
        self.assertRegex(version, r'^\d+\.\d+\.\d+\.\d+$')
        self.assertGreaterEqual(tuple(map(int, version.split('.'))), (0, 4, 30, 0))
        project = (ROOT/'src/Jellyfin.Plugin.MisioFlix/Jellyfin.Plugin.MisioFlix.csproj').read_text(encoding='utf-8')
        self.assertIn(f'<AssemblyVersion>{version}</AssemblyVersion>', project)
        self.assertIn(f'<FileVersion>{version}</FileVersion>', project)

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
