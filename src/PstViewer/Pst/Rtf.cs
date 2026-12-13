using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PstViewer.Pst
{
    public enum RtfContent { Rtf, Html, Text }

    /// <summary>
    /// Decompressione RTF (MS-OXRTFCP, "LZFu") e de-incapsulamento HTML/testo (MS-OXRTFEX).
    /// </summary>
    public static class Rtf
    {
        const string Preload =
            "{\\rtf1\\ansi\\mac\\deff0\\deftab720{\\fonttbl;}{\\f0\\fnil \\froman \\fswiss \\fmodern \\fscript \\fdecor MS Sans SerifSymbolArialTimes New RomanCourier{\\colortbl\\red0\\green0\\blue0\r\n\\par \\pard\\plain\\f0\\fs20\\b\\i\\u\\tab\\tx";

        static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

        public static string Decompress(byte[] src)
        {
            if (src == null || src.Length < 16) return null;
            int compSize = BitConverter.ToInt32(src, 0);
            int rawSize = BitConverter.ToInt32(src, 4);
            uint magic = BitConverter.ToUInt32(src, 8);
            if (magic == 0x414C454D) // "MELA": non compresso
            {
                int n = Math.Max(0, Math.Min(rawSize, src.Length - 16));
                return Latin1.GetString(src, 16, n);
            }
            if (magic != 0x75465A4C) return null; // "LZFu"

            var dict = new byte[4096];
            var pre = Encoding.ASCII.GetBytes(Preload);
            Buffer.BlockCopy(pre, 0, dict, 0, pre.Length);
            int wp = pre.Length;
            var output = new MemoryStream(Math.Max(16, Math.Min(rawSize, 64 * 1024 * 1024)));
            int pos = 16;
            int end = Math.Min(src.Length, compSize + 4);
            while (pos < end)
            {
                int control = src[pos++];
                for (int bit = 0; bit < 8 && pos < end; bit++)
                {
                    if ((control & (1 << bit)) == 0)
                    {
                        byte c = src[pos++];
                        output.WriteByte(c);
                        dict[wp] = c;
                        wp = (wp + 1) & 0xFFF;
                    }
                    else
                    {
                        if (pos + 1 >= end) { pos = end; break; }
                        int hi = src[pos], lo = src[pos + 1];
                        pos += 2;
                        int offset = (hi << 4) | (lo >> 4);
                        int len = (lo & 0xF) + 2;
                        if (offset == wp) return Latin1.GetString(output.ToArray());
                        for (int i = 0; i < len; i++)
                        {
                            byte c = dict[(offset + i) & 0xFFF];
                            output.WriteByte(c);
                            dict[wp] = c;
                            wp = (wp + 1) & 0xFFF;
                        }
                    }
                }
            }
            return Latin1.GetString(output.ToArray());
        }

        public static RtfContent Detect(string rtf)
        {
            var head = rtf.Length > 2048 ? rtf.Substring(0, 2048) : rtf;
            if (head.IndexOf("\\fromhtml", StringComparison.Ordinal) >= 0) return RtfContent.Html;
            if (head.IndexOf("\\fromtext", StringComparison.Ordinal) >= 0) return RtfContent.Text;
            return RtfContent.Rtf;
        }

        static readonly HashSet<string> SkipDestinations = new HashSet<string>
        {
            "fonttbl", "colortbl", "stylesheet", "info", "pict", "object", "header", "footer",
            "headerl", "headerr", "footerl", "footerr", "themedata", "colorschememapping",
            "datastore", "latentstyles", "listtable", "listoverridetable", "rsidtbl",
            "generator", "xmlnstbl", "mmathPr", "filetbl", "revtbl", "pgdsctbl", "fldinst",
        };

        sealed class State
        {
            public bool Suppress;   // \htmlrtf attivo
            public bool Skip;       // destinazione ignorata
            public bool HtmlTag;    // dentro \*\htmltag
            public int Uc = 1;
            public State Clone() => (State)MemberwiseClone();
        }

        /// <summary>Estrae l'HTML (o il testo) originale da un RTF incapsulato.</summary>
        public static string Deencapsulate(string rtf)
        {
            var sb = new StringBuilder(rtf.Length);
            var pending = new List<byte>();
            Encoding enc = Encoding.GetEncoding(1252);
            var stack = new Stack<State>();
            var st = new State();
            int skipChars = 0;
            bool pendingStar = false;
            int i = 0, n = rtf.Length;

            bool CanEmit() => !st.Skip && (st.HtmlTag || !st.Suppress);
            void Flush()
            {
                if (pending.Count == 0) return;
                sb.Append(enc.GetString(pending.ToArray()));
                pending.Clear();
            }
            void EmitStr(string s) { if (CanEmit()) { Flush(); sb.Append(s); } }
            void EmitByte(byte b) { if (CanEmit()) pending.Add(b); }

            while (i < n)
            {
                char c = rtf[i];
                if (c == '{')
                {
                    stack.Push(st.Clone());
                    pendingStar = false;
                    i++;
                }
                else if (c == '}')
                {
                    Flush();
                    if (stack.Count > 0) st = stack.Pop();
                    pendingStar = false;
                    i++;
                }
                else if (c == '\\')
                {
                    i++;
                    if (i >= n) break;
                    char c2 = rtf[i];
                    if (char.IsLetter(c2))
                    {
                        int ws = i;
                        while (i < n && char.IsLetter(rtf[i])) i++;
                        string word = rtf.Substring(ws, i - ws);
                        bool hasParam = false;
                        int param = 0;
                        int ps = i;
                        if (i < n && (rtf[i] == '-' || char.IsDigit(rtf[i])))
                        {
                            i++;
                            while (i < n && char.IsDigit(rtf[i])) i++;
                            hasParam = int.TryParse(rtf.Substring(ps, i - ps), out param);
                        }
                        if (i < n && rtf[i] == ' ') i++;

                        if (pendingStar)
                        {
                            pendingStar = false;
                            if (word == "htmltag") { Flush(); st.HtmlTag = true; st.Skip = false; }
                            else st.Skip = true;
                            continue;
                        }
                        switch (word)
                        {
                            case "htmlrtf": Flush(); st.Suppress = !hasParam || param != 0; break;
                            case "par": case "line": EmitStr("\r\n"); break;
                            case "tab": EmitStr("\t"); break;
                            case "uc": st.Uc = hasParam ? param : 1; break;
                            case "u":
                                if (hasParam)
                                {
                                    EmitStr(((char)(param < 0 ? param + 65536 : param)).ToString());
                                    skipChars = st.Uc;
                                }
                                break;
                            case "ansicpg":
                                if (hasParam) { Flush(); try { enc = Encoding.GetEncoding(param); } catch { } }
                                break;
                            case "lquote": EmitStr("‘"); break;
                            case "rquote": EmitStr("’"); break;
                            case "ldblquote": EmitStr("“"); break;
                            case "rdblquote": EmitStr("”"); break;
                            case "bullet": EmitStr("•"); break;
                            case "endash": EmitStr("–"); break;
                            case "emdash": EmitStr("—"); break;
                            default:
                                if (SkipDestinations.Contains(word)) st.Skip = true;
                                break;
                        }
                        continue;
                    }
                    if (c2 == '\'')
                    {
                        if (i + 2 < n && IsHex(rtf[i + 1]) && IsHex(rtf[i + 2]))
                        {
                            byte b = Convert.ToByte(rtf.Substring(i + 1, 2), 16);
                            if (skipChars > 0) skipChars--; else EmitByte(b);
                            i += 3;
                        }
                        else i++;
                        continue;
                    }
                    i++;
                    switch (c2)
                    {
                        case '*': pendingStar = true; break;
                        case '{': case '}': case '\\':
                            if (skipChars > 0) skipChars--; else EmitStr(c2.ToString());
                            break;
                        case '~': EmitStr(" "); break;
                        case '_': EmitStr("-"); break;
                        case '\r': case '\n': EmitStr("\r\n"); break;
                    }
                }
                else if (c == '\r' || c == '\n')
                {
                    i++;
                }
                else
                {
                    if (skipChars > 0) skipChars--;
                    else if (c >= 0x80) EmitByte((byte)c); // byte grezzo nella codepage del documento
                    else if (CanEmit()) { Flush(); sb.Append(c); }
                    i++;
                }
            }
            Flush();
            return sb.ToString();
        }

        static bool IsHex(char c) => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
    }
}
