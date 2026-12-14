#!/bin/zsh
# Lab 9: wersja wielowątkowa – pomiary, sprawdzenie zgodności i wykresy.
#   ./scripts/lab9.sh                 → siatki 100 150 200 (kilka minut, głównie MC 200³)
#   ./scripts/lab9.sh 100             → wybrane rozmiary
# Wynik: OutputTXT/bench-par*.csv, OutputTXT/lab9/ (md5, energia MC, wykresy PNG).
set -e -o pipefail  # błąd programu przed „| tee” też zatrzymuje skrypt
cd "$(dirname "$0")/.."
sizes=(${@:-100 150 200})
sizes=(${=sizes})  # zsh nie dzieli domyślnej wartości na słowa – bez tego program dostałby jeden argument „100 150 200”
out=OutputTXT/lab9
mkdir -p $out

dotnet build -c Release -v q > /dev/null
app=bin/Release/net10.0/CellularAutomata.dll

# 1. Przyspieszenie i efektywność dla 1–8 wątków (+ CSV).
dotnet $app bench-par $sizes | tee $out/bench-par-console.txt

# 2. Pełny program na configach z repo: sekwencyjnie vs 8 wątków.
run() {  # run <config> <nazwa> <Threads> <SplitInZdim>
  sed -e "s|\"Seed\"|\"Threads\": $3, \"SplitInZdim\": $4, \"Seed\"|" \
      -e "s|\"SplitInZdim\": 1,||" \
      -e "s|\"MorphologyPath\": *\"[^\"]*\"|\"MorphologyPath\": \"$out/micro_$2.txt\"|" \
      -e "s|\"StepTimePath\": *\"[^\"]*\"|\"StepTimePath\": \"$out/steps_$2.txt\"|" \
      -e "s|\"TimePath\": *\"[^\"]*\"|\"TimePath\": \"$out/time.txt\"|" "$1" > $out/config_$2.json
  echo "== $2"
  dotnet $app $out/config_$2.json | tee $out/console_$2.txt | grep -E "Wersja|Symulacja razem|Ziarna|Całość"
}
run config.json ca_seq 1 1
run config.json ca_par 8 8
run config-mc.json mc_seq 1 1
run config-mc.json mc_par1 1 16
run config-mc.json mc_par8 8 16

{
  echo "== CA: sekwencyjna vs 8 wątków (muszą być równe)"
  md5 $out/micro_ca_seq.txt $out/micro_ca_par.txt
  echo "== MC na 16 pasach: 1 wątek vs 8 wątków (muszą być równe; sekwencyjna MC jest inna)"
  md5 $out/micro_mc_par1.txt $out/micro_mc_par8.txt $out/micro_mc_seq.txt
} | tee $out/md5.txt
rm -f $out/micro_*.txt  # pliki po kilkanaście MB – zostaje tylko md5

# 3. Wykresy.
python3 scripts/plot_lab9.py
