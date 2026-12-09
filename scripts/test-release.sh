#!/usr/bin/env bash
# Tests for scripts/release-lib.sh and scripts/tag-release.sh. Run: bash scripts/test-release.sh
set -u
cd "$(dirname "$0")" || exit 1
# shellcheck source=scripts/release-lib.sh
source ./release-lib.sh

failures=0
check() { # check <description> <expected exit: 0|1> <command...>
  local desc=$1 want=$2; shift 2
  "$@" >/dev/null 2>&1; local got=$?
  [ "$got" -ne 0 ] && got=1
  if [ "$got" -eq "$want" ]; then echo "ok   $desc"; else echo "FAIL $desc (exit $got, wanted $want)"; failures=$((failures + 1)); fi
}
equals() { # equals <description> <expected> <actual>
  if [ "$2" = "$3" ]; then echo "ok   $1"; else printf 'FAIL %s\n  expected: %q\n  actual:   %q\n' "$1" "$2" "$3"; failures=$((failures + 1)); fi
}
contains() { # contains <description> <text> <output>
  case $3 in *"$2"*) echo "ok   $1" ;; *) printf 'FAIL %s\n  wanted to find: %s\n  in: %s\n' "$1" "$2" "$3"; failures=$((failures + 1)) ;; esac
}
not_contains() { # not_contains <description> <text> <output>
  case $3 in *"$2"*) printf 'FAIL %s\n  found: %s\n  in: %s\n' "$1" "$2" "$3"; failures=$((failures + 1)) ;; *) echo "ok   $1" ;; esac
}

check "0.0.0 is a version"        0 is_semver 0.0.0
check "1.10.3 is a version"       0 is_semver 1.10.3
check "01.0.0 is not (leading 0)" 1 is_semver 01.0.0
check "1.0 is not"                1 is_semver 1.0
check "1.0.0-beta is not"         1 is_semver 1.0.0-beta
check "empty is not"              1 is_semver ""

check "0.0.1 > 0.0.0"             0 version_gt 0.0.1 0.0.0
check "0.1.0 > 0.0.9"             0 version_gt 0.1.0 0.0.9
check "0.10.0 > 0.9.0"            0 version_gt 0.10.0 0.9.0
check "1.0.0 > 0.99.99"           0 version_gt 1.0.0 0.99.99
check "0.0.0 is not > 0.0.0"      1 version_gt 0.0.0 0.0.0
check "0.0.1 is not > 0.1.0"      1 version_gt 0.0.1 0.1.0

# The APK must be signed with the release certificate (a lost or swapped key would make phones refuse the update).
signed_ok='Signer #1 certificate DN: CN=4C Systems
Signer #1 certificate SHA-256 digest: 8a39a5a907f74fe56ec8f1e9fd3bbc2bc39f4fe0b705b30e8455ecafd019e4b1
Signer #1 certificate SHA-1 digest: 0000'
signed_other='Signer #1 certificate SHA-256 digest: 1111111111111111111111111111111111111111111111111111111111111111'
check "the release certificate is accepted"     0 cert_matches "$signed_ok" 8a39a5a907f74fe56ec8f1e9fd3bbc2bc39f4fe0b705b30e8455ecafd019e4b1
check "another certificate is refused"          1 cert_matches "$signed_other" 8a39a5a907f74fe56ec8f1e9fd3bbc2bc39f4fe0b705b30e8455ecafd019e4b1
check "an unsigned APK is refused"              1 cert_matches "DOES NOT VERIFY" 8a39a5a907f74fe56ec8f1e9fd3bbc2bc39f4fe0b705b30e8455ecafd019e4b1

tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
cat > "$tmp/CHANGELOG.md" <<'EOF'
# Changelog

## [0.1.0] - 2026-12-01

### Added
- Offline work orders.

## [0.0.0] - 2026-11-19

### Added
- Everything so far.
EOF
check "changelog has 0.1.0"       0 changelog_has "$tmp/CHANGELOG.md" 0.1.0
check "changelog has 0.0.0"       0 changelog_has "$tmp/CHANGELOG.md" 0.0.0
check "changelog lacks 0.0.1"     1 changelog_has "$tmp/CHANGELOG.md" 0.0.1
equals "section 0.1.0 body" "$(printf '### Added\n- Offline work orders.')" "$(changelog_section "$tmp/CHANGELOG.md" 0.1.0)"
equals "section 0.0.0 body" "$(printf '### Added\n- Everything so far.')" "$(changelog_section "$tmp/CHANGELOG.md" 0.0.0)"

