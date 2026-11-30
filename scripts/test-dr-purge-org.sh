#!/usr/bin/env bash
# Tests for deploy/aws/dr-purge-org.sh against a stand-in for the AWS CLI (canned listings, every call recorded; nothing ever
# reaches AWS). Needs jq. Run: bash scripts/test-dr-purge-org.sh
set -u
cd "$(dirname "$0")/.." || exit 1
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
failures=0

ORG=0193f1c2-7d4e-7a8b-9c0d-1e2f3a4b5c6d
PLAIN=0193f1c27d4e7a8b9c0d1e2f3a4b5c6d
IRELAND=dr-files-test
LONDON=london-files-test

# The stand-in: stack outputs (a stack is found only in its own region: cmms-dr in $STUB_DR_REGION, cmms-app in $STUB_LONDON_REGION,
# otherwise the lookup fails as the real CLI's does), listings from $STUB_DIR/<bucket>/<folder>.json, and each delete-objects request kept as
# $STUB_DIR/batch-<n>-<bucket>.json. Anything else fails loudly.
mkdir -p "$tmp/bin"
cat >"$tmp/bin/aws" <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
echo "$*" >>"$STUB_DIR/calls"
arg() { local want=$1; shift; while [ $# -gt 1 ]; do if [ "$1" = "$want" ]; then echo "$2"; return; fi; shift; done; }
case "$1 $2" in
  "cloudformation describe-stacks")
    region=$(arg --region "$@")
    case "$(arg --stack-name "$@")" in
      cmms-dr) if [ "$region" = "${STUB_DR_REGION:-eu-west-1}" ]; then echo "arn:aws:s3:::dr-files-test"; else echo "Stack does not exist" >&2; exit 254; fi ;;
      cmms-app) if [ "$region" = "${STUB_LONDON_REGION:-eu-west-2}" ]; then echo "london-files-test"; else echo "Stack does not exist" >&2; exit 254; fi ;;
      *) echo None ;;
    esac ;;
  "configure get") echo eu-west-1 ;; # the region CloudShell was opened in: never the app's
  "s3api list-object-versions")
    bucket=$(arg --bucket "$@"); prefix=$(arg --prefix "$@")
    if [ -f "$STUB_DIR/$bucket/${prefix%/}.json" ]; then cat "$STUB_DIR/$bucket/${prefix%/}.json"
    else printf '{"Name":"%s","Prefix":"%s"}\n' "$bucket" "$prefix"; fi ;;
  "s3api delete-objects")
    n=$(find "$STUB_DIR" -maxdepth 1 -name 'batch-*' | wc -l)
    file=$(arg --delete "$@")
    cp "${file#file://}" "$STUB_DIR/batch-$((n + 1))-$(arg --bucket "$@").json"
    echo '{}' ;;
  *) echo "unexpected aws call: $*" >&2; exit 9 ;;
esac
STUB
chmod +x "$tmp/bin/aws"

# listing <case> <bucket> <folder> <old versions> <current versions> <delete markers>: a canned listing for one folder, plus a key
# outside it (S3 never lists one, but the script must not delete it if it did).
listing() {
  mkdir -p "$tmp/$1/$2"
  jq -n --arg p "$3/" --argjson old "$4" --argjson cur "$5" --argjson dm "$6" '{
    Name: "b", Prefix: $p,
    Versions: ([range($old) | {Key: "\($p)workorder/old-\(.)", VersionId: "o\(.)", IsLatest: false}]
      + [range($cur) | {Key: "\($p)workorder/cur-\(.)", VersionId: "c\(.)", IsLatest: true}]
      + [{Key: "decoy-\($p)x", VersionId: "never", IsLatest: true}]),
    DeleteMarkers: [range($dm) | {Key: "\($p)workorder/gone-\(.)", VersionId: "d\(.)", IsLatest: true}]
  }' >"$tmp/$1/$2/$3.json"
}

