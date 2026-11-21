#!/usr/bin/env bash
# Final measurement run for the NVDEC toolkit-free spike. Output: spikes/out/c_decode/final_run.log
E=/e/IA/RTX_Enhancer/spikes/c_decode/bin/decode_spike.exe
O=/e/IA/RTX_Enhancer/spikes/out/c_decode
cd "$O" || exit 1

FILES="h264_1080.h264:h264:1920:1080 h264_2160.h264:h264:3840:2160 h264_1080_b.h264:h264:1920:1080 hevc_1080.h265:hevc:1920:1080 hevc_2160.h265:hevc:3840:2160"

filt() { grep -E '^Q|CHECK|CUERR|FAIL|HRERR|TIMEOUT|^RESOLVE_FAIL|^INFO ctx|^INFO devfirst|^INFO cuD3D'; }

echo "== Q3 context probes (h264_1080, bridge variant A, SRV textures)"
for c in dev devfirst plain d3d; do
  echo "-- ctx=$c"
  timeout 200 $E bridge h264_1080.h264 h264 1920 1080 - $c - srv 0 2>&1 | filt
  echo "  exit=${PIPESTATUS[0]}"
done

echo "== Q1 decode-only, 3 repeats"
for spec in $FILES; do
  IFS=: read f c w h <<< "$spec"
  for r in 1 2 3; do timeout 200 $E decode $f $c $w $h - plain - srv 0 2>&1 | filt | sed "s/^/rep$r /"; done
done

echo "== Q2 host copy correctness (frames 0,150,299 vs ffmpeg)"
for spec in $FILES; do
  IFS=: read f c w h <<< "$spec"; b=${f%.*}
  timeout 200 $E host $f $c $w $h ref_${b}_f0_150_299.nv12 plain out_host_${b} srv 0 2>&1 | filt
  echo "  exit=${PIPESTATUS[0]}"
done

echo "== Q6 host path speed (decode + cuMemcpy2D to host every frame), 3 repeats"
for spec in $FILES; do
  IFS=: read f c w h <<< "$spec"
  for r in 1 2 3; do timeout 200 $E host $f $c $w $h - plain - srv 0 2>&1 | filt | sed "s/^/rep$r /"; done
done

echo "== Q3/Q4 bridge variant A correctness (d3d context, SRV textures)"
for spec in $FILES; do
  IFS=: read f c w h <<< "$spec"; b=${f%.*}
  timeout 200 $E bridge $f $c $w $h ref_${b}_f0_150_299.nv12 d3d out_bridgeA_${b} srv 0 2>&1 | filt
  echo "  exit=${PIPESTATUS[0]}"
done

echo "== Q6 bridge variant A speed (decode + copy into two D3D textures every frame), 3 repeats"
for spec in $FILES; do
  IFS=: read f c w h <<< "$spec"
  for r in 1 2 3; do timeout 200 $E bridge $f $c $w $h - d3d - srv 0 2>&1 | filt | sed "s/^/rep$r /"; done
done

echo "== Bridge texture flag variants (h264_1080, d3d context)"
timeout 200 $E bridge h264_1080.h264 h264 1920 1080 ref_h264_1080_f0_150_299.nv12 d3d - uav 0 2>&1 | filt | sed 's/^/bind=uav /'
timeout 200 $E bridge h264_1080.h264 h264 1920 1080 - d3d - srv 4 2>&1 | filt | sed 's/^/srv_regflags4 /'
timeout 200 $E bridge h264_1080.h264 h264 1920 1080 - d3d - srv 1 2>&1 | filt | sed 's/^/srv_regflags1 /'

echo "== Q5 direct NV12 registration (h264_1080, d3d context)"
timeout 200 $E nv12 h264_1080.h264 h264 1920 1080 ref_h264_1080_f0_150_299.nv12 d3d out_nv12B_h264_1080 srv 0 2>&1 | filt
echo "  exit=${PIPESTATUS[0]}"
echo "-- Q5 diagnostic: luma plane only (subresource 0)"
NV12_YONLY=1 timeout 200 $E nv12 h264_1080.h264 h264 1920 1080 ref_h264_1080_f0_150_299.nv12 d3d out_nv12Y_h264_1080 srv 0 2>&1 | filt | head -8
echo "== done"
