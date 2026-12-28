#!/bin/bash
S=/tmp/claude-0/-home-user-SodaFlow/5802a4fa-0eac-5f87-a18e-4e7d08b3e536/scratchpad/bindable620
OUT=$1; shift; R=$1; shift
: > $OUT
builds=("$@")
nb=${#builds[@]}
for round in $(seq 1 $R); do
  for ctx in nocopies copies; do
    for j in $(seq 0 $((nb-1))); do
      b=${builds[$(( (j + round) % nb ))]}
      dotnet $S/bin/$b/Timing.dll $ctx 20000 | while IFS=$'\t' read -r path ns bytes; do
        printf '%s\t%s\t%s\t%s\t%s\t%s\n' "$round" "$ctx" "$b" "$path" "$ns" "$bytes" >> $OUT
      done
    done
  done
done
