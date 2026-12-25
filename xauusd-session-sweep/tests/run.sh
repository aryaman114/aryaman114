#!/bin/sh
# usage: tests/run.sh bars.csv trades.csv [Input=value ...]     e.g. InpMaxTradesDay=2
set -e
here=$(cd "$(dirname "$0")" && pwd); tmp=$(mktemp -d); trap 'rm -rf "$tmp"' EXIT
bars=$1; out=$2; shift 2
grep -vE '^(input group|#property|#include)' "$here/../XAUUSD_SessionSweep.mq5" | sed -E \
 -e 's/^input /static /' -e 's/^MqlRates( +)r\[\];/Arr<MqlRates> r;/' -e 's/^long( +)nyT\[\], locT\[\];/Arr<long> nyT, locT;/' \
 -e 's/^( *)double( +)(atr|e)\[\];/\1Arr<double> \3;/' -e 's/const Level &lv\[\]/const Level (\&lv)[4]/' > "$tmp/body"
for kv in "$@"; do k=${kv%%=*}; v=${kv#*=}; grep -qE "$k +=" "$tmp/body" || { echo "no input $k"; exit 1; }; sed -i -E "s/^(static .* $k +=)[^;]*;/\1 $v;/" "$tmp/body"; done
# MQL5 needs no forward declarations, C++ does
{ echo '#pragma once'; sed '/^int Mins/,$d' "$tmp/body"
  grep -E '^[A-Za-z]+ [A-Za-z]+\(.*\)( *\{.*)?( *\/\/.*)?$' "$tmp/body" | grep -vE '^(return|else)' | sed -E 's/ *\{.*$//; s, *//.*$,,; s/$/;/'
  sed -n '/^int Mins/,$p' "$tmp/body"; } > "$tmp/ea.h"
g++ -std=c++17 -O2 -Wall -Wextra -Wno-unused-parameter -Wno-sign-compare -Wno-unused-function -I"$tmp" -I"$here" "$here/backtest.cpp" -o "$tmp/bt"
"$tmp/bt" "$bars" "$out" "${SPREAD:-0.30}"
