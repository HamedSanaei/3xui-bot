#!/usr/bin/env bash
set -Eeuo pipefail

CANONICAL_REPO_URL="https://github.com/HamedSanaei/3xui-bot.git"
EXPECTED_LIVE_ROOT="/root/vpnetiran"
EXPECTED_SERVICE_NAME="vpnetiranbot.service"
STAGING_BASE="/root/.deploy/vpnetiran"
LOCK_FILE="/var/lock/vpnetiran-deploy.lock"

fail() {
  printf 'Deployment refused: %s\n' "$1" >&2
  exit 64
}

# Explicit status propagation preserves the fail-closed fix from 45fc9c5 even when callers use an OR-list.
# GNU timeout kills the entire child process group, including hung command descendants.
run_bounded() {
  local seconds="$1"
  shift
  [[ "$seconds" =~ ^[1-9][0-9]*$ ]] || fail "command timeout must be a positive number of seconds."
  timeout --signal=TERM --kill-after=10s "${seconds}s" "$@" 9>&- || return $?
}

REQUIRED_TUTORIAL_ASSET_DIRS=(android_v2rayng windows_v2rayn ios_android_v2box)
assert_tutorial_assets() {
  local publish_root="$1" dir entry count
  for dir in "${REQUIRED_TUTORIAL_ASSET_DIRS[@]}"; do
    [[ -d "$publish_root/Assets/tutorials/$dir" ]] || fail "missing built-in tutorial directory: $dir."
    count=0
    for entry in "$publish_root/Assets/tutorials/$dir"/*; do
      [[ -f "$entry" && ! -L "$entry" ]] || continue
      case "${entry,,}" in *.jpg|*.jpeg|*.png) count=$((count + 1)) ;; esac
    done
    ((count > 0)) || fail "tutorial directory contains no images: $dir."
  done
}

# This same gate runs in isolation and under the production lock. Never write into the serving tree.
prepare_verified_release() {
  local archive="$1" sha="$2" checksum="$3" candidate="$4" shared="$5" verifier="$6"
  run_bounded 120 python3 "$verifier" verify "$archive" "$sha" "$checksum" --extract "$candidate" || return $?
  assert_tutorial_assets "$candidate" || return $?
  if [[ -e "$shared/Data/postgresql.active" || -L "$shared/Data/postgresql.active" ]]; then
    [[ -f "$shared/Data/postgresql.active" && ! -L "$shared/Data/postgresql.active" ]] || return 1
    ln -s -- "$shared/Data" "$candidate/Data" || return $?
    (cd "$candidate" && run_bounded 45 ./Adminbot --release-preflight) || return $?
    return 0
  fi
  run_bounded 180 "$candidate/Adminbot" --migration-check \
    --users-source "$shared/Data/users.db" \
    --credentials-source "$shared/Data/credentials.db" || return $?
  ln -s -- "$shared/Data" "$candidate/Data" || return $?
}

main() {
  local deploy_sha="${1:-}" repo_url="${2:-}" run_id="${3:-}" run_attempt="${4:-}"
  local live_root="${5:-$EXPECTED_LIVE_ROOT}" service_name="${6:-$EXPECTED_SERVICE_NAME}"
  local checksum="${7:-}"
  [[ "$deploy_sha" =~ ^[0-9a-f]{40}$ ]] || fail "deployment SHA must be exactly 40 lowercase hexadecimal characters."
  [[ "$checksum" =~ ^[0-9a-f]{64}$ ]] || fail "artifact checksum must be exactly 64 lowercase hexadecimal characters."
  [[ "$run_id" =~ ^[0-9]+$ && "$run_attempt" =~ ^[0-9]+$ ]] || fail "run id and attempt must be numeric."
  [[ "$repo_url" == "$CANONICAL_REPO_URL" ]] || fail "repository URL does not match the canonical origin."
  [[ "$live_root" == "$EXPECTED_LIVE_ROOT" ]] || fail "live root must remain $EXPECTED_LIVE_ROOT."
  [[ "$service_name" == "$EXPECTED_SERVICE_NAME" ]] || fail "service name must remain $EXPECTED_SERVICE_NAME."
  local command
  for command in python3 flock realpath systemctl timeout git; do
    command -v "$command" >/dev/null || fail "$command is required on production."
  done
  umask 077
  exec 9>"$LOCK_FILE"
  flock -w 60 -x 9 || fail "another activation owns the production lock."
  local key="${deploy_sha}-${run_id}-${run_attempt}"
  local incoming="$STAGING_BASE/incoming/$key" candidate="$live_root/releases/$key" shared="$live_root/shared"
  [[ "$(realpath -e -- "$incoming")" == "$incoming" ]] || fail "unsafe incoming artifact."
  [[ "$(realpath -e -- "$live_root/releases")" == "$live_root/releases" ]] || fail "immutable releases not provisioned."
  [[ "$(realpath -e -- "$shared/Data")" == "$shared/Data" ]] || fail "shared Data not provisioned."
  local file
  local files=(configuration.json xui-v3-service-plans.json)
  if [[ ! -f "$shared/Data/postgresql.active" ]]; then files+=(users.db credentials.db); fi
  for file in "${files[@]}"; do
    [[ -s "$shared/Data/$file" && ! -L "$shared/Data/$file" ]] || fail "shared file missing or linked."
  done
  prepare_verified_release "$incoming/release.tar.gz" "$deploy_sha" "$checksum" "$candidate" \
    "$shared" "$incoming/release-artifact.py" || fail "isolated artifact or migration check failed."
  # Transfer the lock to the controller. Its subprocesses never inherit it, including the service.
  exec python3 -B "$incoming/activate_release.py" "$live_root" "$key" "$service_name" "$repo_url"
}

if [[ "${BASH_SOURCE[0]:-$0}" == "$0" ]]; then
  main "$@"
fi
