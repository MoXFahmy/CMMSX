#!/usr/bin/env bash
# Release CMX: one version number for the cloud app and the Android app. See docs/VERSIONING.md.
#
#   scripts/release.sh 0.1.0            new version: writes VERSION, builds the signed APK, commits "Release v0.1.0"
#   scripts/release.sh 0.0.0 --no-bump  release the version already in VERSION (first release)
#   scripts/release.sh 0.43.1 --no-shots  a patch release with no screen change: skips the help screenshot check
#                                         (the CHANGELOG section must say "Help screenshots: unchanged from 0.43.0.")
#
# Before running: add a "## [X.Y.Z] - YYYY-MM-DD" section to CHANGELOG.md, add web/src/help/whats-new/X.Y.Z.json, run
# scripts/help-shots.sh X.Y.Z (unless --no-shots) and commit your work.
# Afterwards: push main from GitHub Desktop; the cloud app deploys itself and GitHub then tags the commit vX.Y.Z
# (scripts/tag-release.sh). The APK and release notes are in the Drive folder under Releases/vX.Y.Z/.
#
# Settings (environment): RELEASE_DRIVE_DIR (Drive folder, found automatically otherwise),
# RELEASE_SIGNING_DIR (default: <Drive folder>/_private/android-signing, holding signing.env and the key file).
set -euo pipefail

ROOT=$(cd "$(dirname "$0")/.." && pwd)
cd "$ROOT"
# shellcheck source=scripts/release-lib.sh
source scripts/release-lib.sh

die() { echo "release: $*" >&2; exit 1; }
command -v jq >/dev/null 2>&1 || die "jq is needed for the release checks (brew install jq)."

parse_release_args "$@" || die "usage: scripts/release.sh X.Y.Z [--no-bump] [--no-shots]"
NEW=$RELEASE_NEW
CURRENT=$(tr -d '[:space:]' < VERSION)

[ -z "$(git status --porcelain)" ] || die "the working tree has uncommitted changes; commit or stash them first."
if [ "$RELEASE_NO_BUMP" -eq 1 ]; then
  [ "$NEW" = "$CURRENT" ] || die "--no-bump releases the current version ($CURRENT), not $NEW."
else
  version_gt "$NEW" "$CURRENT" || die "$NEW must be higher than the current version $CURRENT."
fi
if git rev-parse -q --verify "refs/tags/v$NEW" >/dev/null; then die "tag v$NEW already exists."; fi
# GitHub makes the tags, so a released version may be tagged there and not yet here.
if github_tags=$(GIT_TERMINAL_PROMPT=0 git ls-remote --tags origin "refs/tags/v$NEW" 2>/dev/null); then
  [ -z "$github_tags" ] || die "v$NEW is already released (tagged on GitHub)."
else
  echo "release: could not reach GitHub to check for a v$NEW tag; continuing." >&2
fi
changelog_has CHANGELOG.md "$NEW" || die "add a '## [$NEW] - $(date +%Y-%m-%d)' section to CHANGELOG.md first."
whats_new_present web/src/help/whats-new "$NEW" || die "add web/src/help/whats-new/$NEW.json (What's new in English and Arabic) first."
if [ "$RELEASE_NO_SHOTS" -eq 1 ]; then
  PREV=$(prev_patch "$NEW") || die "--no-shots is only for patch releases (X.Y.Z with Z above 0)."
  no_shots_line_ok CHANGELOG.md "$NEW" || die "with --no-shots, the CHANGELOG section must hold the line: Help screenshots: unchanged from $PREV."
else
  shots_match web/src/help/shots "$NEW" || die "the help screenshots are for $(shots_version web/src/help/shots/en.json | grep . || echo missing) (English) and $(shots_version web/src/help/shots/ar.json | grep . || echo missing) (Arabic); run scripts/help-shots.sh $NEW and commit them first."
fi

allow_rc=0
allow_left=$(allowlist_clean web/src/help/allowlist.json) || allow_rc=$?
case $allow_rc in
  0) ;;
  1) die "the help allowlist still has temporary entries: $(tr '\n' ' ' <<< "$allow_left")(write their guides first)." ;;
  3) die "jq is needed for the help allowlist check (brew install jq)." ;;
  *) die "cannot read web/src/help/allowlist.json." ;;
esac

# The owner's check of the new and changed help (the Arabic above all): built now, so a malformed guide or What's new
# file stops the release before anything is built or committed; written to the release folder at the end.
if git rev-parse -q --verify "refs/tags/v$CURRENT" >/dev/null; then
  PREV_TAG="v$CURRENT"
