#!/usr/bin/env python3
"""Remove only the explicitly retired files from a MisioFlix 173 checkout.
Default: preview. Pass --apply to delete. Never accesses Jellyfin/NAS data.
"""
from pathlib import Path
import argparse
import json

ROOT = Path(__file__).resolve().parents[1]
RETIRED = (
    'src/Jellyfin.Plugin.MisioFlix/Controllers/MisioFlixSimklController.cs',
    'src/Jellyfin.Plugin.MisioFlix/Services/MisioFlixSimklLocalStore.cs',
    'src/Jellyfin.Plugin.MisioFlix/Services/MisioFlixSimklPlaybackHostedService.cs',
    'src/Jellyfin.Plugin.MisioFlix/Services/MisioFlixSimklService.cs',
    'src/Jellyfin.Plugin.MisioFlix/Web/simkl.css',
    'src/Jellyfin.Plugin.MisioFlix/Web/simkl.js',
    'tests/current/member_frame_091.cjs',
    'tests/current/simkl_add_episode_049.cjs',
    'tests/current/simkl_anime_tag_isolation_104.cjs',
    'tests/current/simkl_episode_frames_054.cjs',
    'tests/current/simkl_frames_052.cjs',
    'tests/current/simkl_isolation_046.cjs',
    'tests/current/simkl_login_contract_047.cjs',
    'tests/current/simkl_resilience_056.cjs',
    'tests/current/simkl_route_sync_055.cjs',
    'tests/current/simkl_season_border_053.cjs',
    'tests/current/simkl_season_progress_055.cjs',
    'tests/current/simkl_seasons_048.cjs',
    'tests/current/test_library_roles_simkl_anime_both.py',
    'tests/current/test_simkl_046.py',
    'tests/current/test_simkl_add_episode_049.py',
    'tests/current/test_simkl_anime_tag_104.py',
    'tests/current/test_simkl_backup_playback_050.py',
    'tests/current/test_simkl_episode_frames_054.py',
    'tests/current/test_simkl_frames_052.py',
    'tests/current/test_simkl_jellyfin_toggle_057.py',
    'tests/current/test_simkl_pin_contract_047.py',
    'tests/current/test_simkl_posters_051.py',
    'tests/current/test_simkl_resilience_056.py',
    'tests/current/test_simkl_season_border_053.py',
    'tests/current/test_simkl_season_sync_055.py',
    'tests/current/test_simkl_seasons_048.py',
)

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--apply', action='store_true')
    args = parser.parse_args()
    if json.loads((ROOT / 'meta.json').read_text(encoding='utf-8')).get('version') != '0.4.173.0':
        parser.error('Expected source checkout with meta.json version 0.4.173.0')
    paths = [ROOT / path for path in RETIRED]
    for path in paths:
        if not path.resolve().is_relative_to(ROOT) or (path.exists() and not path.is_file()):
            parser.error(f'Unsafe or non-file path: {path}')
    present = [path for path in paths if path.is_file()]
    for path in present:
        print(('DELETE ' if args.apply else 'WOULD DELETE ') + path.relative_to(ROOT).as_posix())
        if args.apply:
            path.unlink()
    print(f'{len(present)} files; ' + ('removed' if args.apply else 'preview only; pass --apply to remove'))

if __name__ == '__main__':
    main()
