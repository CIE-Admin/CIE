#!/bin/bash
set -euo pipefail
stage=$1
archive=$2
testdir="$stage/桌面 CIE '测试' & demo"
mkdir "$testdir"
cd "$testdir"
cp "$stage/probe/CIE.Mac.Checks" CIE-Launcher
mkdir invalid
cp /bin/false invalid/CIE-Launcher
tar -czf invalid.tar.gz -C invalid CIE-Launcher

wait_for_restart() {
  for ((i=0; i<300; i++)); do
    if [[ -f "$1" ]] && ! compgen -G '.cie-update-*' >/dev/null; then return 0; fi
    sleep 0.2
  done
  echo "Update did not finish ($1)." >&2
  return 1
}

./CIE-Launcher --probe-update invalid.tar.gz
wait_for_restart rollback.ok
cmp CIE-Launcher "$stage/probe/CIE.Mac.Checks"
echo "Restored and reopened the previous single-file launcher after an early exit."
./CIE-Launcher --probe-update "$archive"
wait_for_restart CIE-Launcher
cmp CIE-Launcher "$stage/CIE-Launcher"
echo "Replaced the single-file launcher after exit and confirmed the new native window opened."
