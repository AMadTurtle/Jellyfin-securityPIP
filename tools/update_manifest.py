"""Keeps manifest.json in step with the releases.

update_manifest.py VERSION ZIP OWNER/REPO CHANGELOG   adds VERSION, or replaces it if it is listed
update_manifest.py --check VERSION ZIP                exits 0 if VERSION is listed with ZIP's checksum
"""
import datetime
import hashlib
import json
import pathlib
import sys

GUID = "7c0d3f5e-2b5a-4b0e-9a61-5d4e8f1c9b27"
path = pathlib.Path("manifest.json")


def load():
    return json.loads(path.read_text()) if path.exists() else []


def checksum(zip_path):
    return hashlib.md5(pathlib.Path(zip_path).read_bytes()).hexdigest()


if sys.argv[1] == "--check":
    version, zip_path = sys.argv[2:4]
    listed = [v for p in load() if p.get("guid") == GUID for v in p["versions"]]
    sys.exit(0 if any(v["version"] == version and v["checksum"] == checksum(zip_path) for v in listed) else 1)

version, zip_path, repo, changelog = sys.argv[1:5]
manifest = load()
plugin = next((p for p in manifest if p.get("guid") == GUID), None)
if plugin is None:
    plugin = {
        "guid": GUID,
        "name": "DoorPip",
        "overview": "UniFi Protect doorbell and camera popups",
        "description": "Shows a UniFi Protect camera in the corner of the screen when someone is at the door.",
        "owner": repo.split("/")[0],
        "category": "General",
        "versions": [],
    }
    manifest.append(plugin)
zip_name = pathlib.Path(zip_path).name
entry = {
    "version": version,
    "changelog": changelog,
    "targetAbi": "12.0.0.0",
    "sourceUrl": f"https://github.com/{repo}/releases/download/v{version}/{zip_name}",
    "checksum": checksum(zip_path),
    "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
}
plugin["versions"] = [entry] + [v for v in plugin["versions"] if v["version"] != version]
path.write_text(json.dumps(manifest, indent=2) + "\n")