else
  PREV_TAG=$(git describe --tags --abbrev=0 --match 'v[0-9]*' 2>/dev/null || true)
fi
HELP_CHECK=$(help_check_list "$ROOT" web/src/help "$NEW" "$PREV_TAG") || die "could not list the help to check (a malformed guide or What's new file?)."

DRIVE=$(find_drive_dir) || die "Drive folder not found; set RELEASE_DRIVE_DIR to the '1000 CMX' folder."
SIGNING_DIR=${RELEASE_SIGNING_DIR:-$DRIVE/_private/android-signing}
[ -f "$SIGNING_DIR/signing.env" ] || die "no signing.env in $SIGNING_DIR (see docs/VERSIONING.md)."

# Signing settings; a relative key path is relative to the signing folder.
set -a
# shellcheck source=/dev/null
source "$SIGNING_DIR/signing.env"
set +a
case "${CMMS_KEYSTORE:-}" in /*) ;; "") die "signing.env has no CMMS_KEYSTORE." ;; *) CMMS_KEYSTORE="$SIGNING_DIR/$CMMS_KEYSTORE" ;; esac
export CMMS_KEYSTORE
[ -f "$CMMS_KEYSTORE" ] || die "signing key not found: $CMMS_KEYSTORE"

# Build first, so a failed build leaves no commit behind.
if [ "$RELEASE_NO_BUMP" -eq 0 ]; then
  printf '%s\n' "$NEW" > VERSION
  trap 'echo "release: failed; undo the version change with: git checkout VERSION" >&2' ERR
fi
# Push notifications (0.11.0): the Firebase app file from the private folder, when it is there.
FIREBASE_FILE=${RELEASE_FIREBASE_FILE:-$DRIVE/_private/firebase/google-services.json}
if [ -f "$FIREBASE_FILE" ]; then export CMMS_GOOGLE_SERVICES="$FIREBASE_FILE"; else echo "release: no Firebase file — the app is built without push notifications." >&2; fi
mobile/build-apk.sh release
APK="mobile/out/CMX-$NEW.apk"
[ -f "$APK" ] || die "the build did not produce $APK"
BUILT_CODE=$(docker run --rm -v "$ROOT/mobile/out":/out:ro cmms-android-build sh -c "aapt2 dump badging /out/CMX-$NEW.apk" \
  | sed -n "s/.*versionCode='\([0-9]*\)'.*/\1/p" | head -1)
[ "$BUILT_CODE" = "$(version_code "$NEW")" ] || die "APK versionCode $BUILT_CODE, expected $(version_code "$NEW")."
CERTS=$(docker run --rm -v "$ROOT/mobile/out":/out:ro cmms-android-build sh -c "apksigner verify --print-certs /out/CMX-$NEW.apk" 2>&1 || true)
cert_matches "$CERTS" "$RELEASE_CERT_SHA256" || die "the APK is not signed with the release certificate (${RELEASE_CERT_SHA256:0:8}…). Check the signing key in Drive › _private."
trap - ERR

if [ "$RELEASE_NO_BUMP" -eq 0 ]; then
  git add VERSION
  git commit -q -m "Release v$NEW"
fi

OUT="$DRIVE/Releases/v$NEW"
mkdir -p "$OUT"
cp "$APK" "$OUT/"
{
  echo "# CMX $NEW"
  echo
  echo "Released $(date +%Y-%m-%d) · commit $(git rev-parse --short HEAD) · Android versionCode $BUILT_CODE"
  echo
  changelog_section CHANGELOG.md "$NEW"
  echo
  echo "## Install the Android app"
  echo
  echo "1. Open \`CMX-$NEW.apk\` on the phone (from Google Drive or a shared link)."
  echo "2. If asked, allow *Install unknown apps* for Drive or Files, then tap **Install**."
  echo "   Google Play Protect may warn about an app from outside the Play Store; choose to install anyway."
  echo "3. Open **CMX** and sign in with your usual account. A newer version installs over this one and keeps you signed in."
} > "$OUT/RELEASE-NOTES.md"

printf '%s\n' "$HELP_CHECK" > "$OUT/CMX $NEW help to check.md"

echo
echo "Released CMX $NEW"
echo "  APK and notes: Drive > 01 CMMS > 1000 CMX > Releases > v$NEW"
echo "  Help to check (Arabic): $OUT/CMX $NEW help to check.md"
echo "  Next: push main from GitHub Desktop. The cloud app deploys itself, then GitHub tags the commit v$NEW."
