#!/usr/bin/env bash
# Helpers for scripts/release.sh (sourced; no side effects). Tested by scripts/test-release.sh.

# is_semver <v>: X.Y.Z with non-negative integers and no leading zeros.
is_semver() {
  [[ "${1:-}" =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]]
}

# version_gt <a> <b>: true when a is a higher version than b.
version_gt() {
  local a1 a2 a3 b1 b2 b3
  IFS=. read -r a1 a2 a3 <<<"$1"
  IFS=. read -r b1 b2 b3 <<<"$2"
  ((a1 != b1)) && { ((a1 > b1)); return; }
  ((a2 != b2)) && { ((a2 > b2)); return; }
  ((a3 > b3))
}

# version_code <v>: Android versionCode = major*1,000,000 + minor*1,000 + patch + 1 (0.0.0 -> 1). Same formula as
# mobile/android/app/build.gradle; release.sh checks the built APK against it.
version_code() {
  local m n p
  IFS=. read -r m n p <<<"$1"
  echo $((m * 1000000 + n * 1000 + p + 1))
}

# changelog_has <file> <v>: the file has a "## [v]" heading.
changelog_has() {
  grep -qE "^## \[${2//./\\.}\]" "$1"
}

# changelog_section <file> <v>: the body of version v's section (without its heading or surrounding blank lines).
changelog_section() {
  awk -v v="$2" '
    index($0, "## [" v "]") == 1 { on = 1; next }
    on && /^## \[/ { exit }
    on { lines[++n] = $0 }
    END {
      first = 1; while (first <= n && lines[first] ~ /^[[:space:]]*$/) first++
      last = n;  while (last >= first && lines[last] ~ /^[[:space:]]*$/) last--
      for (i = first; i <= last; i++) print lines[i]
    }' "$1"
}

# find_drive_dir: the shared Drive folder for release outputs. $RELEASE_DRIVE_DIR when set, else the single
# "01 CMMS/1000 CMX" folder under Google Drive for desktop. The path is found, never written in scripts, because it
# contains the account name.
find_drive_dir() {
  if [ -n "${RELEASE_DRIVE_DIR:-}" ]; then
    [ -d "$RELEASE_DRIVE_DIR" ] && { echo "$RELEASE_DRIVE_DIR"; return 0; }
    return 1
  fi
  local matches=()
  for d in "$HOME"/Library/CloudStorage/GoogleDrive-*/"My Drive/01 CMMS/1000 CMX"; do
    [ -d "$d" ] && matches+=("$d")
  done
  [ "${#matches[@]}" -eq 1 ] || return 1
  echo "${matches[0]}"
}

# The release certificate's SHA-256 fingerprint (public; the key itself stays in Drive › _private). Phones only accept
# updates signed with this certificate.
# shellcheck disable=SC2034 # used by release.sh
RELEASE_CERT_SHA256=8a39a5a907f74fe56ec8f1e9fd3bbc2bc39f4fe0b705b30e8455ecafd019e4b1

# cert_matches <apksigner verify --print-certs output> <expected sha-256>: the first signer is the expected certificate.
cert_matches() {
  local got
  got=$(printf '%s\n' "$1" | sed -n 's/^Signer #1 certificate SHA-256 digest: *\([0-9a-f]*\).*/\1/p' | head -1)
  [ -n "$got" ] && [ "$got" = "$2" ]
}

# parse_release_args <args of release.sh>: X.Y.Z first, then --no-bump and --no-shots in any order, each at most once.
# Sets RELEASE_NEW, RELEASE_NO_BUMP and RELEASE_NO_SHOTS (0 or 1); returns 1 on a missing or malformed version or an
# unknown or repeated option.
parse_release_args() {
  RELEASE_NEW=${1:-}
  RELEASE_NO_BUMP=0
  RELEASE_NO_SHOTS=0
  is_semver "$RELEASE_NEW" || return 1
  shift
  local arg
  for arg in "$@"; do
    case "$arg" in
      --no-bump) [ "$RELEASE_NO_BUMP" -eq 0 ] || return 1; RELEASE_NO_BUMP=1 ;;
      --no-shots) [ "$RELEASE_NO_SHOTS" -eq 0 ] || return 1; RELEASE_NO_SHOTS=1 ;;
      *) return 1 ;;
    esac
  done
}

# prev_patch <X.Y.Z>: echoes X.Y.(Z-1); returns 1 when Z is 0 (a patch release has a previous patch).
prev_patch() {
  local x y z
  IFS=. read -r x y z <<<"$1"
  [ "$z" -gt 0 ] 2>/dev/null || return 1
  echo "$x.$y.$((z - 1))"
}

# whats_new_present <dir> <v>: <dir>/<v>.json exists and its .version is v.
whats_new_present() {
  [ -f "$1/$2.json" ] && [ "$(jq -r '.version // empty' "$1/$2.json" 2>/dev/null)" = "$2" ]
}