mkdir -p "$tmp/drive"
equals "drive dir from RELEASE_DRIVE_DIR" "$tmp/drive" "$(RELEASE_DRIVE_DIR="$tmp/drive" find_drive_dir)"
check "missing RELEASE_DRIVE_DIR fails" 1 env RELEASE_DRIVE_DIR="$tmp/nope" bash -c 'source ./release-lib.sh; find_drive_dir'

equals "version code 0.0.0" "1" "$(version_code 0.0.0)"
equals "version code 1.2.3" "1002004" "$(version_code 1.2.3)"

# ---- scripts/tag-release.sh: after a deploy, CI tags the commit; here a throwaway bare repo stands in for GitHub ----
export GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1
export GIT_AUTHOR_NAME=test GIT_AUTHOR_EMAIL=test@example.invalid GIT_COMMITTER_NAME=test GIT_COMMITTER_EMAIL=test@example.invalid
tag_script="$PWD/tag-release.sh"
work="$tmp/work"
git init -q --bare "$tmp/origin.git"
git init -q -b main "$work"
git -C "$work" remote add origin "$tmp/origin.git"
commit_version() { # commit_version <version>: commits VERSION=<version> and prints the commit
  printf '%s\n' "$1" > "$work/VERSION"
  git -C "$work" add VERSION && git -C "$work" commit -q --allow-empty -m "VERSION $1" && git -C "$work" rev-parse HEAD
}
tag_release() { (cd "$work" && bash "$tag_script" "$@"); }
github_tag() { git -C "$work" ls-remote origin "refs/tags/$1" | cut -f1; }           # the tag object on "GitHub"
github_tag_commit() { git -C "$work" ls-remote origin "refs/tags/$1^{}" | cut -f1; } # the commit it marks

c1=$(commit_version 0.0.1)
check "a deployed new version is tagged" 0 tag_release "$c1"
equals "v0.0.1 marks the deployed commit on GitHub" "$c1" "$(github_tag_commit v0.0.1)"
first_tag=$(github_tag v0.0.1)
equals "v0.0.1 is an annotated tag" "tag" "$(git -C "$work" cat-file -t "$first_tag" 2>/dev/null)"
check "deploying the same commit again succeeds" 0 tag_release "$c1"
again=$(tag_release "$c1" 2>&1)
contains "deploying it again says the tag is on the commit" "is already on ${c1:0:7}" "$again"
not_contains "deploying it again does not warn" "::warning::" "$again"
equals "deploying it again leaves the tag alone" "$first_tag" "$(github_tag v0.0.1)"

c2=$(commit_version 0.0.1)
check "a later commit with an unchanged VERSION still deploys" 0 tag_release "$c2"
equals "it does not move v0.0.1" "$c1" "$(github_tag_commit v0.0.1)"
check "it warns that the deploy is not a release" 0 bash -c "cd '$work' && bash '$tag_script' '$c2' | grep -q '::warning::.*not a release'"
later=$(tag_release "$c2" 2>&1)
contains "the warning names the commit the tag is on" "v0.0.1 is already on ${c1:0:7}" "$later"
not_contains "the warning does not name the tag object" "${first_tag:0:7}" "$later"

c3=$(commit_version 1.0)
check "a malformed VERSION fails" 1 tag_release "$c3"
equals "no tag is made for it" "" "$(git -C "$work" ls-remote --tags origin | grep -v 'v0\.0\.1')"
check "no commit given fails" 1 tag_release

# ---- 0.43.0: help checks (What's new, screenshots, --no-shots, the owner's check list) ----
t22=$(mktemp -d)
args_result() { parse_release_args "$@" && echo "$RELEASE_NEW $RELEASE_NO_BUMP $RELEASE_NO_SHOTS"; }
equals "args: version only" "0.43.0 0 0" "$(args_result 0.43.0)"
equals "args: --no-shots --no-bump" "0.43.1 1 1" "$(args_result 0.43.1 --no-shots --no-bump)"
equals "args: --no-bump --no-shots" "0.43.1 1 1" "$(args_result 0.43.1 --no-bump --no-shots)"
equals "args: --no-shots only" "0.43.1 0 1" "$(args_result 0.43.1 --no-shots)"
check "args: a repeated flag fails" 1 parse_release_args 0.43.1 --no-shots --no-shots
check "args: an unknown option fails" 1 parse_release_args 0.43.0 --bogus
check "args: a flag without a version fails" 1 parse_release_args --no-shots
check "args: a short version fails" 1 parse_release_args 0.43
check "args: no arguments fails" 1 parse_release_args

