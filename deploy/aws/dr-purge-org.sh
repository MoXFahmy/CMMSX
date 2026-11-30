#!/usr/bin/env bash
# Removes every stored copy of one deleted CMX organization's files from the Ireland recovery bucket and, with --also-london,
# from the London files bucket: every version and every delete marker under the organization's two folders (its id without
# dashes, where attachments, the logo and exports live, and its id with dashes, where import uploads live).
#
# Why by hand: the Ireland bucket (stack cmms-dr, eu-west-1) has Object Lock in governance mode, and the app can delete nothing
# there. That is its protection against mistakes and attacks. Deleting a client in the CMX console erases its records and its
# current files in London, but deletions are not copied to Ireland, so its copies there stay until this script removes them.
# London keeps old versions for 90 days and then removes them itself; --also-london removes them now.
#
# Only for an organization already deleted in the console: its id is the client id shown on the deletion record (with or
# without dashes). A live client's id has the same shape, so the script always looks in London too (read only): a deleted
# organization has no live files there. If it finds any, it says so and refuses --yes, unless --include-live is also given,
# which is only for a deletion record that says some files couldn't be deleted.
# Run it in AWS CloudShell with your own administrator credentials (it needs cloudformation:DescribeStacks,
# s3:ListBucketVersions, s3:DeleteObjectVersion and s3:BypassGovernanceRetention). The app never runs it.
#
#   bash dr-purge-org.sh <organization-id>                         # dry run: counts what it would delete, deletes nothing
#   bash dr-purge-org.sh <organization-id> --yes                   # deletes the Ireland copies
#   bash dr-purge-org.sh <organization-id> --yes --also-london     # and London's old versions too
#   ... --include-live                                             # even though London still has live files
#
# Optional settings (environment variables):
#   APP_STACK=cmms-app      the app's stack, for the London bucket (default: cmms-app)
#   LONDON_REGION=eu-west-2 where the app's stack lives (default: eu-west-2, whatever region CloudShell is open in)
#   DR_REGION=eu-west-1     where the recovery stack cmms-dr lives (default: eu-west-1)
#
# Afterwards, mark the Ireland purge as done on the deletion record in the console.
set -euo pipefail

usage() {
  echo "Usage: bash dr-purge-org.sh <organization-id> [--yes] [--also-london] [--include-live]" >&2
  exit 2
}

ORG=""
YES=no
LONDON=no
INCLUDE_LIVE=no
for arg in "$@"; do
  case "$arg" in
    --yes) YES=yes ;;
    --also-london) LONDON=yes ;;
    --include-live) INCLUDE_LIVE=yes ;;
    -*) usage ;;
    *)
      if [ -n "$ORG" ]; then usage; fi
      ORG="$arg"
      ;;
  esac
done
if [ -z "$ORG" ]; then usage; fi

