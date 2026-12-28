#!/bin/bash
S=/tmp/claude-0/-home-user-SodaFlow/5802a4fa-0eac-5f87-a18e-4e7d08b3e536/scratchpad/bindable620
OUT=$S/results.tsv
: > $OUT
builds=(v611 base proto p615)
for round in $(seq 1 16); do
  for ctx in nocopies copies; do
    k=$(( round % 4 ))
    for j in 0 1 2 3; do
      b=${builds[$(( (j + k) % 4 ))]}
      dotnet $S/bin/$b/Timing.dll $ctx 20000 | while IFS=$'\t' read -r path ns bytes; do
        printf '%s\t%s\t%s\t%s\t%s\t%s\n' "$round" "$ctx" "$b" "$path" "$ns" "$bytes" >> $OUT
      done
    done
  done
done
echo done >> $S/rounds.done