equals "prev_patch 0.43.1" "0.43.0" "$(prev_patch 0.43.1)"
equals "prev_patch 1.0.10" "1.0.9" "$(prev_patch 1.0.10)"
check "prev_patch 0.43.0 fails" 1 prev_patch 0.43.0

mkdir -p "$t22/wn"
printf '{"version":"0.43.0","date":"2026-12-07","items":[]}\n' > "$t22/wn/0.43.0.json"
printf '{"version":"0.42.0","date":"2026-12-01","items":[]}\n' > "$t22/wn/0.43.1.json"
check "whats_new_present: matching file passes" 0 whats_new_present "$t22/wn" 0.43.0
check "whats_new_present: missing file fails" 1 whats_new_present "$t22/wn" 0.44.0
check "whats_new_present: wrong version inside fails" 1 whats_new_present "$t22/wn" 0.43.1

mkdir -p "$t22/s1" "$t22/s2" "$t22/s3" "$t22/s4"
for l in en ar; do printf '{"version":"0.43.0"}\n' > "$t22/s1/$l.json"; printf '{"version":"0.0.0"}\n' > "$t22/s3/$l.json"; done
printf '{"version":"0.43.0"}\n' > "$t22/s2/en.json"; printf '{"version":"0.42.0"}\n' > "$t22/s2/ar.json"
printf '{"version":"0.43.0"}\n' > "$t22/s4/en.json"
equals "shots_version reads the version" "0.43.0" "$(shots_version "$t22/s1/en.json")"
equals "shots_version of a missing file is empty" "" "$(shots_version "$t22/nope.json")"
check "shots_match: both at 0.43.0 pass" 0 shots_match "$t22/s1" 0.43.0
check "shots_match: ar at 0.42.0 fails" 1 shots_match "$t22/s2" 0.43.0
check "shots_match: 0.0.0 fails" 1 shots_match "$t22/s3" 0.43.0
check "shots_match: a missing manifest fails" 1 shots_match "$t22/s4" 0.43.0

cat > "$t22/CHANGELOG.md" <<'EOT'
## [0.43.1] - 2026-12-08

### Fixed
- A thing.

Help screenshots: unchanged from 0.43.0.

## [0.43.2] - 2026-12-09

### Fixed
- Another thing.

## [0.43.3] - 2026-12-10

Help screenshots: unchanged from 0.42.9.

## [0.44.0] - 2026-12-11

Help screenshots: unchanged from 0.43.9.
EOT
check "no_shots_line_ok: the line passes" 0 no_shots_line_ok "$t22/CHANGELOG.md" 0.43.1
check "no_shots_line_ok: no line fails" 1 no_shots_line_ok "$t22/CHANGELOG.md" 0.43.2
check "no_shots_line_ok: the wrong previous version fails" 1 no_shots_line_ok "$t22/CHANGELOG.md" 0.43.3
check "no_shots_line_ok: X.Y.0 fails" 1 no_shots_line_ok "$t22/CHANGELOG.md" 0.44.0

