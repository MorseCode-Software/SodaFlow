#!/bin/bash
S=/tmp/claude-0/-home-user-SodaFlow/5802a4fa-0eac-5f87-a18e-4e7d08b3e536/scratchpad/bindable620
OUT=$S/ab1way.tsv; : > $OUT
builds=(v611 base proto3)
for round in $(seq 1 30); do
  for ctx in nocopies copies; do
    for j in 0 1 2; do
      b=${builds[$(( (j + round) % 3 ))]}
      dotnet $S/bin/$b/Timing.dll $ctx 40000 "one-way update" 9 | while IFS=$'\t' read -r path ns bytes; do
        printf '%s\t%s\t%s\t%s\t%s\t%s\n' "$round" "$ctx" "$b" "$path" "$ns" "$bytes" >> $OUT
      done
    done
  done
done
