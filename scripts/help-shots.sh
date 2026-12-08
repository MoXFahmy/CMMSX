#!/usr/bin/env bash
# The help screenshot run (0.43.0, spec §10): scripts/help-shots.sh X.Y.Z [--only id[,id…]]
#
# Starts an isolated copy of CMX (compose project cmx-help, its own internal network, no host ports, a fixed clock), captures every
# guide's pictures in English and Arabic into web/src/help/shots/, then removes the copy and its volumes. It never touches the dev stack
# (compose project cmmsx), a throwaway, the live site or a real account: every password is made here, per run, and lives only in memory
# and in the compose environment.
#
# Exit codes: 0 done, 1 failed (the runner names the guide, step and anchor), 2 wrong arguments, 3 too many pictures changed
# (HELP_SHOTS_ALLOW_CHURN=1 accepts them).
# HELP_SHOTS_KEEP_GOING=1: a guide that fails does not stop the run; every failing guide is listed at the end, then exit 1, nothing written.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
# shellcheck source=scripts/release-lib.sh
source "$ROOT/scripts/release-lib.sh"

usage() {
  echo "Usage: scripts/help-shots.sh X.Y.Z [--only id[,id…]]" >&2
  exit 2
}

VERSION="${1:-}"
is_semver "$VERSION" || usage
shift
args=("$VERSION")
if (($# > 0)); then
  { (($# == 2)) && [[ "$1" == "--only" && -n "$2" ]]; } || usage
  args+=(--only "$2")
fi

# The recorded map style (lib.mapStyleFile()); the map files are kept locally and git-ignored, so a new machine records them first.
if [[ ! -s "$ROOT/scripts/help-shots/tiles/tiles.openfreemap.org/styles/liberty.body" ]]; then
  echo "Map files are missing: run scripts/help-shots/record-tiles.mjs first (see its header)." >&2
  exit 1
fi

# Compose 2.24 or newer: the override resets the base file's host ports with !reset.
compose_version="$(docker compose version --short 2>/dev/null || true)"
compose_version="${compose_version#v}"
compose_version="${compose_version%%-*}"
IFS=. read -r compose_major compose_minor _ <<<"$compose_version"
if ! [[ "${compose_major:-}" =~ ^[0-9]+$ && "${compose_minor:-}" =~ ^[0-9]+$ ]] ||
  ((compose_major < 2 || (compose_major == 2 && compose_minor < 24))); then
  echo "Docker Compose 2.24 or newer is needed." >&2
  exit 1
fi

cd "$ROOT"

# B9, D14: the capture's own project name and host ports, so nothing can clash with the dev stack even if a port reset were ignored.
export COMPOSE_PROJECT_NAME=cmx-help SQL_PORT=14339 APP_PORT=18089 MAIL_UI_PORT=18029
# The database's administrator password, new every run; exported for compose only.
SA_PASSWORD="$(openssl rand -hex 16)Aa1!"
export SA_PASSWORD
export HELP_SHOTS_ALLOW_CHURN="${HELP_SHOTS_ALLOW_CHURN:-}"
export HELP_SHOTS_KEEP_GOING="${HELP_SHOTS_KEEP_GOING:-}"

COMPOSE=(docker compose -f docker-compose.yml -f scripts/help-shots/compose.yml)

cleanup() {
  "${COMPOSE[@]}" --profile capture down -v --remove-orphans >/dev/null 2>&1 || true
}
# A copy left by an interrupted run goes first; this run's copy goes at the end, whatever happens.
cleanup
trap cleanup EXIT

echo "Building CMX for the capture…"
docker build -t cmx-help-app:base .
"${COMPOSE[@]}" up -d --build sql mailpit app

echo "Capturing the help pictures…"
set +e
"${COMPOSE[@]}" --profile capture run --build --rm -T capture node /opt/capture/src/capture.mjs "${args[@]}"
code=$?
set -e
exit "$code"