# help_check_list over a throwaway repo
hr="$t22/repo"
git init -q -b main "$hr"
mkdir -p "$hr/web/src/help/guides/tech" "$hr/web/src/help/whats-new"
guide() { # guide <id> <since> <en> <ar>
  printf '{"id":"%s","since":"%s","title":{"en":"%s","ar":"%s"}}\n' "$1" "$2" "$3" "$4" > "$hr/web/src/help/guides/tech/$1.json"
}
wn_file() { # wn_file <version> <en title> <ar title>
  printf '{"version":"%s","date":"2026-12-07","items":[{"roles":["all"],"title":{"en":"%s","ar":"%s"},"text":{"en":"x","ar":"س"}}]}\n' "$1" "$2" "$3" > "$hr/web/src/help/whats-new/$1.json"
}
row_of() { printf '%s\n' "$2" | awk -v pat="$1" 'index($0, pat) { print NR; exit }'; } # line number of the first line holding pat
guide tech-a 0.42.0 "Guide A" "دليل أ"
guide tech-b 0.42.0 "Guide B" "دليل ب"
guide tech-d 0.43.0 "Guide D" "دليل د"
wn_file 0.42.0 "Old thing" "شيء قديم"
git -C "$hr" add -A && git -C "$hr" commit -q -m one && git -C "$hr" tag v0.42.0
guide tech-b 0.42.0 "Guide B edited" "دليل ب معدل"
guide tech-c 0.43.0 "Guide C" "دليل ج"
wn_file 0.43.0 "New thing" "شيء جديد"
git -C "$hr" add -A && git -C "$hr" commit -q -m two
out=$(help_check_list "$hr" web/src/help 0.43.0 v0.42.0)
contains "check list: title" "# CMX 0.43.0 help to check" "$out"
contains "check list: guide count" "## Guides (3)" "$out"
contains "check list: changed guide is listed" "tech-b" "$out"
contains "check list: new guide is listed" "tech-c" "$out"
contains "check list: unchanged guide with since 0.43.0 is listed" "tech-d" "$out"
contains "check list: Arabic title of tech-b" "دليل ب معدل" "$out"
contains "check list: Arabic title of tech-c" "دليل ج" "$out"
contains "check list: Arabic title of tech-d" "دليل د" "$out"
contains "check list: link shown" "/help/tech-c" "$out"
not_contains "check list: unchanged guide is left out" "tech-a" "$out"
check "check list: guides are sorted by id" 0 test "$(row_of tech-b "$out")" -lt "$(row_of tech-c "$out")" -a "$(row_of tech-c "$out")" -lt "$(row_of tech-d "$out")"
contains "check list: What's new count" "## What's new (1)" "$out"
contains "check list: What's new item listed" "New thing" "$out"
contains "check list: Arabic What's new title" "شيء جديد" "$out"
not_contains "check list: unchanged What's new file is left out" "Old thing" "$out"
all=$(help_check_list "$hr" web/src/help 0.43.0 "")
contains "check list without a tag lists every guide" "## Guides (4)" "$all"
contains "check list without a tag lists tech-a" "tech-a" "$all"
contains "check list without a tag counts What's new" "## What's new (2)" "$all"
check "check list without a tag: What's new sorted by release" 0 test "$(row_of "Old thing" "$all")" -lt "$(row_of "New thing" "$all")"
check "check list without a tag: guides sorted by id" 0 test "$(row_of tech-a "$all")" -lt "$(row_of tech-b "$all")"

# Under pipefail (as release.sh runs), a grep that stops at its first match must not fail the writer feeding it.
big="$t22/BIG.md"
{
  printf '## [0.43.1] - 2026-12-08\n\nHelp screenshots: unchanged from 0.43.0.\n\n'
  i=0; while [ "$i" -lt 800 ]; do printf -- '- A long changelog line number %d that pads the section well beyond twenty kilobytes of text.\n' "$i"; i=$((i + 1)); done
} > "$big"
check "the big CHANGELOG section is over 20 KB" 0 test "$(wc -c < "$big")" -gt 20000
n=0; bad=0
while [ "$n" -lt 15 ]; do (set -o pipefail; no_shots_line_ok "$big" 0.43.1) || bad=$((bad + 1)); n=$((n + 1)); done
equals "no_shots_line_ok passes on a big section under pipefail (15 runs)" "0" "$bad"
# 600 guides in a long-named folder: the changed-files list is over 64 KB, more than a pipe holds.
longdir="$hr/web/src/help/guides/zz-$(printf 'long-folder-name-%.0s' 1 2 3 4 5 6)"
mkdir -p "$longdir"
i=0; while [ "$i" -lt 600 ]; do
  printf '{"id":"tech-z%d","since":"0.42.0","title":{"en":"Z %d","ar":"ز %d"}}\n' "$i" "$i" "$i" > "$longdir/tech-z$i.json"; i=$((i + 1))
done
git -C "$hr" add -A && git -C "$hr" commit -q -m three
n=0; bad=0
while [ "$n" -lt 3 ]; do
  big_out=$(set -o pipefail; help_check_list "$hr" web/src/help 0.43.1 v0.42.0 2>&1) || bad=$((bad + 1))
  case $big_out in *"## Guides (602)"*) ;; *) bad=$((bad + 1)) ;; esac
  n=$((n + 1))
done
equals "help_check_list lists every changed guide, a large list, under pipefail (3 runs)" "0" "$bad"