# run <case> <arguments...>: runs the script against case <case>'s listings; output in $tmp/out, exit code in $code.
run() {
  local case=$1; shift
  mkdir -p "$tmp/$case"; rm -f "$tmp/$case"/calls "$tmp/$case"/batch-*
  env -u REGION -u AWS_REGION -u APP_STACK -u LONDON_REGION -u DR_REGION ${RUN_ENV[@]+"${RUN_ENV[@]}"} STUB_DIR="$tmp/$case" PATH="$tmp/bin:$PATH" \
    bash deploy/aws/dr-purge-org.sh "$@" >"$tmp/out" 2>&1; code=$?
  dir="$tmp/$case"
}
RUN_ENV=() # extra environment for the next run, as NAME=value words
expect() { # expect <description> <exit code wanted> [text the output must contain]
  if [ "$code" -eq "$2" ] && { [ -z "${3:-}" ] || grep -qF -- "$3" "$tmp/out"; }; then echo "ok   $1"
  else echo "FAIL $1 (exit $code, wanted $2${3:+, output containing: $3})"; sed 's/^/     | /' "$tmp/out"; failures=$((failures + 1)); fi
}
check() { # check <description> <command...>: a further condition on the last run
  local what=$1; shift
  if "$@"; then echo "ok   $what"; else echo "FAIL $what"; sed 's/^/     | /' "$tmp/out"; failures=$((failures + 1)); fi
}
calls() { if [ -f "$dir/calls" ]; then grep -c -- "$1" "$dir/calls" || true; else echo 0; fi; }
batches() { find "$dir" -maxdepth 1 -name "batch-*${1:-}*" | sort; }
none() { [ "$(calls "$1")" -eq 0 ]; }

# Every batch has 1 to 1000 keys, all inside the organization's two folders, and asks for a quiet reply.
batches_inside() {
  local b
  for b in $(batches); do
    jq -e --arg a "$PLAIN/" --arg d "$ORG/" '(.Objects | length) >= 1 and (.Objects | length) <= 1000 and .Quiet == true
      and all(.Objects[]; (.Key | startswith($a)) or (.Key | startswith($d)))' "$b" >/dev/null || return 1
  done
}
deleted() { local b n=0; for b in $(batches "${1:-}"); do n=$((n + $(jq '.Objects | length' "$b"))); done; echo "$n"; }

# A bad id reaches no bucket: the script stops before its first aws call.
for bad in "" "*" "../x" "0193f1c2-7d4e-7a8b-9c0d" "$ORG/.." "$PLAIN/" "0193f1c2-7d4e-7a8b-9c0d-1e2f3a4b5c6g" "$ORG$PLAIN"; do
  run bad "$bad" --yes
  expect "bad id '$bad' is refused" 2
  check "bad id '$bad' makes no aws call" none "."
done
run bad
expect "no id is refused" 2 "Usage"
check "no id makes no aws call" none "."
run bad --yes
expect "--yes alone is refused" 2 "Usage"
run bad "$ORG" "$PLAIN"
expect "two ids are refused" 2 "Usage"
check "two ids make no aws call" none "."
run bad "$ORG" --everything
expect "an unknown option is refused" 2 "Usage"

# A deleted organization: Ireland still holds its files as current versions (deletions aren't copied there); London has only old
# versions and delete markers.
listing deleted "$IRELAND" "$PLAIN" 2400 120 0
listing deleted "$IRELAND" "$ORG" 0 3 0
listing deleted "$LONDON" "$PLAIN" 300 0 120
listing deleted "$LONDON" "$ORG" 2 0 3

run deleted "$ORG"
expect "dry run deletes nothing" 0 "Dry run: nothing was deleted"
check "dry run sends no delete" none "delete-objects"
check "dry run lists London read only" grep -qF "read only" "$tmp/out"
check "dry run shows no live files in London" grep -qF "Live files in London: 0" "$tmp/out"
check "dry run counts Ireland (2520 + 3), not the key outside the folders" grep -qF "delete these 2523 versions" "$tmp/out"

run deleted "$PLAIN" --yes
expect "--yes deletes the Ireland copies" 0 "2523 deleted from $IRELAND"
check "--yes sends 1000-key batches, every key inside the folders" batches_inside
check "--yes deletes exactly the 2523 listed in Ireland" test "$(deleted "$IRELAND")" -eq 2523
check "--yes sends 4 requests (1000, 1000, 520, 3)" test "$(batches | wc -l)" -eq 4
check "every Ireland request bypasses the governance retention" test "$(calls "bypass-governance-retention")" -eq 4
check "London is not deleted from without --also-london" test -z "$(batches "$LONDON")"

