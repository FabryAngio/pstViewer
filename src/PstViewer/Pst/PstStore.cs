using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PstViewer.Pst
{
    /// <summary>ID delle proprietà MAPI usate.</summary>
    internal static class Tags
    {
        public const ushort Importance = 0x0017;
        public const ushort MessageClass = 0x001A;
        public const ushort Subject = 0x0037;
        public const ushort ClientSubmitTime = 0x0039;
        public const ushort SentRepresentingName = 0x0042;
        public const ushort SentRepresentingEmail = 0x0065;
        public const ushort TransportHeaders = 0x007D;
        public const ushort SenderName = 0x0C1A;
        public const ushort SenderEmail = 0x0C1F;
        public const ushort RecipientType = 0x0C15;
        public const ushort DisplayBcc = 0x0E02;
        public const ushort DisplayCc = 0x0E03;
        public const ushort DisplayTo = 0x0E04;
        public const ushort DeliveryTime = 0x0E06;
        public const ushort MessageFlags = 0x0E07;
        public const ushort MessageSize = 0x0E08;
        public const ushort AttachSize = 0x0E20;
        public const ushort Body = 0x1000;
        public const ushort RtfCompressed = 0x1009;
        public const ushort Html = 0x1013;
        public const ushort DisplayName = 0x3001;
        public const ushort EmailAddress = 0x3003;
        public const ushort CreationTime = 0x3007;
        public const ushort IpmSubtreeEntryId = 0x35E0;
        public const ushort ContentCount = 0x3602;
        public const ushort ContentUnread = 0x3603;
        public const ushort Subfolders = 0x360A;
        public const ushort ContainerClass = 0x3613;
        public const ushort AttachData = 0x3701;
        public const ushort AttachFilename = 0x3704;
        public const ushort AttachMethod = 0x3705;
        public const ushort AttachLongFilename = 0x3707;
        public const ushort AttachMimeTag = 0x370E;
        public const ushort AttachContentId = 0x3712;
        public const ushort AttachFlags = 0x3714;
        public const ushort SmtpAddress = 0x39FE;
        public const ushort MessageCodepage = 0x3FFD;
        public const ushort InternetCodepage = 0x3FDE;
        public const ushort SenderSmtp = 0x5D01;
        public const ushort SentRepresentingSmtp = 0x5D02;
        public const ushort AttachmentHidden = 0x7FFE;
        public const ushort LtpRowId = 0x67F2;
    }

    public sealed class PstStore : IDisposable
    {
        internal readonly PstFile File;
        public string DisplayName { get; }
        public PstFolder RootFolder { get; }
        /// <summary>Cartella "Inizio file di dati" (IPM subtree), se presente.</summary>
        public PstFolder TopFolder { get; }

        public PstStore(string path)
        {
            File = new PstFile(path);
            try
            {
                string name = null;
                PstFolder top = null;
                var storeNode = GetNode(0x21);
                PropertyContext storePc = null;
                if (storeNode != null)
                {
                    try { storePc = new PropertyContext(storeNode); name = storePc.GetString(Tags.DisplayName); }
                    catch (PstFormatException) { }
                }
                DisplayName = string.IsNullOrEmpty(name) ? System.IO.Path.GetFileNameWithoutExtension(path) : name;
                RootFolder = new PstFolder(this, 0x122, DisplayName, 0, 0, true);

                var eid = storePc?.GetBinary(Tags.IpmSubtreeEntryId);
                if (eid != null && eid.Length >= 24)
                {
                    uint nid = BitConverter.ToUInt32(eid, 20);
                    if (GetNode(nid) != null) top = new PstFolder(this, nid, DisplayName, 0, 0, true);
                }
                TopFolder = top ?? RootFolder;
            }
            catch
            {
                File.Dispose();
                throw;
            }
        }

        public string FilePath => File.Path;

        internal PstNode GetNode(uint nid) => File.TryGetNode(nid, out var r) ? new PstNode(File, r) : null;

        public PstMessage OpenMessage(uint nid)
        {
            var node = GetNode(nid);
            if (node == null) throw new PstFormatException("Messaggio non trovato.");
            return new PstMessage(this, node);
        }

        public void Dispose() => File.Dispose();
    }

    public sealed class PstFolder
    {
        readonly PstStore _store;
        public uint Nid { get; }
        public string Name { get; }
        public int ContentCount { get; }
        public int UnreadCount { get; }
        public bool HasSubfolders { get; }

        internal PstFolder(PstStore store, uint nid, string name, int count, int unread, bool hasSub)
        {
            _store = store; Nid = nid; Name = name; ContentCount = count; UnreadCount = unread; HasSubfolders = hasSub;
        }

        public PstStore Store => _store;

        public List<PstFolder> GetSubfolders()
        {
            var list = new List<PstFolder>();
            var node = _store.GetNode((Nid & ~0x1Fu) | 0x0D);
            if (node == null) return list;
            var tc = new TableContext(node);
            foreach (var row in tc.Rows)
            {
                uint nid = row.RowId;
                if (nid == Nid) continue;
                list.Add(new PstFolder(_store, nid,
                    row.GetString(Tags.DisplayName) ?? "(senza nome)",
                    row.GetInt(Tags.ContentCount) ?? 0,
                    row.GetInt(Tags.ContentUnread) ?? 0,
                    row.GetBool(Tags.Subfolders)));
            }
            return list;
        }

        public List<MessageSummary> GetMessages()
        {
            var list = new List<MessageSummary>();
            var node = _store.GetNode((Nid & ~0x1Fu) | 0x0E);
            if (node == null) return list;
            var tc = new TableContext(node);
            list.Capacity = tc.RowCount;
            foreach (var row in tc.Rows)
            {
                int flags = row.GetInt(Tags.MessageFlags) ?? 0;
                list.Add(new MessageSummary
                {
                    Nid = row.RowId,
                    Subject = PstMessage.CleanSubject(row.GetString(Tags.Subject)),
                    From = row.GetString(Tags.SentRepresentingName) ?? row.GetString(Tags.SenderName) ?? "",
                    To = row.GetString(Tags.DisplayTo) ?? "",
                    Date = row.GetTime(Tags.DeliveryTime) ?? row.GetTime(Tags.ClientSubmitTime) ?? row.GetTime(Tags.CreationTime),
                    Size = row.GetInt(Tags.MessageSize) ?? 0,
                    IsRead = (flags & 0x1) != 0,
                    HasAttachments = (flags & 0x10) != 0,
                    Importance = row.GetInt(Tags.Importance) ?? 1,
                    MessageClass = row.GetString(Tags.MessageClass) ?? "",
                });
            }
            return list;
        }

        public override string ToString() => Name;
    }

    public sealed class MessageSummary
    {
        public uint Nid;
        public string Subject;
        public string From;
        public string To;
        public DateTime? Date;
        public int Size;
        public bool IsRead;
        public bool HasAttachments;
        public int Importance;
        public string MessageClass;
    }

    public sealed class PstRecipient
    {
        public int Type; // 1 = A, 2 = Cc, 3 = Ccn
        public string Name;
        public string Email;

        public override string ToString()
        {
            if (string.IsNullOrEmpty(Email) || string.Equals(Email, Name, StringComparison.OrdinalIgnoreCase)) return Name ?? Email ?? "";
            if (string.IsNullOrEmpty(Name)) return Email;
            return $"{Name} <{Email}>";
        }
    }

    public sealed class PstMessage
    {
        readonly PstStore _store;
        readonly PstNode _node;
        readonly PropertyContext _pc;
        List<PstRecipient> _recipients;
        List<PstAttachment> _attachments;

        internal PstMessage(PstStore store, PstNode node)
        {
            _store = store;
            _node = node;
            _pc = new PropertyContext(node);
            int? cp = _pc.GetInt(Tags.MessageCodepage) ?? _pc.GetInt(Tags.InternetCodepage);
            var enc = TryGetEncoding(cp);
            if (enc != null) _pc.AnsiEncoding = enc;
        }

        internal static Encoding TryGetEncoding(int? cp)
        {
            if (cp == null || cp <= 0) return null;
            try { return Encoding.GetEncoding(cp.Value); } catch { return null; }
        }

        internal static string CleanSubject(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            // Prefisso normalizzato: \x01 + carattere che indica la lunghezza del prefisso
            if (s.Length >= 2 && s[0] == '\u0001') s = s.Substring(2);
            return s;
        }

        public string Subject => CleanSubject(_pc.GetString(Tags.Subject));
        public string MessageClass => _pc.GetString(Tags.MessageClass) ?? "";

        public string SenderName => _pc.GetString(Tags.SentRepresentingName) ?? _pc.GetString(Tags.SenderName) ?? "";

        public string SenderEmail
        {
            get
            {
                foreach (var t in new[] { Tags.SentRepresentingSmtp, Tags.SenderSmtp, Tags.SentRepresentingEmail, Tags.SenderEmail })
                {
                    var s = _pc.GetString(t);
                    if (!string.IsNullOrEmpty(s) && s.Contains("@")) return s;
                }
                return _pc.GetString(Tags.SenderEmail) ?? "";
            }
        }

        public DateTime? Date => _pc.GetTime(Tags.DeliveryTime) ?? _pc.GetTime(Tags.ClientSubmitTime) ?? _pc.GetTime(Tags.CreationTime);
        public DateTime? SentDate => _pc.GetTime(Tags.ClientSubmitTime);
        public string DisplayTo => _pc.GetString(Tags.DisplayTo) ?? "";
        public string DisplayCc => _pc.GetString(Tags.DisplayCc) ?? "";
        public string DisplayBcc => _pc.GetString(Tags.DisplayBcc) ?? "";
        public string TransportHeaders => _pc.GetString(Tags.TransportHeaders) ?? "";
        public int Importance => _pc.GetInt(Tags.Importance) ?? 1;

        public string BodyText => _pc.GetString(Tags.Body);

        public string BodyHtml
        {
            get
            {
                if (!_pc.TryGetRaw(Tags.Html, out var type, out var raw)) return null;
                if (type == PropType.Unicode) return Encoding.Unicode.GetString(raw).TrimEnd('\0');
                if (raw == null || raw.Length == 0) return null;
                var enc = TryGetEncoding(_pc.GetInt(Tags.InternetCodepage)) ?? DetectHtmlEncoding(raw);
                return enc.GetString(raw).TrimEnd('\0');
            }
        }

        static Encoding DetectHtmlEncoding(byte[] raw)
        {
            if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF) return Encoding.UTF8;
            var head = Encoding.ASCII.GetString(raw, 0, Math.Min(raw.Length, 2048));
            var m = System.Text.RegularExpressions.Regex.Match(head, @"charset\s*=\s*[""']?([\w\-]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success)
            {
                try { return Encoding.GetEncoding(m.Groups[1].Value); } catch { }
            }
            return Encoding.Default;
        }

        public byte[] RtfCompressed => _pc.GetBinary(Tags.RtfCompressed);

        public List<PstRecipient> Recipients
        {
            get
            {
                if (_recipients != null) return _recipients;
                _recipients = new List<PstRecipient>();
                try
                {
                    var sub = _node.GetSubnode(0x692);
                    if (sub != null)
                    {
                        var tc = new TableContext(sub);
                        foreach (var row in tc.Rows)
                        {
                            row.AnsiEncoding = _pc.AnsiEncoding;
                            string email = row.GetString(Tags.SmtpAddress);
                            if (string.IsNullOrEmpty(email)) email = row.GetString(Tags.EmailAddress);
                            _recipients.Add(new PstRecipient
                            {
                                Type = row.GetInt(Tags.RecipientType) ?? 1,
                                Name = row.GetString(Tags.DisplayName),
                                Email = email,
                            });
                        }
                    }
                }
                catch (PstFormatException) { }
                return _recipients;
            }
        }

        public List<PstAttachment> Attachments
        {
            get
            {
                if (_attachments != null) return _attachments;
                _attachments = new List<PstAttachment>();
                try
                {
                    var sub = _node.GetSubnode(0x671);
                    if (sub != null)
                    {
                        var tc = new TableContext(sub);
                        foreach (var row in tc.Rows)
                        {
                            var an = _node.GetSubnode(row.RowId);
                            if (an == null) continue;
                            try { _attachments.Add(new PstAttachment(_store, an, _pc.AnsiEncoding)); }
                            catch (PstFormatException) { }
                        }
                    }
                }
                catch (PstFormatException) { }
                return _attachments;
            }
        }
    }

    public sealed class PstAttachment
    {
        readonly PstStore _store;
        readonly PropertyContext _pc;

        internal PstAttachment(PstStore store, PstNode node, Encoding enc)
        {
            _store = store;
            _pc = new PropertyContext(node);
            if (enc != null) _pc.AnsiEncoding = enc;
        }

        public string FileName
        {
            get
            {
                var n = _pc.GetString(Tags.AttachLongFilename);
                if (string.IsNullOrEmpty(n)) n = _pc.GetString(Tags.AttachFilename);
                if (string.IsNullOrEmpty(n)) n = _pc.GetString(Tags.DisplayName);
                if (string.IsNullOrEmpty(n)) n = IsEmbeddedMessage ? "Messaggio allegato" : "allegato";
                return n;
            }
        }

        public int Method => _pc.GetInt(Tags.AttachMethod) ?? 1;
        public bool IsEmbeddedMessage => Method == 5;
        public int Size => _pc.GetInt(Tags.AttachSize) ?? 0;
        public string MimeType => _pc.GetString(Tags.AttachMimeTag) ?? "";
        public string ContentId => (_pc.GetString(Tags.AttachContentId) ?? "").Trim('<', '>', ' ');
        public bool IsHidden => _pc.GetBool(Tags.AttachmentHidden);

        public byte[] GetData()
        {
            if (IsEmbeddedMessage) return null;
            return _pc.GetBinary(Tags.AttachData) ?? new byte[0];
        }

        public PstMessage OpenEmbeddedMessage()
        {
            if (!_pc.TryGetHnid(Tags.AttachData, out var type, out var hnid)) throw new PstFormatException("Messaggio allegato non trovato.");
            var node = _pc.Node;
            PstNode msgNode = null;
            if ((hnid & 0x1F) != 0)
            {
                // HNID che punta direttamente al sottonodo
                var direct = node.GetSubnode(hnid);
                if (direct != null)
                {
                    var blocks = node.File.ReadDataBlocks(direct.Ref.BidData);
                    if (blocks.Count > 0 && blocks[0].Length > 3 && blocks[0][2] == 0xEC && blocks[0][3] == 0xBC) msgNode = direct;
                }
            }
            if (msgNode == null)
            {
                // PtypObject: { NID del sottonodo (4 byte), dimensione (4 byte) }
                var raw = _pc.GetBinary(Tags.AttachData);
                if (raw == null || raw.Length < 4) throw new PstFormatException("Messaggio allegato non valido.");
                msgNode = node.GetSubnode(BitConverter.ToUInt32(raw, 0));
            }
            if (msgNode == null) throw new PstFormatException("Messaggio allegato non trovato.");
            return new PstMessage(_store, msgNode);
        }
    }
}