# release.sh itself: usage, and the help checks come before anything is built or written
usage=$(bash ./release.sh 2>&1); usage_rc=$?
contains "release.sh usage names --no-shots" "[--no-shots]" "$usage"
equals "release.sh with no arguments exits 1" "1" "$usage_rc"
line_of() { awk -v pat="$1" 'index($0, pat) { print NR; exit }' ./release.sh; }
wn_line=$(line_of 'whats_new_present '); sm_line=$(line_of 'shots_match '); fd_line=$(line_of 'find_drive_dir)')
ns_line=$(line_of 'no_shots_line_ok ')
hc_line=$(line_of 'help_check_list ')
check "release.sh builds the help check list before the Drive folder" 0 test -n "$hc_line" -a "${hc_line:-999}" -lt "${fd_line:-0}"
check "release.sh checks What's new before the Drive folder" 0 test -n "$wn_line" -a -n "$fd_line" -a "${wn_line:-999}" -lt "${fd_line:-0}"
check "release.sh checks screenshots before the Drive folder" 0 test -n "$sm_line" -a "${sm_line:-999}" -lt "${fd_line:-0}"
check "release.sh checks the --no-shots line before the Drive folder" 0 test -n "$ns_line" -a "${ns_line:-999}" -lt "${fd_line:-0}"

# allowlist_clean (fixture allowlists only; the repository's own file is checked by release.sh)
t21=$(mktemp -d)
printf '[{"screen":"a","reason":"Operational screen, no guide needed"},{"screen":"b","reason":"Covered by a parent guide"},{"screen":"c","reason":"Redirect only"}]\n' > "$t21/clean.json"
printf '[{"screen":"a","reason":"Redirect only"},{"screen":"h2","reason":"Help 2 writes the guide for this screen."}]\n' > "$t21/h2.json"
printf '[{"screen":"h1","reason":"Help 1 guide task writes the guide for this screen."}]\n' > "$t21/h1.json"
printf '[{"screen":"x","reason":"Covered by the Help 2 guides"}]\n' > "$t21/mid.json"
printf 'not json\n' > "$t21/bad.json"
out=$(allowlist_clean "$t21/clean.json"); rc=$?
equals "allowlist_clean: permanent entries pass" "0" "$rc"
equals "allowlist_clean: permanent entries print nothing" "" "$out"
out=$(allowlist_clean "$t21/h2.json"); rc=$?
equals "allowlist_clean: a Help 2 entry fails" "1" "$rc"
equals "allowlist_clean: a Help 2 entry names its screen" "h2" "$out"
out=$(allowlist_clean "$t21/h1.json"); rc=$?
equals "allowlist_clean: a Help 1 entry fails" "1" "$rc"
equals "allowlist_clean: a Help 1 entry names its screen" "h1" "$out"
allowlist_clean "$t21/mid.json" >/dev/null; rc=$?
equals "allowlist_clean: 'Help 2' not at the start passes" "0" "$rc"
allowlist_clean "$t21/nope.json" >/dev/null 2>&1; rc=$?
equals "allowlist_clean: a missing file returns 2" "2" "$rc"
allowlist_clean "$t21/bad.json" >/dev/null 2>&1; rc=$?
equals "allowlist_clean: a non-JSON file returns 2" "2" "$rc"
mkdir "$t21/nojq"
# shellcheck disable=SC2123 # a PATH without jq, on purpose
(PATH="$t21/nojq"; hash -r; allowlist_clean "$t21/clean.json") >/dev/null 2>&1; rc=$?
equals "allowlist_clean: no jq on the PATH returns 3" "3" "$rc"
contains "release.sh names jq when allowlist_clean returns 3" '3) die "jq is needed for the help allowlist check (brew install jq)." ;;' "$(cat ./release.sh)"
al_line=$(line_of 'allowlist_clean ')
ns_end=$(awk 'f && /^fi$/ { print NR; exit } /^if \[ "\$RELEASE_NO_SHOTS" -eq 1 \]/ { f = 1 }' ./release.sh)
check "release.sh checks the allowlist after the --no-shots block" 0 test -n "$al_line" -a -n "$ns_end" -a "${al_line:-0}" -gt "${ns_end:-999}"
check "release.sh checks the allowlist before the Drive folder" 0 test -n "$al_line" -a "${al_line:-999}" -lt "${fd_line:-0}"
jq_line=$(line_of 'command -v jq')
check "release.sh checks for jq before its first jq use" 0 test -n "$jq_line" -a "${jq_line:-999}" -lt "${wn_line:-0}"
rm -rf "$t21"
rm -rf "$t22"

if [ "$failures" -eq 0 ]; then echo "All release tests passed."; else echo "$failures failing"; exit 1; fi
