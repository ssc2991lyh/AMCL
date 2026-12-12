using System.Text;

namespace AMCL.Core;

/// <summary>一段带格式的文本（MC 文本的解析结果）。</summary>
public sealed record McSegment(
    string Text,
    string? Color,        // 颜色代码字符（'0'-'f'），null = 继承上一段
    bool Bold,
    bool Italic,
    bool Underline,
    bool Strikethrough,
    bool Obfuscated)
{
    /// <summary>颜色字符 → #RRGGBB（十六进制颜色用 '#' 前缀或 'x' 标记，这里给标准化值）。</summary>
    public string? ColorHex => McFormat.ColorOf(Color);
}

/// <summary>
/// Minecraft 的 <c>§</c> 格式码解析，按原版 <c>StringDecomposer</c> 的规则来：
/// <list type="bullet">
/// <item><c>§</c> + <c>0-9 a-f</c>（不分大小写）= 颜色</item>
/// <item><c>§</c> + <c>k l m n o</c> = 乱码 / 粗体 / 删除线 / 下划线 / 斜体</item>
/// <item><c>§</c> + <c>r</c> = 重置全部格式</item>
/// <item><c>§x§R§R§G§G§B§B</c> = 基岩版 RGB 颜色（<c>§x</c> 后面跟 6 组 <c>§</c>+十六进制）</item>
/// <item><c>§#RRGGBB</c> = 部分 Java 插件用的 RGB 写法</item>
/// <item><b>其它</b>：<c>§</c> 后面的字符不是合法代码 → 这个 <c>§</c> 当<b>普通字符</b>留着（原版行为）</item>
/// </list>
/// <para>之前为了显示资源包名，只是「碰到 § 就砍两个字符」——那样遇到 RGB 写法会剩下一串
/// <c>#FFAA00</c> 的碎片，遇到孤零零的 <c>§</c> 又会把它吞掉。现在按规则来。</para>
/// </summary>
public static class McFormat
{
    /// <summary>颜色代码 → #RRGGBB（原版 16 色的固定值）。</summary>
    private static readonly Dictionary<char, string> Colors = new()
    {
        ['0'] = "#000000", ['1'] = "#0000AA", ['2'] = "#00AA00", ['3'] = "#00AAAA",
        ['4'] = "#AA0000", ['5'] = "#AA00AA", ['6'] = "#FFAA00", ['7'] = "#AAAAAA",
        ['8'] = "#555555", ['9'] = "#5555FF", ['a'] = "#55FF55", ['b'] = "#55FFFF",
        ['c'] = "#FF5555", ['d'] = "#FF55FF", ['e'] = "#FFFF55", ['f'] = "#FFFFFF",
    };

    /// <summary>颜色代码 → #RRGGBB；十六进制颜色原样返回；未知返回 null。</summary>
    public static string? ColorOf(string? code)
    {
        if (string.IsNullOrEmpty(code)) return null;
        if (code.Length > 1 && code[0] == '#') return code;
        return Colors.TryGetValue(char.ToLowerInvariant(code[0]), out var hex) ? hex : null;
    }

    private static bool IsColor(char c) => char.ToLowerInvariant(c) is >= '0' and <= '9' or >= 'a' and <= 'f';
    private static bool IsFormat(char c) => char.ToLowerInvariant(c) is 'k' or 'l' or 'm' or 'n' or 'o' or 'r';

