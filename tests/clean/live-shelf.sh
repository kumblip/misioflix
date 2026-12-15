#!/usr/bin/env bash
set -euo pipefail
work="$(mktemp -d "$RUNNER_TEMP/mf-live.XXXXXXXX")"
mkdir -p "$work/config" "$work/cache" "$work/media/A" "$work/media/B" "$work/media/nfo-watch"
# No real media, public metadata, personal accounts or server mounts.
# Use the bundled FFmpeg from the exact server image; no runner package required.
fixture_ffmpeg() {
  docker run --rm --user "$(id -u):$(id -g)" -v "$work:/fixture" --entrypoint /usr/lib/jellyfin-ffmpeg/ffmpeg jellyfin/jellyfin:12.4 "$@"
}
fixture_ffmpeg -hide_banner -loglevel error -f lavfi -i color=c=blue:s=320x240:r=10 -t 1 -c:v libx264 -pix_fmt yuv420p /fixture/clip.mp4
fixture_ffmpeg -hide_banner -loglevel error -f lavfi -i color=c=blue:s=320x480 -frames:v 1 -threads 1 /fixture/poster.jpg
for lib in A B; do
  for i in $(seq -w 1 12); do
    name="MF Fixture $lib $i"
    dir="$work/media/$lib/$name"
    mkdir -p "$dir"
    cp "$work/clip.mp4" "$dir/$name.mp4"
    cp "$work/poster.jpg" "$dir/poster.jpg"
    printf '<movie><title>%s</title><plot>Local test fixture</plot><year>2025</year><genre>Drama</genre><lockdata>true</lockdata></movie>' "$name" > "$dir/$name.nfo"
  done
done
version="${MF_LIVE_PLUGIN_VERSION:-$(python3 -c 'import json; print(json.load(open("meta.json"))["version"])')}"
mkdir -p "$work/config/plugins/MisioFlix_$version" "$work/config/plugins/configurations"
cp "${MF_LIVE_PLUGIN_DLL:-src/Jellyfin.Plugin.MisioFlix/bin/Release/net10.0/Jellyfin.Plugin.MisioFlix.dll}" "$work/config/plugins/MisioFlix_$version/"
# Jellyfin normally resolves its own assemblies, including SQLite.
cat > "$work/config/plugins/configurations/Jellyfin.Plugin.MisioFlix.xml" <<'XML'
<?xml version="1.0" encoding="utf-8"?>
<PluginConfiguration>
  <Enabled>true</Enabled>
  <AutoCheckUpdates>false</AutoCheckUpdates>
  <AutoSyncNfoCollections>false</AutoSyncNfoCollections>
  <AutoRefreshLanguageFlags>false</AutoRefreshLanguageFlags>
  <AnimeRoot>/media/nfo-watch</AnimeRoot>
  <AnimeOriginalRoot>/media/nfo-watch</AnimeOriginalRoot>
  <JellyfinLoopbackUrl>http://127.0.0.1:8096</JellyfinLoopbackUrl>
</PluginConfiguration>
XML
docker run -d --name mf-clean-live -p 127.0.0.1:18096:8096 \
  -v "$work/config:/config" -v "$work/cache:/cache" -v "$work/media:/media:ro" jellyfin/jellyfin:12.4
MF_LIVE_WORK="$work" MF_LIVE_ORIGIN=http://127.0.0.1:18096 node tests/clean/live-shelf.cjs
