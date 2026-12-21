#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpServer.Siemens.SignalTrace
{
    public sealed class ExecPoint
    {
        public string Ob = "";        // e.g. "OB1"
        public int Seq;               // order inside that OB's tree (network visits)
        public string Path = "";      // "Main NW1 > Program Call NW2 > ... > FB_Camera NW4"
        public bool Conditional;      // somewhere on the path a call has an EN / IF condition
        public override string ToString() => $"{Ob}#{Seq}{(Conditional ? " (cond. call)" : "")}";
    }

    /// <summary>
    /// Static execution order: expands every OB through its calls (network order, calls in network order)
    /// and numbers each network visit. A block called from several places gets several points.
    /// </summary>
    public sealed class ExecOrder
    {
        private readonly Dictionary<string, BlockModel> _blocks;
        private readonly Dictionary<string, List<ExecPoint>> _points = new Dictionary<string, List<ExecPoint>>(StringComparer.OrdinalIgnoreCase);
        public List<string> Obs = new List<string>();
        public int Total;

        public ExecOrder(Dictionary<string, BlockModel> blocks)
        {
            _blocks = blocks;
            var obs = blocks.Values.Where(b => b.Type == "OB")
                .OrderBy(b => b.SecondaryType == "ProgramCycle" ? 0 : 1).ThenBy(b => b.Number).ToList();
            foreach (var ob in obs)
            {
                int seq = 0;
                string label = "OB" + ob.Number;
                Obs.Add($"{label} {ob.Name}" + (ob.SecondaryType.Length > 0 ? $" ({ob.SecondaryType})" : ""));
                Expand(ob, label, "", false, ref seq, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
                Total += seq;
            }
        }

        public static string Key(string block, int network) => block + "|" + network;

        public List<ExecPoint> PointsOf(string block, int network, string mustContain = null)
        {
            if (!_points.TryGetValue(Key(block, network), out var list)) return new List<ExecPoint>();
            return mustContain == null ? list : list.Where(p => p.Path.IndexOf(mustContain, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        }

        public bool IsCyclic(string ob) => Obs.FirstOrDefault(o => o.StartsWith(ob + " ", StringComparison.Ordinal))?.Contains("ProgramCycle") ?? false;

        private void Expand(BlockModel b, string ob, string path, bool cond, ref int seq, HashSet<string> stack, int depth)
        {
            if (depth > 30 || !stack.Add(b.Name)) return;
            foreach (var n in b.Networks)
            {
                seq++;
                string here = (path.Length > 0 ? path + " > " : "") + b.Name + " NW" + n.Index;
                var key = Key(b.Name, n.Index);
                if (!_points.TryGetValue(key, out var list)) _points[key] = list = new List<ExecPoint>();
                list.Add(new ExecPoint { Ob = ob, Seq = seq, Path = here, Conditional = cond });

                if (n.Flg != null)
                {
                    foreach (var c in n.Flg.CallsInOrder)
                    {
                        if (_blocks.TryGetValue(c.Call.Callee, out var callee) && callee.Type != "OB")
                            Expand(callee, ob, here, cond || n.Flg.IsConditional(c), ref seq, stack, depth + 1);
                    }
                }
                if (n.Scl != null)
                {
                    foreach (var c in n.Scl.Calls)
                    {
                        if (_blocks.TryGetValue(c.Call.Callee, out var callee) && callee.Type != "OB")
                            Expand(callee, ob, here, cond || c.Conditional, ref seq, stack, depth + 1);
                    }
                }
            }
            stack.Remove(b.Name);
        }
    }
}
