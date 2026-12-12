namespace AMCL.Core;

/// <summary>
/// 语义化版本比较。修字符串序 bug：Ordinal 下 "1.9.4" &gt; "1.20.1"（'9' &gt; '2'），
/// 版本下拉会把旧版排到新版前面。逐段数值比较，非数值段退字典序；
/// 预发布段（-beta/-rc 等）视为更低优先级。
/// </summary>
public static class VersionCompare
{
    /// <summary>比较两个版本号：a 比 b 新返回正数，相等 0，b 更新返回负数。</summary>
    public static int Compare(string? a, string? b)
    {
        var pa = Split(a);
        var pb = Split(b);
        var common = Math.Min(pa.Length, pb.Length);
        for (var i = 0; i < common; i++)
        {
            var na = long.TryParse(pa[i], out var la) ? la : (long?)null;
            var nb = long.TryParse(pb[i], out var lb) ? lb : (long?)null;
            if (na != null && nb != null)
            {
                if (na != nb) return na < nb ? -1 : 1;
                continue;
            }
            var c = string.CompareOrdinal(pa[i], pb[i]);
            if (c != 0) return c < 0 ? -1 : 1;
        }
        if (pa.Length == pb.Length) return 0;
        // 一段更长：多出的是数字段（1.20 &lt; 1.20.1）→ 长的更大；
        // 多出的是预发布段（1.20.1-rc1 &lt; 1.20.1）→ 长的更小
        var longerIsA = pa.Length > pb.Length;
        var extra = (longerIsA ? pa : pb).Skip(common).ToArray();
        var numeric = extra.All(s => long.TryParse(s, out _));
        if (numeric) return longerIsA ? 1 : -1;
        return longerIsA ? -1 : 1;
    }

    private static string[] Split(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return Array.Empty<string>();
        return v.Trim().TrimStart('v', 'V').Split('.', '-', '+', '_');
    }
}
