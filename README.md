# PST Viewer

A **lightweight, offline, read-only** viewer for Outlook data files (`.pst`).
It shows folders and mail just like Outlook does, without needing Outlook and without any network connection.

## Features

- **Read-only**: the file is opened for reading only and is never modified.
- **Offline**: no external connections. Remote images, scripts, frames, external CSS and
  network paths (UNC) are stripped from the HTML before it is displayed; links are never opened
  (you can only copy their address).
- **Lightweight**: a single `.exe` of about 80 KB with no external dependencies. It targets
  .NET Framework 4.8, which ships with Windows 10 and 11.
- **Built-in PST parser** (public [MS-PST] specification): Unicode PST (Outlook 2003+) and ANSI PST
  (Outlook 97-2002), with "compressible" and "high" encryption.
- Outlook-style interface: **folders | message list | reading pane**.
  - Unread counts, unread messages in bold, importance, attachment indicator.
  - Sort by column, search in the current folder or in **all folders** (Ctrl+F).
  - HTML, RTF (including HTML encapsulated in RTF) or plain-text bodies; embedded images (`cid:`) are shown.
  - Attachments: open, save, save all; attached messages (embedded .msg) open in their own window.
  - Internet headers of each message.
  - Double-click a message to open it in a separate window.
- Open a file from the menu, by dragging it onto the window, or from the command line: `PstViewer.exe file.pst`.

## Build

Requirements: .NET SDK (6 or later) on Windows.

```
dotnet build src/PstViewer -c Release
```

The executable is written to `src/PstViewer/bin/Release/net48/PstViewer.exe` (just copy it wherever you like).

## Layout

```
src/PstViewer/
  Pst/PstFile.cs       NDB layer: header, node and block B-trees, subnodes, decryption
  Pst/Ltp.cs           LTP layer: Heap-on-Node, BTH, Property Context, Table Context
  Pst/PstStore.cs      Messaging layer: store, folders, messages, recipients, attachments
  Pst/Rtf.cs           RTF decompression (LZFu) and HTML/text de-encapsulation
  Pst/PstCrypto.cs     format decoding tables
  UI/MainForm.cs       main window
  UI/MessageView.cs    reading pane
  UI/HtmlSanitizer.cs  blocks any remote or active content in the HTML
```

## Limitations

- OST files from Outlook 2013+ (4 KB pages) are not supported.
- The viewer never writes to the PST: marking as read, moving or deleting items is not possible by design.
- The user interface is currently in Italian.
- "Open" on an attachment saves a temporary copy (deleted on exit) and opens it with the default
  Windows program: that program is outside the viewer.
