using System.Text;

namespace TerraformValidation.Infrastructure.Agent;

/// <summary>Line-based unified diff (longest common subsequence), used to show the agent's file changes.</summary>
public static class AgentDiff
{
    private const int Context = 3;
    private const long MaxCells = 4_000_000;

    public sealed record Stats(int Added, int Removed);

    public static (string Diff, Stats Stats) Unified(string? before, string? after, string path)
    {
        var a = SplitLines(before);
        var b = SplitLines(after);
        var ops = Diff(a, b);
        var added = ops.Count(o => o.Kind == '+');
        var removed = ops.Count(o => o.Kind == '-');
        var sb = new StringBuilder();
        sb.Append("--- ").AppendLine(before is null ? "/dev/null" : "a/" + path);
        sb.Append("+++ ").AppendLine(after is null ? "/dev/null" : "b/" + path);

        // Group changes into hunks with Context lines around them.
        var i = 0;
        while (i < ops.Count)
        {
            if (ops[i].Kind == ' ') { i++; continue; }
            var start = Math.Max(0, i - Context);
            var end = i;
            var lastChange = i;
            while (end < ops.Count)
            {
                if (ops[end].Kind != ' ') lastChange = end;
                else if (end - lastChange > Context * 2) break;
                end++;
            }
            end = Math.Min(ops.Count, lastChange + Context + 1);

            var oldStart = ops[start].OldLine;
            var newStart = ops[start].NewLine;
            var oldCount = ops.Skip(start).Take(end - start).Count(o => o.Kind != '+');
            var newCount = ops.Skip(start).Take(end - start).Count(o => o.Kind != '-');
            sb.AppendLine($"@@ -{(oldCount == 0 ? oldStart : oldStart + 1)},{oldCount} +{(newCount == 0 ? newStart : newStart + 1)},{newCount} @@");
            for (var k = start; k < end; k++)
                sb.Append(ops[k].Kind).AppendLine(ops[k].Text);
            i = end;
        }
        return (sb.ToString(), new Stats(added, removed));
    }

    private readonly record struct Op(char Kind, string Text, int OldLine, int NewLine);

    private static string[] SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<string>();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        return lines.Length > 0 && lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    private static List<Op> Diff(string[] a, string[] b)
    {
        // Trim the common prefix and suffix so the LCS table only covers the changed middle.
        var prefix = 0;
        while (prefix < a.Length && prefix < b.Length && a[prefix] == b[prefix]) prefix++;
        var suffix = 0;
        while (suffix < a.Length - prefix && suffix < b.Length - prefix && a[^(suffix + 1)] == b[^(suffix + 1)]) suffix++;

        var ops = new List<Op>(a.Length + b.Length);
        for (var k = 0; k < prefix; k++) ops.Add(new Op(' ', a[k], k, k));

        var n = a.Length - prefix - suffix;
        var m = b.Length - prefix - suffix;
        if ((long)n * m > MaxCells)
        {
            // Too large for a table: show the middle as removed then added.
            for (var k = 0; k < n; k++) ops.Add(new Op('-', a[prefix + k], prefix + k, prefix));
            for (var k = 0; k < m; k++) ops.Add(new Op('+', b[prefix + k], prefix + n, prefix + k));
        }
        else
        {
            var lcs = new int[n + 1, m + 1];
            for (var x = n - 1; x >= 0; x--)
            for (var y = m - 1; y >= 0; y--)
                lcs[x, y] = a[prefix + x] == b[prefix + y] ? lcs[x + 1, y + 1] + 1 : Math.Max(lcs[x + 1, y], lcs[x, y + 1]);

            int i = 0, j = 0;
            while (i < n || j < m)
            {
                if (i < n && j < m && a[prefix + i] == b[prefix + j])
                {
                    ops.Add(new Op(' ', a[prefix + i], prefix + i, prefix + j));
                    i++; j++;
                }
                else if (i < n && (j == m || lcs[i + 1, j] >= lcs[i, j + 1]))
                {
                    // Removals before additions, as in git's output.
                    ops.Add(new Op('-', a[prefix + i], prefix + i, prefix + j));
                    i++;
                }
                else
                {
                    ops.Add(new Op('+', b[prefix + j], prefix + i, prefix + j));
                    j++;
                }
            }
        }

        for (var k = 0; k < suffix; k++)
            ops.Add(new Op(' ', a[a.Length - suffix + k], a.Length - suffix + k, b.Length - suffix + k));
        return ops;
    }
}
