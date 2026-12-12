#!/usr/bin/env python3
"""Add a release to manifest.json, the plugin repository file Jellyfin reads.

usage: update-manifest.py <zip> <version> <sourceUrl> [changelog]
"""
import datetime as dt
import hashlib
import json
import sys
from pathlib import Path

GUID = "6f0c3a1e-8d2b-4b7a-9c55-2e4f1d7a9b31"
TARGET_ABI = "12.0.0.0"

zip_path, version, url = sys.argv[1:4]
changelog = sys.argv[4] if len(sys.argv) > 4 else ""
manifest_path = Path(__file__).resolve().parent.parent / "manifest.json"

manifest = json.loads(manifest_path.read_text()) if manifest_path.exists() else []
plugin = next((p for p in manifest if p["guid"] == GUID), None)
if plugin is None:
    plugin = {
        "guid": GUID,
        "name": "Media Insights",
        "description": "Uses the Claude API to write a critics' consensus, mood, heads-up, awards summary, trivia and plot summaries for films and shows, with translations and localized titles and taglines, and finds library connections for person pages (directors, frequent co-stars, recurring collections) from the library alone. Serves everything through the Jellyfin API for third-party clients.",
        "overview": "Critics' consensus, plots, mood, awards, trivia and library connections for third-party clients",
        "owner": "perlingon",
        "category": "Metadata",
        "versions": [],
    }
    manifest.append(plugin)

plugin["description"] = "Uses the Claude API to write a critics' consensus, mood, heads-up, awards summary, trivia and plot summaries for films and shows, with translations and localized titles and taglines, and finds library connections for person pages (directors, frequent co-stars, recurring collections) from the library alone. Serves everything through the Jellyfin API for third-party clients."
plugin["overview"] = "Critics' consensus, plots, mood, awards, trivia and library connections for third-party clients"
plugin["imageUrl"] = "https://raw.githubusercontent.com/perlingon/jellyfin-plugin-media-insights/main/assets/thumb.png"
plugin["versions"] = [v for v in plugin["versions"] if v["version"] != version]
plugin["versions"].insert(0, {
    "version": version,
    "changelog": changelog,
    "targetAbi": TARGET_ABI,
    "sourceUrl": url,
    "checksum": hashlib.md5(Path(zip_path).read_bytes()).hexdigest(),
    "timestamp": dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
})
manifest_path.write_text(json.dumps(manifest, indent=2) + "\n")
print(f"manifest.json: {version} -> {url}")
