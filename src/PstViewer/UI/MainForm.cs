using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using PstViewer.Pst;

namespace PstViewer.UI
{
    internal sealed class MainForm : Form
    {
        readonly TreeView _tree;
        readonly ListView _list;
        readonly MessageView _view;
        readonly ToolStripTextBox _search;
        readonly ToolStripButton _searchAll;
        readonly ToolStripStatusLabel _status;
        readonly ToolStripStatusLabel _fileLabel;
        readonly Timer _searchTimer = new Timer { Interval = 300 };
        readonly Timer _selectionTimer = new Timer { Interval = 120 };
        readonly Font _boldFont;

        PstStore _store;
        PstFolder _currentFolder;
        readonly Dictionary<uint, List<MessageSummary>> _folderCache = new Dictionary<uint, List<MessageSummary>>();
        readonly Dictionary<uint, string> _folderNames = new Dictionary<uint, string>();
        readonly Dictionary<MessageSummary, string> _resultFolder = new Dictionary<MessageSummary, string>();
        List<MessageSummary> _all = new List<MessageSummary>();
        List<MessageSummary> _items = new List<MessageSummary>();
        int _sortColumn = 4;
        bool _sortDescending = true;
        uint _shownNid;

        const int ColImportance = 0, ColAttach = 1, ColFrom = 2, ColSubject = 3, ColDate = 4, ColSize = 5, ColFolder = 6;

        public MainForm(string path)
        {
            Text = "PST Viewer";
            Font = SystemFonts.MessageBoxFont;
            Size = new Size(Dpi.S(1280), Dpi.S(800));
            StartPosition = FormStartPosition.CenterScreen;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            AllowDrop = true;
            KeyPreview = true;
            _boldFont = new Font(Font, FontStyle.Bold);

            // --- menu ---
            var menu = new MenuStrip();
            var file = new ToolStripMenuItem("&File");
            file.DropDownItems.Add(new ToolStripMenuItem("&Apri file PST...", null, (s, e) => OpenDialog(), Keys.Control | Keys.O));
            file.DropDownItems.Add(new ToolStripMenuItem("&Chiudi file", null, (s, e) => CloseStore()));
            file.DropDownItems.Add(new ToolStripSeparator());
            file.DropDownItems.Add(new ToolStripMenuItem("&Esci", null, (s, e) => Close(), Keys.Alt | Keys.F4));
            var help = new ToolStripMenuItem("&?");
            help.DropDownItems.Add(new ToolStripMenuItem("&Informazioni", null, (s, e) => ShowAbout()));
            menu.Items.Add(file);
            menu.Items.Add(help);

            // --- toolbar ---
            var tools = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(Dpi.S(4), Dpi.S(2), Dpi.S(4), Dpi.S(2)) };
            tools.Items.Add(new ToolStripButton("Apri PST...", null, (s, e) => OpenDialog()));
            tools.Items.Add(new ToolStripSeparator());
            tools.Items.Add(new ToolStripLabel("Cerca:"));
            _search = new ToolStripTextBox { AutoSize = false, Width = Dpi.S(280), ToolTipText = "Cerca in oggetto, mittente e destinatari (Ctrl+F)" };
            _search.TextChanged += (s, e) => { _searchTimer.Stop(); _searchTimer.Start(); };
            _search.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { _search.Text = ""; e.SuppressKeyPress = true; } };
            tools.Items.Add(_search);
            _searchAll = new ToolStripButton("Tutte le cartelle") { CheckOnClick = true, ToolTipText = "Cerca in tutte le cartelle del file" };
            _searchAll.CheckedChanged += (s, e) => ApplyFilter();
            tools.Items.Add(_searchAll);
            tools.Items.Add(new ToolStripLabel("Sola lettura · offline") { Alignment = ToolStripItemAlignment.Right, ForeColor = Color.SeaGreen });

            // --- status ---
            var statusStrip = new StatusStrip();
            _status = new ToolStripStatusLabel("Apri un file PST (File > Apri, oppure trascinalo qui).") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            _fileLabel = new ToolStripStatusLabel("");
            statusStrip.Items.Add(_status);
            statusStrip.Items.Add(_fileLabel);

            // --- cartelle ---
            _tree = new TreeView
            {
                Dock = DockStyle.Fill,
                HideSelection = false,
                BorderStyle = BorderStyle.None,
                ShowLines = false,
                FullRowSelect = true,
                ItemHeight = Dpi.S(24),
                Indent = Dpi.S(16),
            };
            _tree.AfterSelect += (s, e) => SelectFolder(e.Node?.Tag as PstFolder);