# The folders are built from the id, so it must be exactly a GUID: a wrong argument can never reach a whole bucket.
ORG=$(printf '%s' "$ORG" | tr '[:upper:]' '[:lower:]')
if [[ "$ORG" =~ ^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$ ]]; then
  PLAIN=${ORG//-/}
elif [[ "$ORG" =~ ^[0-9a-f]{32}$ ]]; then
  PLAIN=$ORG
else
  echo "Not an organization id. Use the client id from the deletion record, such as 0193f1c2-7d4e-7a8b-9c0d-1e2f3a4b5c6d." >&2
  exit 2
fi
DASHED="${PLAIN:0:8}-${PLAIN:8:4}-${PLAIN:12:4}-${PLAIN:16:4}-${PLAIN:20:12}"
PREFIXES=("$PLAIN/" "$DASHED/")

if ! command -v jq >/dev/null 2>&1; then
  echo "This script needs jq (CloudShell has it)." >&2
  exit 1
fi

WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT

# stack_output STACK REGION OUTPUT: one output of a CloudFormation stack. When the stack can't be read, says which region it looked in.
stack_output() {
  if ! aws cloudformation describe-stacks --region "$2" --stack-name "$1" \
    --query "Stacks[0].Outputs[?OutputKey=='$3'].OutputValue | [0]" --output text; then
    echo "Couldn't read stack $1 in region $2. If it lives in another region, set LONDON_REGION (the app) or DR_REGION (the recovery stack) and run again." >&2
    exit 1
  fi
}

# check_bucket NAME WHAT: stops unless NAME is a bucket name.
check_bucket() {
  if ! [[ "$1" =~ ^[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]$ ]]; then
    echo "Couldn't read the $2 from its stack (got \"$1\")." >&2
    exit 1
  fi
}

DR_STACK=cmms-dr
DR_REGION="${DR_REGION:-eu-west-1}"
DR_ARN=$(stack_output "$DR_STACK" "$DR_REGION" FilesCopyBucketArn)
DR_BUCKET=${DR_ARN##*:} # arn:aws:s3:::name (a bucket name has no colon)
check_bucket "$DR_BUCKET" "Ireland files bucket"

# London is always read (only listed, unless --also-london): a live organization still has live files there.
# The region is London's unless told otherwise: the one CloudShell happens to be open in (AWS_REGION) says nothing about where the app is.
APP_STACK="${APP_STACK:-cmms-app}"
LONDON_REGION="${LONDON_REGION:-eu-west-2}"
LONDON_BUCKET=$(stack_output "$APP_STACK" "$LONDON_REGION" FilesBucketName)
check_bucket "$LONDON_BUCKET" "London files bucket"

TOTAL=0
LIVE=0
SEEN=0 # every version and delete marker found in either bucket, whether or not this run would delete it

# survey BUCKET REGION NAME PURGE(yes|no) LIVE(yes|no): lists every version and delete marker under each folder into
# $WORK/NAME-<n>.jsonl (one {"Key", "VersionId"} per line, only keys inside that folder) and prints the counts. PURGE adds them
# to what --yes deletes; LIVE also counts the current versions that aren't delete markers (files still in use).
survey() {
  local bucket=$1 region=$2 name=$3 purge=$4 count_live=$5 i prefix raw list versions markers live
  for i in "${!PREFIXES[@]}"; do
    prefix=${PREFIXES[$i]}
    raw="$WORK/$name-$i.json"
    list="$WORK/$name-$i.jsonl"
    aws s3api list-object-versions --region "$region" --bucket "$bucket" --prefix "$prefix" --output json >"$raw"
    jq -c --arg p "$prefix" '((.Versions // []) + (.DeleteMarkers // []))[] | select(.Key | startswith($p)) | {Key, VersionId}' "$raw" >"$list"
    versions=$(jq --arg p "$prefix" '[(.Versions // [])[] | select(.Key | startswith($p))] | length' "$raw")
    markers=$(jq --arg p "$prefix" '[(.DeleteMarkers // [])[] | select(.Key | startswith($p))] | length' "$raw")
    live=$(jq --arg p "$prefix" '[(.Versions // [])[] | select(.IsLatest == true and (.Key | startswith($p)))] | length' "$raw")
    versions=${versions:-0}
    markers=${markers:-0}
    live=${live:-0}
    if [ "$count_live" = yes ]; then
      printf '  %-38s %6d versions (%d live), %6d delete markers\n' "$prefix" "$versions" "$live" "$markers"
      LIVE=$((LIVE + live))
    else
      printf '  %-38s %6d versions, %6d delete markers\n' "$prefix" "$versions" "$markers"
    fi
    SEEN=$((SEEN + versions + markers))
    if [ "$purge" = yes ]; then TOTAL=$((TOTAL + versions + markers)); fi
  done
}

FAILED=0

# purge BUCKET REGION NAME BYPASS(yes|no): deletes what survey listed, 1000 per request; failures are printed and counted.
purge() {
  local bucket=$1 region=$2 name=$3 bypass=$4 i list part reply errors deleted=0
  local -a extra=()
  if [ "$bypass" = yes ]; then extra=(--bypass-governance-retention); fi
  for i in "${!PREFIXES[@]}"; do
    list="$WORK/$name-$i.jsonl"
    if [ ! -s "$list" ]; then continue; fi
    rm -f "$WORK"/part.*
    split -l 1000 "$list" "$WORK/part."
    for part in "$WORK"/part.*; do
      jq -s '{Objects: ., Quiet: true}' "$part" >"$WORK/batch.json"
      reply="$WORK/reply.json"
      aws s3api delete-objects --region "$region" --bucket "$bucket" --delete "file://$WORK/batch.json" \
        ${extra[@]+"${extra[@]}"} --output json >"$reply"
      errors=$(jq '(.Errors // []) | length' "$reply" 2>/dev/null || true)
      errors=${errors:-0}
      if [ "$errors" -gt 0 ]; then
        jq -r '.Errors[] | "  not deleted: \(.Key) (\(.VersionId // "-")): \(.Code)"' "$reply" >&2
        FAILED=$((FAILED + errors))
      fi
      deleted=$((deleted + $(wc -l <"$part") - errors))
    done
  done
  echo "  $deleted deleted from $bucket."
}

echo "Organization: $DASHED"
echo
echo "Ireland files bucket $DR_BUCKET ($DR_REGION, stack $DR_STACK):"
survey "$DR_BUCKET" "$DR_REGION" ireland yes no
if [ "$LONDON" = yes ]; then
  echo "London files bucket $LONDON_BUCKET ($LONDON_REGION, stack $APP_STACK), deleted too:"
else
  echo "London files bucket $LONDON_BUCKET ($LONDON_REGION, stack $APP_STACK), read only:"
fi
survey "$LONDON_BUCKET" "$LONDON_REGION" london "$LONDON" yes
echo "Live files in London: $LIVE"
echo

if [ "$LIVE" -gt 0 ]; then
  echo "$LIVE files are still live in London, so this organization may not have been deleted."
  echo "Check its deletion record in the console. Only if it says files couldn't be deleted, add --include-live."
  echo
fi
if [ "$SEEN" -eq 0 ]; then
  echo "Warning: no file at all was found for this id in either bucket. Check that you used the client id, not the id of the deletion record." >&2
  echo "The console shows the client id on the deletion card, as \"Client id\"." >&2
  echo
fi
if [ "$TOTAL" -eq 0 ]; then
  echo "Nothing to delete: no versions or delete markers under these folders."
  exit 0
fi
if [ "$YES" != yes ]; then
  echo "Dry run: nothing was deleted. To delete these $TOTAL versions and delete markers for good, run again with --yes."
  exit 0
fi
if [ "$LIVE" -gt 0 ] && [ "$INCLUDE_LIVE" != yes ]; then
  echo "Refused: London still has live files for this organization, and --include-live wasn't given. Nothing was deleted." >&2
  exit 1
fi

echo "Deleting $TOTAL versions and delete markers for good (Ireland: bypassing the governance retention)..."
purge "$DR_BUCKET" "$DR_REGION" ireland yes
if [ "$LONDON" = yes ]; then
  purge "$LONDON_BUCKET" "$LONDON_REGION" london no # London has no Object Lock
fi
if [ "$FAILED" -gt 0 ]; then
  echo "$FAILED could not be deleted (listed above). Fix the cause and run the script again; what is already gone stays gone." >&2
  exit 1
fi
echo "Done. Mark the Ireland purge as done on the deletion record in the console."
