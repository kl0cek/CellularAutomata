#!/bin/zsh
# Lab 10: wersja rozproszona (procesy + sokety) – pomiary, sprawdzenie zgodności i wykresy.
#   ./scripts/lab10.sh                 → siatki 100 150 200 (kilka minut, głównie MC 200³)
#   ./scripts/lab10.sh 100             → wybrane rozmiary
# Wynik: OutputTXT/bench-mpi.csv, OutputTXT/lab10/ (konsola, md5, wykresy PNG).
set -e -o pipefail  # błąd programu przed „| tee” też zatrzymuje skrypt
cd "$(dirname "$0")/.."
sizes=(${@:-100 150 200})
sizes=(${=sizes})  # zsh nie dzieli domyślnej wartości na słowa – bez tego program dostałby jeden argument „100 150 200”
out=OutputTXT/lab10
mkdir -p $out

dotnet build -c Release -v q > /dev/null
app=bin/Release/net10.0/CellularAutomata.dll

# 1. Przyspieszenie, efektywność i porównanie z Lab 9 dla 1–8 procesów (+ CSV).
dotnet $app bench-mpi $sizes | tee $out/bench-mpi-console.txt

# 2. Pełny program na configach z repo: sekwencyjnie / Lab 9 vs 4 procesy.
config() {  # config <plik> <nazwa> [Threads SplitInZdim]
  sed -e "s|\"MorphologyPath\": *\"[^\"]*\"|\"MorphologyPath\": \"$out/micro_$2.txt\"|" \
      -e "s|\"StepTimePath\": *\"[^\"]*\"|\"StepTimePath\": \"$out/steps_$2.txt\"|" \
      -e "s|\"TimePath\": *\"[^\"]*\"|\"TimePath\": \"$out/time.txt\"|" \
      ${3:+-e "s|\"SplitInZdim\": 1|\"Threads\": $3, \"SplitInZdim\": $4|"} "$1" > $out/config_$2.json
}
run() {  # run <nazwa> [mpi P]
  echo "== $1 ${2:+(procesy: $3)}"
  dotnet $app $2 $3 $out/config_$1.json | tee $out/console_$1.txt | grep -E "Wersja|Symulacja razem|Ziarna|Całość"
}
config config.json ca_seq;           run ca_seq
config config.json ca_mpi4;          run ca_mpi4 mpi 4
config config-mc.json mc_lab9 4 8;   run mc_lab9
config config-mc.json mc_mpi4;       run mc_mpi4 mpi 4

{
  echo "== CA: sekwencyjna vs 4 procesy (muszą być równe)"
  md5 $out/micro_ca_seq.txt $out/micro_ca_mpi4.txt
  echo "== MC: Lab 9 z 8 pasami vs 4 procesy (2 pasy na proces – muszą być równe)"
  md5 $out/micro_mc_lab9.txt $out/micro_mc_mpi4.txt
} | tee $out/md5.txt
rm -f $out/micro_*.txt  # pliki po kilkanaście MB – zostaje tylko md5

# 3. Wykresy.
python3 scripts/plot_lab10.py
