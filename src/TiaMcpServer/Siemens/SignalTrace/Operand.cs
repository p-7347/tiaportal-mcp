#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace TiaMcpServer.Siemens.SignalTrace
{
    /// <summary>A variable reference: scope + member path, e.g. "G3U5Vision"."2D".CMD.Status.VIS_Ready or #CMD.Status.VIS_Ready.</summary>
    public sealed class Operand
    {
        public string Scope = "";               // GlobalVariable, LocalVariable, LiteralConstant, TypedConstant, Address, ...
        public List<string> Parts = new List<string>(); // member names, each may end with an index text "[3]" / "[#i]"
        public string Constant;                 // for constants and absolute addresses

        public bool IsGlobal => Scope == "GlobalVariable";
        public bool IsLocal => Scope == "LocalVariable";
        public bool IsConstant => Constant != null;

        public static Operand Global(IEnumerable<string> parts) => new Operand { Scope = "GlobalVariable", Parts = parts.ToList() };
        public static Operand Local(IEnumerable<string> parts) => new Operand { Scope = "LocalVariable", Parts = parts.ToList() };

        public Operand With(IEnumerable<string> parts, string scope = null) =>
            new Operand { Scope = scope ?? Scope, Parts = parts.ToList(), Constant = Constant };

        /// <summary>Parses user text: "DB".a.b[3]  /  DB.a.b  /  #a.b  /  %I1.0</summary>
        public static Operand Parse(string text)
        {
            text = (text ?? "").Trim();
            if (text.StartsWith("%")) return new Operand { Scope = "Address", Constant = text.ToUpperInvariant() };
            bool local = text.StartsWith("#");
            if (local) text = text.Substring(1);
            var parts = new List<string>();
            var sb = new StringBuilder();
            bool inQuote = false; int depth = 0;
            foreach (char c in text)
            {
                if (c == '"' && depth == 0) { inQuote = !inQuote; continue; }
                if (!inQuote && c == '[') depth++;
                if (!inQuote && c == ']') depth--;
                if (c == '.' && !inQuote && depth == 0) { parts.Add(sb.ToString().Trim()); sb.Clear(); continue; }
                sb.Append(c);
            }
            if (sb.Length > 0) parts.Add(sb.ToString().Trim());
            parts = parts.Where(p => p.Length > 0).Select(p => p.Replace(" [", "[")).ToList();
            return new Operand { Scope = local ? "LocalVariable" : "GlobalVariable", Parts = parts };
        }

        /// <summary>How 'this' relates to 'target': 0 = no match, 1 = equal, 2 = this is a prefix of target (whole struct), 3 = target is a prefix of this (member of target).
        /// 'fuzzy' is set when a variable index made the match uncertain.</summary>
        public int Relation(Operand target, out bool fuzzy)
        {
            fuzzy = false;
            if (IsConstant || target.IsConstant)
            {
                return IsConstant && target.IsConstant && string.Equals(Constant, target.Constant, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            }
            if (IsGlobal != target.IsGlobal || IsLocal != target.IsLocal) return 0;
            int n = Math.Min(Parts.Count, target.Parts.Count);
            for (int i = 0; i < n; i++)
            {
                if (PartEquals(Parts[i], target.Parts[i], ref fuzzy)) continue;
                // whole array vs one element: 'arr' covers 'arr[5]' (and the other way round)
                SplitIndex(Parts[i], out var an, out var ai);
                SplitIndex(target.Parts[i], out var bn, out var bi);
                if (!string.Equals(an, bn, StringComparison.OrdinalIgnoreCase)) return 0;
                if (ai == null && bi != null && i == Parts.Count - 1) return 2;
                if (ai != null && bi == null && i == target.Parts.Count - 1) return 3;
                return 0;
            }
            if (Parts.Count == target.Parts.Count) return 1;
            return Parts.Count < target.Parts.Count ? 2 : 3;
        }

        private static bool PartEquals(string a, string b, ref bool fuzzy)
        {
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
            SplitIndex(a, out var an, out var ai);
            SplitIndex(b, out var bn, out var bi);
            if (!string.Equals(an, bn, StringComparison.OrdinalIgnoreCase)) return false;
            if (ai == null || bi == null) return false;
            // a variable index on either side may hit the literal one
            if (!IsLiteralIndex(ai) || !IsLiteralIndex(bi)) { fuzzy = true; return true; }
            return false;
        }

        private static bool IsLiteralIndex(string idx) => idx.Split(',').All(s => int.TryParse(s.Trim(), out _));

        public static void SplitIndex(string part, out string name, out string index)
        {
            int i = part.IndexOf('[');
            if (i < 0 || !part.EndsWith("]")) { name = part; index = null; return; }
            name = part.Substring(0, i);
            index = part.Substring(i + 1, part.Length - i - 2);
        }

        public override string ToString()
        {
            if (IsConstant) return Constant;
            var sb = new StringBuilder();
            if (IsLocal) sb.Append('#');
            for (int i = 0; i < Parts.Count; i++)
            {
                if (i > 0) sb.Append('.');
                SplitIndex(Parts[i], out var name, out var idx);
                bool quote = IsGlobal && i == 0 || !IsPlainIdentifier(name);
                sb.Append(quote ? "\"" + name + "\"" : name);
                if (idx != null) sb.Append('[').Append(idx).Append(']');
            }
            return sb.ToString();
        }

        private static bool IsPlainIdentifier(string s) =>
            s.Length > 0 && (char.IsLetter(s[0]) || s[0] == '_') && s.All(c => char.IsLetterOrDigit(c) || c == '_');
    }
}
