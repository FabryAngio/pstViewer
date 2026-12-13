using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using PstViewer.Pst;

namespace PstViewer.UI
{
    /// <summary>Riquadro di lettura: intestazione del messaggio, allegati e corpo.</summary>
    internal sealed class MessageView : UserControl
    {
        readonly TableLayoutPanel _header;
        readonly Label _subject;
        readonly Label _from;
        readonly Label _date;
        readonly Label _to, _toCaption;
        readonly Label _cc, _ccCaption;
        readonly Label _bcc, _bccCaption;
        readonly Label _attCaption;
        readonly FlowLayoutPanel _attachments;
        readonly LinkLabel _headersLink;
        readonly WebBrowser _browser;
        readonly RichTextBox _rtf;
        readonly Label _placeholder;

        PstMessage _message;
        bool _loadingDocument;

        public event Action<PstMessage> OpenMessageRequested;

        public MessageView()
        {
            BackColor = Color.White;
            Font = SystemFonts.MessageBoxFont;

            _header = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                Padding = new Padding(Dpi.S(12), Dpi.S(10), Dpi.S(12), Dpi.S(8)),
                BackColor = Color.White,
            };
            _header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            _subject = ValueLabel(new Font(Font.FontFamily, Font.Size * 1.45f, FontStyle.Regular));
            _from = ValueLabel(new Font(Font, FontStyle.Bold));
            _date = ValueLabel(null);
            _date.ForeColor = Color.DimGray;
            _toCaption = CaptionLabel("A:"); _to = ValueLabel(null);
            _ccCaption = CaptionLabel("Cc:"); _cc = ValueLabel(null);
            _bccCaption = CaptionLabel("Ccn:"); _bcc = ValueLabel(null);
            _attCaption = CaptionLabel("Allegati:");
            _attachments = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Margin = new Padding(0), WrapContents = true };
            _headersLink = new LinkLabel { Text = "Intestazioni Internet", AutoSize = true, Margin = new Padding(0, Dpi.S(4), 0, 0) };
            _headersLink.LinkClicked += (s, e) => ShowHeaders();

            AddRow(_subject, null);
            AddRow(_from, null);
            AddRow(_date, null);
            AddRow(_to, _toCaption);
            AddRow(_cc, _ccCaption);
            AddRow(_bcc, _bccCaption);
            AddRow(_attachments, _attCaption);
            AddRow(_headersLink, null);

