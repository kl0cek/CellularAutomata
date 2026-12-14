#!/bin/zsh
# Lab 12: testy wydajności – przyspieszenie, efektywność, pamięć główna i podręczna – pomiary i wykresy.
#   ./scripts/lab12.sh                 → wszystkie części, siatka 200³ w części „strong” (ok. 15–20 min)
#   ./scripts/lab12.sh strong 150 200  → tylko jedna część (strong | weak | memory | cache), wybrane siatki
#   ./scripts/lab12.sh plot            → same wykresy z istniejących CSV
# Na czas pomiarów: zasilanie, zamknięte przeglądarki/wideo – inaczej czasy skaczą.
# Wynik: OutputTXT/bench-perf-*.csv, OutputTXT/lab12/ (konsola, wykresy PNG).
set -e -o pipefail  # błąd programu przed „| tee” też zatrzymuje skrypt
cd "$(dirname "$0")/.."
part=${1:-all}
sizes=(${@:2})
out=OutputTXT/lab12
mkdir -p $out

if [[ $part != plot ]]; then
  dotnet build -c Release -v q > /dev/null
  dotnet bin/Release/net10.0/CellularAutomata.dll bench-perf $part $sizes | tee $out/bench-perf-$part-console.txt
fi

python3 scripts/plot_lab12.py