            // --- elenco messaggi ---
            _list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                VirtualMode = true,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = false,
                BorderStyle = BorderStyle.None,
            };
            _list.Columns.Add("!", Dpi.S(22));
            _list.Columns.Add("📎", Dpi.S(26));
            _list.Columns.Add("Da", Dpi.S(150));
            _list.Columns.Add("Oggetto", Dpi.S(240));
            _list.Columns.Add("Ricevuto", Dpi.S(115));
            _list.Columns.Add("Dimensione", Dpi.S(75), HorizontalAlignment.Right);
            _list.Columns.Add("Cartella", 0);
            _list.RetrieveVirtualItem += List_RetrieveVirtualItem;
            _list.ColumnClick += List_ColumnClick;
            _list.SelectedIndexChanged += (s, e) => { _selectionTimer.Stop(); _selectionTimer.Start(); };
            _list.ItemActivate += (s, e) => OpenSelectedInWindow();
            typeof(ListView).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.SetValue(_list, true, null);

            _view = new MessageView { Dock = DockStyle.Fill };
            _view.OpenMessageRequested += m => new MessageForm(m).Show(this);

            // --- layout: cartelle | elenco | lettura ---
            var splitRight = new SplitContainer { Dock = DockStyle.Fill, BackColor = Color.FromArgb(220, 220, 220), SplitterWidth = Dpi.S(4) };
            splitRight.Panel1.Controls.Add(_list);
            splitRight.Panel2.Controls.Add(_view);
            var splitMain = new SplitContainer { Dock = DockStyle.Fill, BackColor = Color.FromArgb(220, 220, 220), SplitterWidth = Dpi.S(4), FixedPanel = FixedPanel.Panel1 };
            splitMain.Panel1.Controls.Add(_tree);
            splitMain.Panel2.Controls.Add(splitRight);

            Controls.Add(splitMain);
            Controls.Add(statusStrip);
            Controls.Add(tools);
            Controls.Add(menu);
            MainMenuStrip = menu;

            Load += (s, e) =>
            {
                splitMain.SplitterDistance = Dpi.S(240);
                splitRight.SplitterDistance = Math.Max(Dpi.S(300), (splitRight.Width - Dpi.S(4)) * 11 / 20);
                if (!string.IsNullOrEmpty(path)) OpenStore(path);
            };

            _searchTimer.Tick += (s, e) => { _searchTimer.Stop(); ApplyFilter(); };
            _selectionTimer.Tick += (s, e) => { _selectionTimer.Stop(); ShowSelected(); };

            DragEnter += (s, e) => e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            DragDrop += (s, e) =>
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0) OpenStore(files[0]);
            };
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.F)) { _search.Focus(); _search.SelectAll(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _store?.Dispose();
            base.OnFormClosed(e);
        }

        void OpenDialog()
        {
            using (var dlg = new OpenFileDialog
            {
                Title = "Apri file di dati di Outlook",
                Filter = "File di dati di Outlook (*.pst;*.ost)|*.pst;*.ost|Tutti i file (*.*)|*.*",
            })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK) OpenStore(dlg.FileName);
            }
        }

        void OpenStore(string path)
        {
            PstStore store;
            Cursor = Cursors.WaitCursor;
            try
            {
                store = new PstStore(path);
            }
            catch (Exception ex)
            {
                Cursor = Cursors.Default;
                MessageBox.Show(this, "Impossibile aprire il file:\n" + ex.Message, "PST Viewer", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            CloseStore();
            _store = store;
            Text = "PST Viewer - " + Path.GetFileName(path);
            _fileLabel.Text = $"{Path.GetFileName(path)} · {MessageView.FormatSize(store.File.FileSize)} · {(store.File.IsUnicode ? "Unicode" : "ANSI")}";

            _tree.BeginUpdate();
            try
            {
                var root = new TreeNode(store.DisplayName) { Tag = store.TopFolder };
                _tree.Nodes.Add(root);
                var visited = new HashSet<uint> { store.TopFolder.Nid };
                _folderNames[store.TopFolder.Nid] = store.DisplayName;
                AddSubfolders(root, store.TopFolder, visited, 0);
                root.Expand();
                _tree.SelectedNode = root.Nodes.Count > 0 ? FindInbox(root) ?? root.Nodes[0] : root;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Errore nella lettura delle cartelle:\n" + ex.Message, "PST Viewer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                _tree.EndUpdate();
                Cursor = Cursors.Default;
            }
        }

        static TreeNode FindInbox(TreeNode root)
        {
            foreach (TreeNode n in root.Nodes)
            {
                var name = (n.Tag as PstFolder)?.Name ?? "";
                if (name.Equals("Posta in arrivo", StringComparison.OrdinalIgnoreCase) || name.Equals("Inbox", StringComparison.OrdinalIgnoreCase)) return n;
            }
            return null;
        }

        void AddSubfolders(TreeNode parent, PstFolder folder, HashSet<uint> visited, int depth)
        {
            if (depth > 64) return;
            List<PstFolder> subs;
            try { subs = folder.GetSubfolders(); }
            catch (PstFormatException) { return; }
            foreach (var f in subs)
            {
                if (!visited.Add(f.Nid)) continue;
                _folderNames[f.Nid] = f.Name;
                var node = new TreeNode(f.UnreadCount > 0 ? $"{f.Name} ({f.UnreadCount})" : f.Name) { Tag = f };
                parent.Nodes.Add(node);
                AddSubfolders(node, f, visited, depth + 1);
            }
        }

        void CloseStore()
        {
            _tree.Nodes.Clear();
            _folderCache.Clear();
            _folderNames.Clear();
            _resultFolder.Clear();
            _all = new List<MessageSummary>();
            _items = new List<MessageSummary>();
            _list.VirtualListSize = 0;
            _currentFolder = null;
            _shownNid = 0;
            _view.Clear();
            _store?.Dispose();
            _store = null;
            Text = "PST Viewer";
            _fileLabel.Text = "";
            _status.Text = "Nessun file aperto.";
        }

        List<MessageSummary> LoadFolder(PstFolder f)
        {
            if (_folderCache.TryGetValue(f.Nid, out var list)) return list;
            try { list = f.GetMessages(); }
            catch (PstFormatException) { list = new List<MessageSummary>(); }
            _folderCache[f.Nid] = list;
            return list;
        }

        void SelectFolder(PstFolder f)
        {
            if (f == null || _store == null) return;
            _currentFolder = f;
            Cursor = Cursors.WaitCursor;
            try
            {
                _all = LoadFolder(f);
            }
            finally { Cursor = Cursors.Default; }
            ApplyFilter();
        }

        void ApplyFilter()
        {
            if (_store == null) return;
            string q = _search.Text.Trim();
            bool global = _searchAll.Checked && q.Length > 0;
            _resultFolder.Clear();
            IEnumerable<MessageSummary> source;
            if (global)
            {
                Cursor = Cursors.WaitCursor;
                var all = new List<MessageSummary>();
                foreach (var f in AllFolders(_tree.Nodes))
                {
                    foreach (var m in LoadFolder(f))
                    {
                        if (!Matches(m, q)) continue;
                        all.Add(m);
                        _resultFolder[m] = f.Name;
                    }
                }
                Cursor = Cursors.Default;
                source = all;
            }
            else
            {
                source = q.Length == 0 ? _all : _all.Where(m => Matches(m, q));
            }
            _items = source.ToList();
            _list.Columns[ColFolder].Width = global ? Dpi.S(140) : 0;
            SortItems();

            int unread = _items.Count(m => !m.IsRead);
            string where = global ? "in tutte le cartelle" : (_currentFolder != null ? $"in \"{_folderNames.GetValueOrDefault(_currentFolder.Nid, _currentFolder.Name)}\"" : "");
            _status.Text = $"{_items.Count} elementi {where}" + (unread > 0 ? $" · {unread} da leggere" : "") + (q.Length > 0 ? $" · filtro: \"{q}\"" : "");
        }

        static IEnumerable<PstFolder> AllFolders(TreeNodeCollection nodes)
        {
            foreach (TreeNode n in nodes)
            {
                if (n.Tag is PstFolder f) yield return f;
                foreach (var c in AllFolders(n.Nodes)) yield return c;
            }
        }

        static bool Matches(MessageSummary m, string q) =>
            m.Subject.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
            m.From.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
            m.To.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0;

        void SortItems()
        {
            Comparison<MessageSummary> cmp;
            switch (_sortColumn)
            {
                case ColImportance: cmp = (a, b) => a.Importance.CompareTo(b.Importance); break;
                case ColAttach: cmp = (a, b) => a.HasAttachments.CompareTo(b.HasAttachments); break;
                case ColFrom: cmp = (a, b) => string.Compare(a.From, b.From, StringComparison.CurrentCultureIgnoreCase); break;
                case ColSubject: cmp = (a, b) => string.Compare(a.Subject, b.Subject, StringComparison.CurrentCultureIgnoreCase); break;
                case ColSize: cmp = (a, b) => a.Size.CompareTo(b.Size); break;
                case ColFolder: cmp = (a, b) => string.Compare(FolderOf(a), FolderOf(b), StringComparison.CurrentCultureIgnoreCase); break;
                default: cmp = (a, b) => Nullable.Compare(a.Date, b.Date); break;
            }
            // ordinamento stabile
            var indexed = _items.Select((m, i) => new KeyValuePair<MessageSummary, int>(m, i)).ToList();
            indexed.Sort((x, y) =>
            {
                int c = cmp(x.Key, y.Key);
                if (_sortDescending) c = -c;
                return c != 0 ? c : x.Value.CompareTo(y.Value);
            });
            _items = indexed.Select(p => p.Key).ToList();

            _list.BeginUpdate();
            _list.SelectedIndices.Clear();
            _list.VirtualListSize = _items.Count;
            _list.EndUpdate();
            _list.Invalidate();

            for (int i = 0; i < _list.Columns.Count; i++)
            {
                string t = _list.Columns[i].Text.TrimEnd(' ', '▲', '▼');
                _list.Columns[i].Text = i == _sortColumn ? t + (_sortDescending ? " ▼" : " ▲") : t;
            }

            int sel = _items.FindIndex(m => m.Nid == _shownNid);
            if (sel >= 0)
            {
                _list.SelectedIndices.Add(sel);
                _list.EnsureVisible(sel);
            }
            else if (_items.Count > 0)
            {
                _list.SelectedIndices.Add(0);
            }
            else
            {
                _shownNid = 0;
                _view.Clear();
            }
        }

        string FolderOf(MessageSummary m) => _resultFolder.TryGetValue(m, out var f) ? f : "";

        void List_ColumnClick(object sender, ColumnClickEventArgs e)
        {
            if (e.Column == _sortColumn) _sortDescending = !_sortDescending;
            else { _sortColumn = e.Column; _sortDescending = e.Column == ColDate || e.Column == ColSize; }
            SortItems();
        }

        void List_RetrieveVirtualItem(object sender, RetrieveVirtualItemEventArgs e)
        {
            if (e.ItemIndex < 0 || e.ItemIndex >= _items.Count) { e.Item = new ListViewItem(new string[7]); return; }
            var m = _items[e.ItemIndex];
            var item = new ListViewItem(new[]
            {
                m.Importance == 2 ? "!" : m.Importance == 0 ? "↓" : "",
                m.HasAttachments ? "📎" : "",
                m.From,
                string.IsNullOrEmpty(m.Subject) ? "(nessun oggetto)" : m.Subject,
                m.Date.HasValue ? m.Date.Value.ToString("dd/MM/yyyy HH:mm") : "",
                MessageView.FormatSize(m.Size),
                FolderOf(m),
            });
            if (!m.IsRead) item.Font = _boldFont;
            if (m.Importance == 2) item.ForeColor = Color.Firebrick;
            e.Item = item;
        }

        MessageSummary SelectedSummary()
        {
            if (_list.SelectedIndices.Count == 0) return null;
            int i = _list.SelectedIndices[0];
            return i >= 0 && i < _items.Count ? _items[i] : null;
        }

        void ShowSelected()
        {
            var s = SelectedSummary();
            if (s == null || _store == null) return;
            if (s.Nid == _shownNid) return;
            _shownNid = s.Nid;
            try
            {
                _view.ShowMessage(_store.OpenMessage(s.Nid));
            }
            catch (Exception ex)
            {
                _view.ShowError("Impossibile leggere questo elemento: " + ex.Message);
            }
        }

        void OpenSelectedInWindow()
        {
            var s = SelectedSummary();
            if (s == null || _store == null) return;
            try { new MessageForm(_store.OpenMessage(s.Nid)).Show(this); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Impossibile aprire l'elemento: " + ex.Message, "PST Viewer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void ShowAbout()
        {
            MessageBox.Show(this,
                "PST Viewer 1.0\n\n" +
                "Visualizzatore di file di dati di Outlook (.pst).\n" +
                "• Sola lettura: il file non viene mai modificato.\n" +
                "• Offline: nessuna connessione di rete, immagini e contenuti remoti bloccati.\n" +
                "• Nessuna dipendenza: parser PST integrato (specifica MS-PST).",
                "Informazioni", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    internal static class DictionaryExtensions
    {
        public static TV GetValueOrDefault<TK, TV>(this Dictionary<TK, TV> d, TK key, TV def) =>
            d.TryGetValue(key, out var v) ? v : def;
    }

    /// <summary>Finestra separata per leggere un messaggio (doppio clic o messaggio allegato).</summary>
    internal sealed class MessageForm : Form
    {
        public MessageForm(PstMessage m)
        {
            Text = string.IsNullOrEmpty(m.Subject) ? "(nessun oggetto)" : m.Subject;
            Font = SystemFonts.MessageBoxFont;
            Size = new Size(Dpi.S(900), Dpi.S(720));
            StartPosition = FormStartPosition.CenterParent;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            var view = new MessageView { Dock = DockStyle.Fill };
            view.OpenMessageRequested += sub => new MessageForm(sub).Show(this);
            Controls.Add(view);
            Shown += (s, e) => view.ShowMessage(m);
            KeyPreview = true;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        }
    }
}