# shots_version <manifest>: the manifest's .version, or nothing when the file is missing or unreadable.
shots_version() {
  [ -f "$1" ] || return 0
  jq -r '.version // empty' "$1" 2>/dev/null || true
}

# shots_match <dir> <v>: both help screenshot manifests (en.json and ar.json) are for version v.
shots_match() {
  [ "$(shots_version "$1/en.json")" = "$2" ] && [ "$(shots_version "$1/ar.json")" = "$2" ]
}

# no_shots_line_ok <changelog> <v>: v is a patch release and its CHANGELOG section holds the exact line
# "Help screenshots: unchanged from X.Y.(Z-1)." (grep reads all its input, never -q: under pipefail an early exit
# would kill the writer with SIGPIPE and fail the pipeline.)
no_shots_line_ok() {
  local prev
  prev=$(prev_patch "$2") || return 1
  changelog_section "$1" "$2" | grep -xF "Help screenshots: unchanged from $prev." >/dev/null
}

# _md_rows: reads lines of tab-separated fields on stdin and prints them as Markdown table rows (pipes escaped).
_md_rows() {
  awk -F'\t' '{ out = "|"; for (i = 1; i <= NF; i++) { gsub(/\|/, "\\|", $i); out = out " " $i " |" } print out }'
}

# help_check_list <repo> <help dir relative to the repo> <v> <previous tag or empty>: prints the Markdown "help to
# check" file for the owner: guides that are new in v or changed since the tag (every guide without a tag) and the
# items of What's new files new or changed since the tag. Read-only (git diff, jq).
help_check_list() {
  local repo=$1 help=$2 v=$3 tag=${4:-} changed_guides="" changed_wn="" f rel row since guides="" items="" n_g n_i ver
  if [ -n "$tag" ] && git -C "$repo" rev-parse -q --verify "$tag^{commit}" >/dev/null 2>&1; then
    changed_guides=$(git -C "$repo" diff --name-only "$tag" HEAD -- "$help/guides")
    changed_wn=$(git -C "$repo" diff --name-only "$tag" HEAD -- "$help/whats-new")
  else
    tag=""
  fi

  if [ -d "$repo/$help/guides" ]; then
    while IFS= read -r f; do
      rel=${f#"$repo"/}
      since=$(jq -r '.since // empty' "$f") || return 1
      if [ -z "$tag" ] || [ "$since" = "$v" ] || printf '%s\n' "$changed_guides" | grep -xF "$rel" >/dev/null; then
        row=$(jq -r '[.id, .title.en, .title.ar, "/help/" + .id] | @tsv' "$f") || return 1
        guides="$guides$row"$'\n'
      fi
    done < <(find "$repo/$help/guides" -type f -name '*.json' | sort)
    guides=$(printf '%s' "$guides" | sed '/^$/d' | sort -t$'\t' -k1,1)
  fi

  if [ -d "$repo/$help/whats-new" ]; then
    while IFS= read -r ver; do
      f="$repo/$help/whats-new/$ver.json"
      rel="$help/whats-new/$ver.json"
      if [ -z "$tag" ] || printf '%s\n' "$changed_wn" | grep -xF "$rel" >/dev/null; then
        row=$(jq -r '.version as $v | .items[]? | [$v, .title.en, .title.ar] | @tsv' "$f") || return 1
        items="$items$row"$'\n'
      fi
    done < <(find "$repo/$help/whats-new" -type f -name '*.json' | sed 's|.*/||; s|\.json$||' | sort -t. -k1,1n -k2,2n -k3,3n)
    items=$(printf '%s' "$items" | sed '/^$/d')
  fi

  n_g=0; [ -z "$guides" ] || n_g=$(printf '%s\n' "$guides" | wc -l | tr -d ' ')
  n_i=0; [ -z "$items" ] || n_i=$(printf '%s\n' "$items" | wc -l | tr -d ' ')

  echo "# CMX $v help to check"
  echo
  echo "Open each in the app, check the Arabic, and note fixes for the next patch."
  echo
  echo "## Guides ($n_g)"
  echo
  echo "| Id | English title | Arabic title | Link |"
  echo "|---|---|---|---|"
  [ -z "$guides" ] || printf '%s\n' "$guides" | _md_rows
  echo
  echo "## What's new ($n_i)"
  echo
  echo "| Release | English title | Arabic title |"
  echo "|---|---|---|"
  [ -z "$items" ] || printf '%s\n' "$items" | _md_rows
}

# allowlist_clean FILE
# 0 when no entry of the help allowlist FILE is temporary (a reason starting "Help 1 " or "Help 2 ").
# Otherwise prints those screens, one per line, and returns 1. Returns 2 when FILE is missing or not JSON, 3 when jq is not installed.
allowlist_clean() {
  local file="$1" left
  command -v jq >/dev/null || return 3
  [ -f "$file" ] || return 2
  left=$(jq -r '.[] | select((.reason // "") | test("^Help [12] ")) | .screen' "$file" 2>/dev/null) || return 2
  [ -z "$left" ] && return 0
  printf '%s\n' "$left"
  return 1
}
