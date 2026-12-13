using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace PstViewer.UI
{
    /// <summary>
    /// Rende l'HTML di una mail sicuro da visualizzare offline: rimuove script, frame, oggetti,
    /// gestori di eventi e qualsiasi riferimento a risorse esterne (http, https, ftp, file, UNC...).
    /// Sono ammessi solo dati inline (data:), quindi il visualizzatore non apre MAI connessioni.
    /// Il parsing dei tag segue le regole del browser (valori tra virgolette che contengono '>').
    /// </summary>
    internal static class HtmlSanitizer
    {
        const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant;

        static readonly Regex CssUrl = new Regex(@"url\s*\(\s*(['""]?)(.*?)\1\s*\)", Opt);
        static readonly Regex CssImport = new Regex(@"@import[^;]*;?", Opt);
        static readonly Regex CssExpression = new Regex(@"(expression\s*\(|behavior\s*:|-ms-behavior\s*:|-moz-binding\s*:)", Opt);
        static readonly Regex CssEscape = new Regex(@"\\[0-9a-fA-F]{1,6}\s?|\\", Opt);

        /// <summary>Tag eliminati insieme al loro contenuto.</summary>
        static readonly HashSet<string> DropWithContent = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "script", "iframe", "object", "applet", "noembed", "noframes", "xml", "template",
        };

        /// <summary>Tag eliminati (solo il tag).</summary>
        static readonly HashSet<string> DropTag = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "link", "base", "embed", "frame", "frameset", "meta", "bgsound", "param", "import", "portal",
        };

        static readonly HashSet<string> UrlAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "src", "lowsrc", "dynsrc", "background", "poster", "data", "action", "formaction",
            "codebase", "srcset", "longdesc", "cite", "profile", "usemap", "classid",
            "archive", "manifest", "icon", "ping", "imagesrcset", "srcdoc",
        };

        public static string Sanitize(string html)
        {
            if (string.IsNullOrEmpty(html)) return "";
            var sb = new StringBuilder(html.Length);
            int i = 0, n = html.Length;
            while (i < n)
            {
                char c = html[i];
                if (c != '<') { sb.Append(c); i++; continue; }

                if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
                {
                    int e = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    i = e < 0 ? n : e + 3; // commenti rimossi (anche quelli condizionali)
                    continue;
                }
                if (i + 1 < n && (html[i + 1] == '!' || html[i + 1] == '?'))
                {
                    int e = html.IndexOf('>', i);
                    i = e < 0 ? n : e + 1; // doctype / processing instruction
                    continue;
                }
                bool closing = i + 1 < n && html[i + 1] == '/';
                int j = i + (closing ? 2 : 1);
                if (j >= n || !char.IsLetter(html[j])) { sb.Append("&lt;"); i++; continue; }

                int ns = j;
                while (j < n && !char.IsWhiteSpace(html[j]) && html[j] != '>' && html[j] != '/') j++;
                string name = html.Substring(ns, j - ns);
                if (!IsValidName(name)) { sb.Append("&lt;"); i++; continue; }
                var attrs = ParseAttributes(html, ref j);
                i = j;

                if (DropWithContent.Contains(name))
                {
                    if (!closing) i = SkipUntilClosing(html, i, name);
                    continue;
                }
                if (DropTag.Contains(name)) continue;

                if (closing) { sb.Append("</").Append(name).Append('>'); continue; }

                sb.Append('<').Append(name);
                bool isLink = name.Equals("a", StringComparison.OrdinalIgnoreCase) || name.Equals("area", StringComparison.OrdinalIgnoreCase);
                foreach (var a in attrs)
                {
                    string clean = SanitizeAttribute(a.Key, a.Value, isLink);
                    if (clean == null) continue;
                    sb.Append(' ').Append(a.Key);
                    if (a.Value != null) sb.Append("=\"").Append(WebUtility.HtmlEncode(clean)).Append('"');
                }
                sb.Append('>');

                if (name.Equals("style", StringComparison.OrdinalIgnoreCase))
                {
                    int e = IndexOfIgnoreCase(html, "</style", i);
                    if (e < 0) e = n;
                    sb.Append(SanitizeCss(html.Substring(i, e - i)));
                    i = e;
                }
            }
            return sb.ToString();
        }

        /// <summary>Parsing degli attributi fino al '>' di chiusura (rispettando le virgolette).</summary>
        static List<KeyValuePair<string, string>> ParseAttributes(string s, ref int j)
        {
            var list = new List<KeyValuePair<string, string>>();
            int n = s.Length;
            while (j < n)
            {
                while (j < n && (char.IsWhiteSpace(s[j]) || s[j] == '/')) j++;
                if (j >= n) break;
                if (s[j] == '>') { j++; break; }
                int ns = j;
                j++;
                while (j < n && !char.IsWhiteSpace(s[j]) && s[j] != '=' && s[j] != '>' && s[j] != '/') j++;
                string name = s.Substring(ns, j - ns);
                int k = j;
                while (k < n && char.IsWhiteSpace(s[k])) k++;
                string value = null;
                if (k < n && s[k] == '=')
                {
                    k++;
                    while (k < n && char.IsWhiteSpace(s[k])) k++;
                    if (k < n && (s[k] == '"' || s[k] == '\''))
                    {
                        char q = s[k];
                        int e = s.IndexOf(q, k + 1);
                        if (e < 0) e = n;
                        value = s.Substring(k + 1, e - k - 1);
                        k = Math.Min(n, e + 1);
                    }
                    else
                    {
                        int vs = k;
                        while (k < n && !char.IsWhiteSpace(s[k]) && s[k] != '>') k++;
                        value = s.Substring(vs, k - vs);
                    }
                    j = k;
                }
                list.Add(new KeyValuePair<string, string>(name, value == null ? null : WebUtility.HtmlDecode(value)));
            }
            return list;
        }

        static int SkipUntilClosing(string s, int from, string name)
        {
            int e = IndexOfIgnoreCase(s, "</" + name, from);
            if (e < 0) return s.Length;
            int gt = s.IndexOf('>', e);
            return gt < 0 ? s.Length : gt + 1;
        }

        static int IndexOfIgnoreCase(string s, string what, int from) =>
            s.IndexOf(what, from, StringComparison.OrdinalIgnoreCase);

        /// <summary>Restituisce il valore ripulito, oppure null se l'attributo va rimosso.</summary>
        static string SanitizeAttribute(string name, string value, bool isLink)
        {
            string lname = name.ToLowerInvariant();
            if (lname.StartsWith("on")) return null;             // gestori di eventi (script)
            if (!IsValidName(lname)) return null;
            if (value == null) return "";
            if (IsScriptUrl(value)) return null;
            if (lname == "style") return SanitizeCss(value);
            if (lname == "href" || lname.EndsWith(":href"))
                return (isLink && lname == "href") || IsLocalUrl(value) ? value : null; // i link non vengono mai aperti
            if (UrlAttributes.Contains(lname) || lname.EndsWith("src") || lname.EndsWith("srcset"))
                return IsLocalUrl(value) ? value : null;
            return value;
        }

        static bool IsValidName(string n)
        {
            foreach (char ch in n)
                if (!(char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == ':' || ch == '.')) return false;
            return n.Length > 0;
        }

        static string SanitizeCss(string css)
        {
            if (string.IsNullOrEmpty(css)) return css;
            if (css.IndexOf('\\') >= 0) css = CssEscape.Replace(css, ""); // escape CSS usati per offuscare
            css = CssImport.Replace(css, "");
            css = CssExpression.Replace(css, "x-blocked:");
            css = CssUrl.Replace(css, m => IsLocalUrl(m.Groups[2].Value) ? m.Value : "none");
            return css;
        }

        static bool IsScriptUrl(string v)
        {
            var s = Regex.Replace(v ?? "", @"[\s\x00-\x1f]", "").ToLowerInvariant();
            return s.StartsWith("javascript:") || s.StartsWith("vbscript:") || s.StartsWith("livescript:") || s.StartsWith("mocha:");
        }

        /// <summary>Solo dati inline (data:) e ancore interne sono ammessi.</summary>
        static bool IsLocalUrl(string v)
        {
            var s = (v ?? "").Trim().ToLowerInvariant();
            return s.Length == 0 || s.StartsWith("data:") || s.StartsWith("#");
        }
    }
}
