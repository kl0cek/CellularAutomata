#!/bin/zsh
# Lab 11: komunikaty spakowane (typy struktur) i równoległy zapis – pomiary, sprawdzenie zgodności i wykresy.
#   ./scripts/lab11.sh                 → siatki 100 150 200 (kilka minut)
#   ./scripts/lab11.sh 100             → wybrane rozmiary
# Wynik: OutputTXT/bench-mpi-msg.csv, OutputTXT/bench-mpi-io.csv, OutputTXT/lab11/ (konsola, md5, wykresy PNG).
set -e -o pipefail  # błąd programu przed „| tee” też zatrzymuje skrypt
cd "$(dirname "$0")/.."
sizes=(${@:-100 150 200})
sizes=(${=sizes})  # zsh nie dzieli domyślnej wartości na słowa – bez tego program dostałby jeden argument „100 150 200”
out=OutputTXT/lab11
mkdir -p $out

dotnet build -c Release -v q > /dev/null
app=bin/Release/net10.0/CellularAutomata.dll

# 1. Basic (Lab 10) vs Packed (Lab 11) i trzy sposoby zapisu dla 1–8 procesów (+ CSV).
dotnet $app bench-mpi-opt $sizes | tee $out/bench-mpi-opt-console.txt

# 2. Pełny program na configach z repo: zapis do jednego pliku i plik na proces vs wersja sekwencyjna.
config() {  # config <plik> <nazwa> [dodatkowe pola JSON]
  sed -e "s|\"MorphologyPath\": *\"[^\"]*\"|\"MorphologyPath\": \"$out/micro_$2.txt\"|" \
      -e "s|\"StepTimePath\": *\"[^\"]*\"|\"StepTimePath\": \"$out/steps_$2.txt\"|" \
      -e "s|\"TimePath\": *\"[^\"]*\"|\"TimePath\": \"$out/time.txt\"|" \
      ${3:+-e "s|\"SplitInZdim\": 1|$3|"} "$1" > $out/config_$2.json
}
run() {  # run <nazwa> [mpi P]
  echo "== $1 ${2:+(procesy: $3)}"
  dotnet $app $2 $3 $out/config_$1.json | tee $out/console_$1.txt | grep -E "Wersja|Symulacja razem|Plik|utworzenie|Całość"
}
config config.json ca_seq;                                           run ca_seq
config config.json ca_shared '"ParallelOutput": "SharedFile"';       run ca_shared mpi 4
config config.json ca_parts '"ParallelOutput": "FilePerProcess"';    run ca_parts mpi 4
config config-mc.json mc_lab9 '"Threads": 4, "SplitInZdim": 8';      run mc_lab9
config config-mc.json mc_shared '"ParallelOutput": "SharedFile"';    run mc_shared mpi 4

{
  echo "== CA: sekwencyjna vs 4 procesy – jeden plik vs sklejone pliki procesów (wszystkie muszą być równe)"
  md5 $out/micro_ca_seq.txt $out/micro_ca_shared.txt
  echo "MD5 (cat micro_ca_parts.p*.txt) = $(cat $out/micro_ca_parts.p*.txt | md5 -q)"
  echo "== MC: Lab 9 z 8 pasami vs 4 procesy, jeden plik (muszą być równe)"
  md5 $out/micro_mc_lab9.txt $out/micro_mc_shared.txt
} | tee $out/md5.txt
rm -f $out/micro_*.txt  # pliki po kilkanaście MB – zostaje tylko md5

# 3. Wykresy.
python3 scripts/plot_lab11.py
