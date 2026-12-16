"""Adds a release to manifest.json. Usage: update_manifest.py VERSION ZIP OWNER/REPO CHANGELOG"""
import datetime
import hashlib
import json
import pathlib
import sys

version, zip_path, repo, changelog = sys.argv[1:5]
path = pathlib.Path("manifest.json")
manifest = json.loads(path.read_text()) if path.exists() else []
if not manifest:
    manifest = [{
        "guid": "7c0d3f5e-2b5a-4b0e-9a61-5d4e8f1c9b27",
        "name": "DoorPip",
        "overview": "UniFi Protect doorbell and camera popups",
        "description": "Shows a UniFi Protect camera in the corner of the screen when someone is at the door.",
        "owner": repo.split("/")[0],
        "category": "General",
        "versions": [],
    }]
plugin = manifest[0]
zip_file = pathlib.Path(zip_path)
entry = {
    "version": version,
    "changelog": changelog,
    "targetAbi": "12.0.0.0",
    "sourceUrl": f"https://github.com/{repo}/releases/download/v{version}/{zip_file.name}",
    "checksum": hashlib.md5(zip_file.read_bytes()).hexdigest(),
    "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
}
plugin["versions"] = [entry] + [v for v in plugin["versions"] if v["version"] != version]
path.write_text(json.dumps(manifest, indent=2) + "\n")