run deleted "$ORG" --yes --also-london
expect "--also-london deletes London's old versions too" 0 "425 deleted from $LONDON"
check "--also-london batches stay inside the folders" batches_inside
check "--also-london deletes exactly the 425 listed in London" test "$(deleted "$LONDON")" -eq 425
check "London requests don't ask to bypass a retention" test "$(grep -c -- "--bucket $LONDON.*bypass" "$dir/calls")" -eq 0

# A live organization (or one whose files couldn't all be deleted): London still has current files.
listing live "$IRELAND" "$PLAIN" 10 40 0
listing live "$LONDON" "$PLAIN" 10 37 0
listing live "$LONDON" "$ORG" 0 2 0

run live "$ORG"
expect "dry run warns about live files" 0 "39 files are still live in London, so this organization may not have been deleted."
check "dry run with live files sends no delete" none "delete-objects"
run live "$ORG" --yes
expect "--yes is refused while London has live files" 1 "Refused"
check "the refusal sends no delete" none "delete-objects"
run live "$ORG" --yes --also-london
expect "--also-london doesn't get round the refusal" 1 "Refused"
check "that refusal sends no delete either" none "delete-objects"
run live "$ORG" --yes --include-live
expect "--include-live deletes the Ireland copies" 0 "50 deleted from $IRELAND"
check "--include-live batches stay inside the folders" batches_inside
check "--include-live alone leaves London alone" test -z "$(batches "$LONDON")"

# CloudShell opened in Ireland sets AWS_REGION=eu-west-1: London is still looked up in eu-west-2, and Ireland in eu-west-1.
RUN_ENV=(AWS_REGION=eu-west-1 AWS_DEFAULT_REGION=eu-west-1)
run deleted "$ORG"
expect "a CloudShell opened in Ireland still finds London (eu-west-2) and Ireland" 0 "Dry run: nothing was deleted"
check "London is looked up in eu-west-2, whatever AWS_REGION says" grep -qF "(eu-west-2, stack cmms-app)" "$tmp/out"
check "Ireland is looked up in eu-west-1" grep -qF "(eu-west-1, stack cmms-dr)" "$tmp/out"
check "the app's stack is asked in eu-west-2" grep -qF -- "--region eu-west-2 --stack-name cmms-app" "$dir/calls"

# Both regions can be overridden.
RUN_ENV=(LONDON_REGION=eu-west-3 DR_REGION=eu-central-1 STUB_LONDON_REGION=eu-west-3 STUB_DR_REGION=eu-central-1)
run deleted "$ORG"
expect "LONDON_REGION and DR_REGION override the defaults" 0 "Dry run: nothing was deleted"
check "the overridden London region is used" grep -qF "(eu-west-3, stack cmms-app)" "$tmp/out"
check "the overridden Ireland region is used" grep -qF "(eu-central-1, stack cmms-dr)" "$tmp/out"

# A stack that isn't where the script looked: a clear hint naming the region, and nothing is listed or deleted.
RUN_ENV=(STUB_LONDON_REGION=eu-west-3)
run deleted "$ORG" --yes
expect "a London stack elsewhere says which region it tried" 1 "Couldn't read stack cmms-app in region eu-west-2"
check "that hint names LONDON_REGION" grep -qF "LONDON_REGION" "$tmp/out"
check "a failed London lookup sends no delete" none "delete-objects"
RUN_ENV=(STUB_DR_REGION=eu-central-1)
run deleted "$ORG" --yes
expect "an Ireland stack elsewhere says which region it tried" 1 "Couldn't read stack cmms-dr in region eu-west-1"
check "that hint names DR_REGION" grep -qF "DR_REGION" "$tmp/out"
check "a failed Ireland lookup sends no delete" none "delete-objects"
RUN_ENV=()

# Nothing under the id in either bucket: most likely the deletion record's own id was used, so say so (and still exit 0).
run nothing "$ORG"
expect "an id with no copies anywhere warns to check the client id" 0 "Nothing to delete"
check "the warning says the client id, not the deletion record id, is needed" grep -qF "client id, not the id of the deletion record" "$tmp/out"
run deleted "$ORG"
absent() { ! grep -qF -- "$1" "$tmp/out"; }
check "no warning when copies exist" absent "client id, not the id of the deletion record"

if [ "$failures" -gt 0 ]; then echo "$failures FAILED"; exit 1; fi
echo "all passed"
