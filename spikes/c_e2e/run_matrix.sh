#!/usr/bin/env bash
# Measurement matrix for the c_e2e spike. Output: spikes/out/c_e2e/matrix.log
E=/e/IA/GPU_Enhancer/spikes/c_e2e/bin/c_e2e.exe
O=/e/IA/GPU_Enhancer/spikes/out/c_e2e
cd "$O" || exit 1
LOG="$O/matrix.log"
: > "$LOG"

run() { # label, then args for c_e2e (speed runs write no bitstream file)
  local label="$1"; shift
  timeout 300 "$E" "$@" 2>&1 | grep -E '^(RUN|RESULT|CPU|STAGE|CUERR|NVSTATUS|HRERR|FAIL|TIMEOUT|INFO adapter|INFO RTX)' | sed "s/^/[$label] /" >> "$LOG"
  echo "[$label] exit=${PIPESTATUS[0]}" >> "$LOG"
}

echo "== M1 transport (no VSR), 3 repeats" >> "$LOG"
for r in 1 2 3; do
  run "M1-1080 rep$r" run in_1920x1080.h264 h264 1920 1080 1920 1080 -1 -
  run "M1-4K rep$r"   run in_3840x2160.h264 h264 3840 2160 3840 2160 -1 -
done

echo "== M2 full path with VSR x2, quality 1 and 4, 3 repeats" >> "$LOG"
for q in 1 4; do
  for r in 1 2 3; do
    run "M2-720to1440-q$q rep$r"  run in_1280x720.h264  h264 1280 720  2560 1440 $q -
    run "M2-1080to4K-q$q rep$r"   run in_1920x1080.h264 h264 1920 1080 3840 2160 $q -
    run "M2-4Kto8K-q$q rep$r"     run in_3840x2160.h264 h264 3840 2160 7680 4320 $q -
  done
done

echo "== M3 stage breakdown 1080 to 4K quality 4, 3 repeats (not the headline fps)" >> "$LOG"
for r in 1 2 3; do
  run "M3-stage rep$r" stage in_1920x1080.h264 h264 1920 1080 3840 2160 4 -
done
echo "== matrix done" >> "$LOG"