    /// <summary>
    /// 按原版规则把带格式码的字符串切成若干段。
    /// <para>做 UI 不想逐段上色时用 <see cref="Strip"/> 直接拿纯文本即可。</para>
    /// </summary>
    public static List<McSegment> Parse(string? text)
    {
        var result = new List<McSegment>();
        if (string.IsNullOrEmpty(text)) return result;

        var buffer = new StringBuilder();
        string? color = null;
        bool bold = false, italic = false, underline = false, strike = false, obfuscated = false;

        void Flush()
        {
            if (buffer.Length == 0) return;
            result.Add(new McSegment(buffer.ToString(), color, bold, italic, underline, strike, obfuscated));
            buffer.Clear();
        }

        for (var i = 0; i < text!.Length; i++)
        {
            var c = text[i];

            // § 是格式引导符（原版 0xA7）
            if (c != '\u00A7')
            {
                buffer.Append(c);
                continue;
            }

            // 结尾孤零零一个 §：原版当普通字符吐出去
            if (i + 1 >= text.Length)
            {
                buffer.Append(c);
                break;
            }

            var code = text[i + 1];

            // 基岩版 RGB：§x§R§R§G§G§B§B（§x 之后必须紧跟 6 组 §+hex）
            if (char.ToLowerInvariant(code) == 'x' && TryReadBedrockRgb(text, i + 2, out var rgb, out var used))
            {
                Flush();
                color = rgb;
                bold = italic = underline = strike = obfuscated = false;
                i += 1 + used; // 跳过 §x 与 6 组
                continue;
            }

            // 部分 Java 插件：§#RRGGBB
            if (code == '#' && TryReadHashRgb(text, i + 2, out var hex, out var hexUsed))
            {
                Flush();
                color = hex;
                bold = italic = underline = strike = obfuscated = false;
                i += 1 + hexUsed;
                continue;
            }

            if (IsColor(code))
            {
                Flush();
                color = char.ToLowerInvariant(code).ToString();
                // 原版：换颜色会顺带清掉格式（§r 之外的隐式重置）
                bold = italic = underline = strike = obfuscated = false;
                i++;
                continue;
            }

            if (IsFormat(code))
            {
                // ⚠️ 必须先把缓冲里的文字按「改状态之前」的样式刷出去，
                // 再改状态——顺序反了会让前面的文字被套上后面的格式
                //（实测：§l§f粗白§r普通 里的「粗白」会被 §r 重置成无色无粗）
                Flush();
                switch (char.ToLowerInvariant(code))
                {
                    case 'k': obfuscated = true; break;
                    case 'l': bold = true; break;
                    case 'm': strike = true; break;
                    case 'n': underline = true; break;
                    case 'o': italic = true; break;
                    case 'r':
                        color = null;
                        bold = italic = underline = strike = obfuscated = false;
                        break;
                }
                i++;
                continue;
            }

            // 不认识的代码：§ 当普通字符（原版行为），后面的字符照常输出
            buffer.Append(c);
        }

        Flush();
        return result;
    }

    /// <summary>只要纯文本：把所有格式码按规则吃掉，非法代码保留 § 本身。</summary>
    public static string Strip(string? text)
    {
        if (string.IsNullOrEmpty(text) || text!.IndexOf('\u00A7') < 0) return text ?? "";
        var segments = Parse(text);
        return segments.Count == 0 ? "" : string.Concat(segments.Select(s => s.Text));
    }

    /// <summary>字符串里有没有真格式码（用来决定要不要走解析）。</summary>
    public static bool HasFormatting(string? text) => !string.IsNullOrEmpty(text) && text!.Contains('\u00A7');

    /// <summary>解 <c>§x§F§F§A§A§0§0</c> 这串。成功返回 <c>#FFAA00</c>。</summary>
    private static bool TryReadBedrockRgb(string text, int start, out string hex, out int used)
    {
        hex = "";
        used = 0;
        if (start + 12 > text.Length) return false;
        var sb = new StringBuilder("#");
        for (var pair = 0; pair < 6; pair++)
        {
            var at = start + pair * 2;
            if (text[at] != '\u00A7') return false;
            var ch = text[at + 1];
            if (!Uri.IsHexDigit(ch)) return false;
            sb.Append(ch);
        }
        hex = sb.ToString();
        used = 12;
        return true;
    }

    /// <summary>解 <c>§#FFAA00</c> 这串。成功返回 <c>#FFAA00</c>。</summary>
    private static bool TryReadHashRgb(string text, int start, out string hex, out int used)
    {
        hex = "";
        used = 0;
        if (start + 6 > text.Length) return false;
        for (var i = 0; i < 6; i++)
            if (!Uri.IsHexDigit(text[start + i])) return false;
        hex = "#" + text.Substring(start, 6);
        used = 6;
        return true;
    }
}
