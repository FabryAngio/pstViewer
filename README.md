# PST Viewer

Visualizzatore **leggero, offline e in sola lettura** per i file di dati di Outlook (`.pst`).
Mostra le cartelle e la posta come Outlook, senza bisogno di Outlook e senza alcuna connessione di rete.

## Caratteristiche

- **Sola lettura**: il file viene aperto in lettura e non viene mai modificato.
- **Offline**: nessuna connessione esterna. Immagini remote, script, frame, CSS esterni e
  percorsi di rete (UNC) vengono rimossi dall'HTML prima della visualizzazione; i link non vengono aperti
  (si può solo copiarne l'indirizzo).
- **Leggero**: un solo `.exe` di circa 80 KB, nessuna dipendenza esterna. Usa .NET Framework 4.8,
  già incluso in Windows 10 e 11.
- **Parser PST integrato** (specifica pubblica [MS-PST]): PST Unicode (Outlook 2003+) e ANSI (Outlook 97-2002),
  cifratura "compressible" e "high".
- Interfaccia stile Outlook: **cartelle | elenco messaggi | riquadro di lettura**.
  - Conteggio dei non letti, messaggi non letti in grassetto, priorità, allegati.
  - Ordinamento per colonna, ricerca nella cartella o in **tutte le cartelle** (Ctrl+F).
  - Corpo HTML, RTF (anche HTML incapsulato in RTF) o testo semplice; immagini incorporate (`cid:`) visualizzate.
  - Allegati: apri, salva, salva tutti; messaggi allegati (.msg incorporati) apribili in una finestra.
  - Intestazioni Internet del messaggio.
  - Doppio clic su un messaggio per aprirlo in una finestra separata.
- Apertura tramite menu, trascinamento del file sulla finestra o riga di comando: `PstViewer.exe file.pst`.

## Compilazione

Requisiti: .NET SDK (6 o successivo) su Windows.

```
dotnet build src/PstViewer -c Release
```

L'eseguibile si trova in `src/PstViewer/bin/Release/net48/PstViewer.exe` (basta copiarlo dove si vuole).

## Struttura

```
src/PstViewer/
  Pst/PstFile.cs     livello NDB: header, B-tree dei nodi e dei blocchi, sottonodi, decifratura
  Pst/Ltp.cs         livello LTP: Heap-on-Node, BTH, Property Context, Table Context
  Pst/PstStore.cs    livello Messaging: store, cartelle, messaggi, destinatari, allegati
  Pst/Rtf.cs         decompressione RTF (LZFu) e de-incapsulamento HTML/testo
  Pst/PstCrypto.cs   tabelle di decodifica del formato
  UI/MainForm.cs     finestra principale
  UI/MessageView.cs  riquadro di lettura
  UI/HtmlSanitizer.cs  blocco di ogni contenuto remoto/attivo nell'HTML
```

## Limiti

- I file OST di Outlook 2013+ (pagine da 4 KB) non sono supportati.
- Il viewer non scrive mai sul PST: segnare come letto, spostare o eliminare non è possibile per scelta.
- "Apri" su un allegato ne salva una copia temporanea (eliminata alla chiusura) e lo apre con il programma
  predefinito di Windows: quel programma è esterno al viewer.
