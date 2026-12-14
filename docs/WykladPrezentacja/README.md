# Automat komórkowy na wielu wątkach (JS)

Automat komórkowy typu Life-like (reguły B/S, np. `B3/S23`) liczony równolegle w Web Workerach na współdzielonej pamięci.

## Uruchomienie

```
node server.js
```

Potem otwórz `http://localhost:8080`.

Zwykły serwer plików nie wystarczy: `SharedArrayBuffer` działa tylko na stronie izolowanej (cross-origin isolated), więc `server.js` dokleja nagłówki:

```
Cross-Origin-Opener-Policy: same-origin
Cross-Origin-Embedder-Policy: require-corp
```

## Jak to działa

- Siatka `W × H` leży w jednym `SharedArrayBuffer` jako dwa bufory `Uint8Array` (bieżący i następny).
- Każdy worker dostaje swój pas wierszy `[y0, y1)` i czyta sąsiadów bezpośrednio z pamięci współdzielonej, bez kopiowania ramek halo.
- Po każdym pokoleniu workery spotykają się na barierze zbudowanej z `Atomics.add`, `Atomics.wait` i `Atomics.notify`, potem zamieniają bufory.
- Wątek główny wysyła `run` z liczbą pokoleń na klatkę, czeka aż wszystkie workery odpowiedzą, rysuje wynik na canvasie i planuje kolejną partię przez `requestAnimationFrame`.
- Rysowanie myszą i przyciski Losuj/Wyczyść są kolejkowane i wykonywane dopiero, gdy workery są bezczynne, więc nie ma wyścigów z obliczeniami.
- Brzegi są zawinięte (torus).

## Pliki

- `index.html` – interfejs
- `main.js` – wątek główny: tworzenie workerów, sterowanie, render, rysowanie
- `worker.js` – obliczenia pasa wierszy i bariera
- `server.js` – serwer statyczny z nagłówkami COOP/COEP

## Sterowanie

Lewy przycisk myszy rysuje, prawy lub Shift zmazuje. Spacja start/stop, N krok, R losuj, C czyść.
