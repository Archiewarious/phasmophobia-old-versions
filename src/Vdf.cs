using System;
using System.Collections.Generic;
using System.Text;

namespace PhasmoLauncher
{
    /// <summary>Node of Steam's text KeyValues (vdf/acf). Keeps text positions for in-place edits.</summary>
    public sealed class VdfNode
    {
        public string Name;
        public string Value;                 // for a leaf
        public List<VdfNode> Children;       // for a block
        public int Depth;
        public int ValueStart = -1, ValueEnd = -1;   // position of the leaf value, quotes included
        public int CloseBrace = -1;                  // position of the block's closing brace

        public bool IsBlock { get { return Children != null; } }

        public VdfNode Child(string name)
        {
            if (Children == null) return null;
            foreach (VdfNode c in Children)
                if (string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)) return c;
            return null;
        }

        public VdfNode Path(params string[] names)
        {
            VdfNode n = this;
            foreach (string s in names)
            {
                n = n.Child(s);
                if (n == null) return null;
            }
            return n;
        }

        public string Str(params string[] names)
        {
            VdfNode n = Path(names);
            return n != null && !n.IsBlock ? n.Value : null;
        }
    }

    public static class Vdf
    {
        /// <summary>Wrapper root: its children are the file's top-level keys.</summary>
        public static VdfNode Parse(string text)
        {
            int pos = 0;
            VdfNode root = new VdfNode();
            root.Name = "";
            root.Children = new List<VdfNode>();
            root.Depth = -1;
            ParseBlock(text, ref pos, root, true);
            return root;
        }

        static void ParseBlock(string t, ref int pos, VdfNode parent, bool top)
        {
            while (true)
            {
                int start;
                string key = NextToken(t, ref pos, out start);
                if (key == null)
                {
                    if (!top) parent.CloseBrace = t.Length;
                    return;
                }
                if (key == "}" && start >= 0 && t[start] == '}')
                {
                    parent.CloseBrace = start;
                    return;
                }
                VdfNode n = new VdfNode();
                n.Name = key;
                n.Depth = parent.Depth + 1;
                int vstart;
                string val = NextToken(t, ref pos, out vstart);
                if (val == null) return;
                if (val == "{" && t[vstart] == '{')
                {
                    n.Children = new List<VdfNode>();
                    ParseBlock(t, ref pos, n, false);
                }
                else
                {
                    n.Value = val;
                    n.ValueStart = vstart;
                    n.ValueEnd = pos;
                }
                parent.Children.Add(n);
            }
        }

        // Returns a token (unquoted string, "{" or "}") or null at the end of the text.
        static string NextToken(string t, ref int pos, out int start)
        {
            start = -1;
            while (pos < t.Length)
            {
                char c = t[pos];
                if (char.IsWhiteSpace(c)) { pos++; continue; }
                if (c == '/' && pos + 1 < t.Length && t[pos + 1] == '/')
                {
                    while (pos < t.Length && t[pos] != '\n') pos++;
                    continue;
                }
                if (c == '[')   // skip conditions like [$WIN32]
                {
                    while (pos < t.Length && t[pos] != ']') pos++;
                    pos++;
                    continue;
                }
                break;
            }
            if (pos >= t.Length) return null;
            start = pos;
            char ch = t[pos];
            if (ch == '{' || ch == '}') { pos++; return ch.ToString(); }
            StringBuilder sb = new StringBuilder();
            if (ch == '"')
            {
                pos++;
                while (pos < t.Length && t[pos] != '"')
                {
                    if (t[pos] == '\\' && pos + 1 < t.Length)
                    {
                        char e = t[pos + 1];
                        if (e == 'n') sb.Append('\n');
                        else if (e == 't') sb.Append('\t');
                        else sb.Append(e);
                        pos += 2;
                        continue;
                    }
                    sb.Append(t[pos]);
                    pos++;
                }
                pos++;   // closing quote
                return sb.ToString();
            }
            while (pos < t.Length && !char.IsWhiteSpace(t[pos]) && t[pos] != '{' && t[pos] != '}' && t[pos] != '"')
            {
                sb.Append(t[pos]);
                pos++;
            }
            return sb.ToString();
        }

        public static string Quote(string s)
        {
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        /// <summary>
        /// Sets a value by key path (root included). Only that spot of the text changes:
        /// an existing value is replaced, missing blocks are added before the closing brace of the nearest block.
        /// </summary>
        public static string SetValue(string text, string[] path, string value)
        {
            VdfNode root = Parse(text);
            VdfNode cur = root;
            int i = 0;
            for (; i < path.Length; i++)
            {
                VdfNode next = cur.Child(path[i]);
                if (next == null) break;
                if (i == path.Length - 1)
                {
                    if (next.IsBlock) throw new FormatException("«" + path[i] + "» — блок, а не значение");
                    return text.Substring(0, next.ValueStart) + Quote(value) + text.Substring(next.ValueEnd);
                }
                if (!next.IsBlock) throw new FormatException("«" + path[i] + "» — значение, а не блок");
                cur = next;
            }

            string nl = text.Contains("\r\n") ? "\r\n" : "\n";
            StringBuilder ins = new StringBuilder();
            int depth = cur.Depth + 1;
            for (int k = i; k < path.Length; k++, depth++)
            {
                string ind = new string('\t', depth);
                if (k == path.Length - 1)
                    ins.Append(ind).Append(Quote(path[k])).Append("\t\t").Append(Quote(value)).Append(nl);
                else
                    ins.Append(ind).Append(Quote(path[k])).Append(nl).Append(ind).Append('{').Append(nl);
            }
            for (int k = path.Length - 2; k >= i; k--)
                ins.Append(new string('\t', cur.Depth + 1 + (k - i))).Append('}').Append(nl);

            if (cur == root)
            {
                string body = text;
                if (body.Length > 0 && !body.EndsWith("\n")) body += nl;
                return body + ins.ToString();
            }
            // insert at the start of the line holding the closing brace of cur
            int at = cur.CloseBrace;
            int lineStart = text.LastIndexOf('\n', Math.Max(0, at - 1)) + 1;
            bool braceAlone = text.Substring(lineStart, at - lineStart).Trim().Length == 0;
            if (braceAlone)
                return text.Substring(0, lineStart) + ins.ToString() + text.Substring(lineStart);
            return text.Substring(0, at) + nl + ins.ToString() + text.Substring(at);
        }
    }
}