            var separator = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Color.FromArgb(225, 225, 225) };

            _browser = new WebBrowser
            {
                Dock = DockStyle.Fill,
                ScriptErrorsSuppressed = true,
                AllowWebBrowserDrop = false,
                IsWebBrowserContextMenuEnabled = true,
                WebBrowserShortcutsEnabled = true,
            };
            _browser.Navigating += Browser_Navigating;
            _browser.NewWindow += (s, e) => e.Cancel = true;
            _browser.DocumentCompleted += Browser_DocumentCompleted;

            _rtf = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = Color.White,
                DetectUrls = false,
                Visible = false,
            };

            _placeholder = new Label
            {
                Dock = DockStyle.Fill,
                Text = "Seleziona un elemento da leggere.",
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.Gray,
                BackColor = Color.White,
            };

            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Dpi.S(4), 0, 0, 0), BackColor = Color.White };
            body.Controls.Add(_browser);
            body.Controls.Add(_rtf);

            Controls.Add(body);
            Controls.Add(separator);
            Controls.Add(_header);
            Controls.Add(_placeholder);
            _placeholder.BringToFront();

            Resize += (s, e) => UpdateWrapWidth();
        }

        Label CaptionLabel(string text) => new Label
        {
            Text = text,
            AutoSize = true,
            ForeColor = Color.DimGray,
            Margin = new Padding(0, Dpi.S(2), Dpi.S(6), Dpi.S(2)),
        };

        Label ValueLabel(Font font)
        {
            var l = new Label { AutoSize = true, Margin = new Padding(0, Dpi.S(2), 0, Dpi.S(2)), UseMnemonic = false };
            if (font != null) l.Font = font;
            return l;
        }

        void AddRow(Control value, Control caption)
        {
            int row = _header.RowCount++;
            _header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            if (caption == null)
            {
                _header.Controls.Add(value, 0, row);
                _header.SetColumnSpan(value, 2);
            }
            else
            {
                _header.Controls.Add(caption, 0, row);
                _header.Controls.Add(value, 1, row);
            }
        }

        void UpdateWrapWidth()
        {
            int w = Math.Max(Dpi.S(150), ClientSize.Width - Dpi.S(30));
            foreach (var l in new[] { _subject, _from, _date })
                l.MaximumSize = new Size(w, 0);
            foreach (var l in new[] { _to, _cc, _bcc })
                l.MaximumSize = new Size(Math.Max(Dpi.S(100), w - Dpi.S(60)), 0);
            _attachments.MaximumSize = new Size(Math.Max(Dpi.S(100), w - Dpi.S(60)), 0);
        }

        public void Clear()
        {
            _message = null;
            _placeholder.Visible = true;
            _placeholder.BringToFront();
            LoadHtml("<html><body></body></html>");
        }

        public void ShowError(string text)
        {
            _message = null;
            _placeholder.Text = text;
            _placeholder.Visible = true;
            _placeholder.BringToFront();
        }

        public void ShowMessage(PstMessage m)
        {
            _message = m;
            _placeholder.Text = "Seleziona un elemento da leggere.";
            _placeholder.Visible = false;
            _header.SuspendLayout();

            _subject.Text = string.IsNullOrEmpty(m.Subject) ? "(nessun oggetto)" : m.Subject;
            var email = m.SenderEmail;
            var name = m.SenderName;
            _from.Text = string.IsNullOrEmpty(email) || email.Equals(name, StringComparison.OrdinalIgnoreCase) ? name
                       : string.IsNullOrEmpty(name) ? email : $"{name} <{email}>";
            var d = m.Date;
            _date.Text = d.HasValue ? d.Value.ToString("dddd dd/MM/yyyy HH:mm") : "";
            if (m.Importance == 2) _date.Text += "    ! Priorità alta";

            var recips = m.Recipients;
            SetRecipients(_to, _toCaption, recips, 1, m.DisplayTo);
            SetRecipients(_cc, _ccCaption, recips, 2, m.DisplayCc);
            SetRecipients(_bcc, _bccCaption, recips, 3, m.DisplayBcc);

            // corpo
            string html = null, text = null, rtf = null;
            try
            {
                html = m.BodyHtml;
                if (string.IsNullOrWhiteSpace(html))
                {
                    html = null;
                    var rtfStr = Pst.Rtf.Decompress(m.RtfCompressed);
                    if (rtfStr != null)
                    {
                        switch (Pst.Rtf.Detect(rtfStr))
                        {
                            case RtfContent.Html: html = Pst.Rtf.Deencapsulate(rtfStr); break;
                            case RtfContent.Text: text = m.BodyText ?? Pst.Rtf.Deencapsulate(rtfStr); break;
                            default: rtf = rtfStr; break;
                        }
                    }
                    if (html == null && text == null && rtf == null) text = m.BodyText ?? "";
                }
            }
            catch (Exception ex)
            {
                text = "Impossibile leggere il corpo del messaggio: " + ex.Message;
            }

            var attachments = m.Attachments;
            var usedCids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (html != null) html = ReplaceCidImages(html, attachments, usedCids);

            _attachments.Controls.Clear();
            int shown = 0;
            foreach (var a in attachments)
            {
                if (a.ContentId.Length > 0 && usedCids.Contains(a.ContentId)) continue; // immagine inline
                _attachments.Controls.Add(AttachmentLink(a));
                shown++;
            }
            if (shown > 1)
            {
                var all = new LinkLabel { Text = "Salva tutti...", AutoSize = true, Margin = new Padding(Dpi.S(6), Dpi.S(2), 0, Dpi.S(2)) };
                all.LinkClicked += (s, e) => SaveAll();
                _attachments.Controls.Add(all);
            }
            _attachments.Visible = _attCaption.Visible = shown > 0;
            _headersLink.Visible = m.TransportHeaders.Length > 0;
            UpdateWrapWidth();
            _header.ResumeLayout(true);

            if (rtf != null)
            {
                try
                {
                    _rtf.Rtf = rtf;
                    _rtf.Visible = true;
                    _rtf.BringToFront();
                    _browser.Visible = false;
                    return;
                }
                catch (ArgumentException)
                {
                    text = m.BodyText ?? Pst.Rtf.Deencapsulate(rtf);
                }
            }
            _rtf.Visible = false;
            _browser.Visible = true;
            if (html != null) LoadHtml(html);
            else LoadHtml("<html><body><div style=\"white-space:pre-wrap;word-wrap:break-word;font-family:Calibri,'Segoe UI',sans-serif;font-size:11pt\">" +
                          WebUtility.HtmlEncode(text ?? "") + "</div></body></html>");
        }

        static void SetRecipients(Label value, Label caption, List<PstRecipient> recips, int type, string fallback)
        {
            var list = recips.Where(r => r.Type == type).Select(r => r.ToString()).Where(s => s.Length > 0).ToList();
            string text = list.Count > 0 ? string.Join("; ", list) : fallback;
            value.Text = text ?? "";
            value.Visible = caption.Visible = !string.IsNullOrEmpty(text);
        }

        Control AttachmentLink(PstAttachment a)
        {
            string size = a.IsEmbeddedMessage ? "messaggio" : FormatSize(a.Size);
            var link = new LinkLabel
            {
                Text = $"{a.FileName} ({size})",
                AutoSize = true,
                Margin = new Padding(0, Dpi.S(2), Dpi.S(10), Dpi.S(2)),
                UseMnemonic = false,
                Tag = a,
            };
            var menu = new ContextMenuStrip();
            menu.Items.Add("Apri", null, (s, e) => OpenAttachment(a));
            if (!a.IsEmbeddedMessage) menu.Items.Add("Salva con nome...", null, (s, e) => SaveAttachment(a));
            link.LinkClicked += (s, e) => menu.Show(link, new Point(0, link.Height));
            link.ContextMenuStrip = menu;
            return link;
        }

        internal static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#") + " KB";
            return (bytes / 1024.0 / 1024.0).ToString("0.#") + " MB";
        }

        internal static string SafeFileName(string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Trim().TrimEnd('.');
            return name.Length == 0 ? "allegato" : name;
        }

        void OpenAttachment(PstAttachment a)
        {
            try
            {
                if (a.IsEmbeddedMessage)
                {
                    OpenMessageRequested?.Invoke(a.OpenEmbeddedMessage());
                    return;
                }
                var path = TempFiles.NewPath(SafeFileName(a.FileName));
                File.WriteAllBytes(path, a.GetData());
                File.SetAttributes(path, FileAttributes.ReadOnly);
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Impossibile aprire l'allegato: " + ex.Message, "PST Viewer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void SaveAttachment(PstAttachment a)
        {
            using (var dlg = new SaveFileDialog { FileName = SafeFileName(a.FileName), Filter = "Tutti i file|*.*" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try { File.WriteAllBytes(dlg.FileName, a.GetData()); }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Errore durante il salvataggio: " + ex.Message, "PST Viewer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        void SaveAll()
        {
            if (_message == null) return;
            using (var dlg = new FolderBrowserDialog { Description = "Cartella in cui salvare gli allegati" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                int saved = 0;
                foreach (Control c in _attachments.Controls)
                {
                    if (!(c.Tag is PstAttachment a) || a.IsEmbeddedMessage) continue;
                    try
                    {
                        string name = SafeFileName(a.FileName);
                        string path = Path.Combine(dlg.SelectedPath, name);
                        for (int i = 1; File.Exists(path); i++)
                            path = Path.Combine(dlg.SelectedPath, $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
                        File.WriteAllBytes(path, a.GetData());
                        saved++;
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, $"Errore su \"{a.FileName}\": {ex.Message}", "PST Viewer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                MessageBox.Show(this, $"{saved} allegati salvati.", "PST Viewer", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        void ShowHeaders()
        {
            if (_message == null) return;
            using (var f = new Form
            {
                Text = "Intestazioni Internet",
                Size = new Size(Dpi.S(720), Dpi.S(520)),
                StartPosition = FormStartPosition.CenterParent,
                ShowIcon = false,
                ShowInTaskbar = false,
                MinimizeBox = false,
            })
            {
                var tb = new TextBox
                {
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = ScrollBars.Both,
                    WordWrap = false,
                    Dock = DockStyle.Fill,
                    Font = new Font("Consolas", 9.5f),
                    Text = _message.TransportHeaders.Replace("\r\n", "\n").Replace("\n", "\r\n"),
                    BackColor = Color.White,
                };
                f.Controls.Add(tb);
                tb.Select(0, 0);
                f.ShowDialog(this);
            }
        }

        /// <summary>Sostituisce i riferimenti cid: con le immagini allegate (data URI).</summary>
        static string ReplaceCidImages(string html, List<PstAttachment> attachments, HashSet<string> used)
        {
            if (html.IndexOf("cid:", StringComparison.OrdinalIgnoreCase) < 0) return html;
            return Regex.Replace(html, @"cid:([^""'\s>)]+)", m =>
            {
                string cid = WebUtility.HtmlDecode(m.Groups[1].Value);
                var a = attachments.FirstOrDefault(x => x.ContentId.Equals(cid, StringComparison.OrdinalIgnoreCase))
                     ?? attachments.FirstOrDefault(x => !x.IsEmbeddedMessage && x.FileName.Equals(cid, StringComparison.OrdinalIgnoreCase));
                if (a == null || a.IsEmbeddedMessage) return m.Value;
                try
                {
                    var data = a.GetData();
                    string mime = a.MimeType;
                    if (string.IsNullOrEmpty(mime) || !mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) mime = GuessImageMime(a.FileName);
                    if (a.ContentId.Length > 0) used.Add(a.ContentId);
                    return "data:" + mime + ";base64," + Convert.ToBase64String(data);
                }
                catch { return m.Value; }
            }, RegexOptions.IgnoreCase);
        }

        static string GuessImageMime(string name)
        {
            switch (Path.GetExtension(name ?? "").ToLowerInvariant())
            {
                case ".jpg": case ".jpeg": return "image/jpeg";
                case ".gif": return "image/gif";
                case ".bmp": return "image/bmp";
                case ".svg": return "image/svg+xml";
                default: return "image/png";
            }
        }

        void LoadHtml(string html)
        {
            html = HtmlSanitizer.Sanitize(html);
            const string head = "<meta http-equiv=\"X-UA-Compatible\" content=\"IE=edge\">" +
                                "<meta http-equiv=\"Content-Type\" content=\"text/html; charset=utf-8\">" +
                                "<style>body{font-family:Calibri,'Segoe UI',sans-serif;font-size:11pt;margin:8px;word-wrap:break-word}</style>";
            var mHead = Regex.Match(html, @"<head\b[^>]*>", RegexOptions.IgnoreCase);
            if (mHead.Success) html = html.Insert(mHead.Index + mHead.Length, head);
            else
            {
                var mHtml = Regex.Match(html, @"<html\b[^>]*>", RegexOptions.IgnoreCase);
                if (mHtml.Success) html = html.Insert(mHtml.Index + mHtml.Length, "<head>" + head + "</head>");
                else html = "<head>" + head + "</head>" + html;
            }
            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(html)).ToArray();
            _loadingDocument = true;
            _browser.DocumentStream = new MemoryStream(bytes);
        }

        void Browser_Navigating(object sender, WebBrowserNavigatingEventArgs e)
        {
            string url = e.Url?.ToString() ?? "";
            if (url == "about:blank" && _loadingDocument) return; // caricamento del nostro documento
            if (url.StartsWith("about:blank#", StringComparison.OrdinalIgnoreCase)) return; // ancore interne
            e.Cancel = true; // nessuna navigazione: il viewer resta offline
            if (url.Length == 0 || url == "about:blank") return;
            if (url.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) url = url.Substring(6);
            var r = MessageBox.Show(this,
                "Il visualizzatore è offline e non apre collegamenti.\n\n" + url + "\n\nCopiare l'indirizzo negli appunti?",
                "Collegamento", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (r == DialogResult.Yes)
            {
                try { Clipboard.SetText(url); } catch { }
            }
        }

        void Browser_DocumentCompleted(object sender, WebBrowserDocumentCompletedEventArgs e)
        {
            _loadingDocument = false;
            if (Math.Abs(Dpi.Factor - 1f) < 0.01f) return;
            try
            {
                // Zoom ottico in base ai DPI dello schermo (OLECMDID_OPTICAL_ZOOM)
                var ax = _browser.ActiveXInstance;
                ax?.GetType().InvokeMember("ExecWB", BindingFlags.InvokeMethod, null, ax,
                    new object[] { 63, 2, (int)Math.Round(Dpi.Factor * 100), IntPtr.Zero });
            }
            catch { }
        }
    }

    internal static class Dpi
    {
        public static readonly float Factor = GetFactor();

        static float GetFactor()
        {
            try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f; }
            catch { return 1f; }
        }

        public static int S(int px) => (int)Math.Round(px * Factor);
    }
}
