#!/usr/bin/env bash
# Publishes VERSION as a GitHub release if it is new, then makes sure manifest.json on main lists it.
# Safe to run again: a version missing from the manifest is added even when its release already exists.
set -euo pipefail
version=$1
tag="v$version"
zip="doorpip_$version.zip"

if gh release view "$tag" >/dev/null 2>&1; then
  echo "$tag is already released"
else
  gh release create "$tag" "$zip" --title "$tag" --notes "$(git log -1 --pretty=%B)"
fi

# The manifest has to match the file that was published, which may come from an earlier build.
rm -rf published
mkdir published
gh release download "$tag" --pattern "$zip" --dir published
notes=$(gh release view "$tag" --json body --jq .body)

git config user.name "github-actions[bot]"
git config user.email "41898282+github-actions[bot]@users.noreply.github.com"
for attempt in 1 2 3 4 5; do
  # Start from the newest main, so a commit pushed while this build ran isn't overwritten or refused.
  git fetch --quiet origin main
  git reset --quiet --hard origin/main
  if python3 tools/update_manifest.py --check "$version" "published/$zip"; then
    echo "manifest.json lists $version"
    exit 0
  fi
  python3 tools/update_manifest.py "$version" "published/$zip" "$GITHUB_REPOSITORY" "$notes"
  git add manifest.json
  git commit --quiet -m "Add $tag to the plugin manifest"
  if git push --quiet origin HEAD:main; then
    echo "manifest.json now lists $version"
    exit 0
  fi
  echo "main changed while this ran; trying again"
  sleep $((attempt * 3))
done
echo "::error::Could not add $version to manifest.json"
exit 1
