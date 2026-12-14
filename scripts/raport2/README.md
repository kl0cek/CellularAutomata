# Generator sprawozdania z projektu 2

    cd scripts/raport2
    npm install                      # raz – pakiet docx
    python3 diagram.py rys_podzial.png
    node build.js ../../docs/Projekt2_raport_MichałKowalik.docx

PDF: otworzyć .docx w Wordzie → Zapisz jako PDF. Wykresy bierze z OutputTXT/lab8, lab12 (ścieżka ROOT w build.js).
