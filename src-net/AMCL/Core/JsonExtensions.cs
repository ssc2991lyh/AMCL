using System.Globalization;
using System.Text.Json.Nodes;

namespace AMCL.Core;

/// <summary>
/// JsonNode 安全取值扩展：字段缺失 / 类型不符一律返回默认值，绝不抛异常。
/// （替代 Java 版 JsonUtil 的 asString/asLong/get 系列，底层换 System.Text.Json。）
/// </summary>
internal static class JsonExtensions
{
    /// <summary>取子节点的字符串值，如 node.Str("id")。JSON 数字/bool 也兼容（转字符串）。</summary>
    public static string? Str(this JsonNode? node, string key) =>
        StrOf(node is JsonObject o ? o[key] : null);

    /// <summary>取子节点的 long 值，缺失返回 def。</summary>
    public static long Long(this JsonNode? node, string key, long def = 0) =>
        node is JsonObject o && o[key] is JsonValue v && v.TryGetValue(out long l) ? l : def;

    /// <summary>取子节点的 bool 值，缺失返回 def。</summary>
    public static bool Bool(this JsonNode? node, string key, bool def = false) =>
        node is JsonObject o && o[key] is JsonValue v && v.TryGetValue(out bool b) ? b : def;

    /// <summary>按点分路径取字符串，如 detail.StrAt("downloads.client.url")。JSON 数字/bool 也兼容。</summary>
    public static string? StrAt(this JsonNode? node, string path)
    {
        var cur = node;
        foreach (var key in path.Split('.'))
        {
            if (cur is not JsonObject o) return null;
            cur = o[key];
        }
        return StrOf(cur);
    }

    /// <summary>按点分路径取 long。</summary>
    public static long LongAt(this JsonNode? node, string path, long def = 0)
    {
        var cur = node;
        foreach (var key in path.Split('.'))
        {
            if (cur is not JsonObject o) return def;
            cur = o[key];
        }
        return cur is JsonValue v && v.TryGetValue(out long l) ? l : def;
    }

    /// <summary>按点分路径取节点，如 detail.At("assetIndex")。</summary>
    public static JsonNode? At(this JsonNode? node, string path)
    {
        var cur = node;
        foreach (var key in path.Split('.'))
        {
            if (cur is not JsonObject o) return null;
            cur = o[key];
        }
        return cur;
    }

    /// <summary>取子节点数组，缺失返回空数组。</summary>
    public static JsonArray Arr(this JsonNode? node, string key) =>
        node is JsonObject o && o[key] is JsonArray a ? a : new JsonArray();

    /// <summary>
    /// JsonValue → 字符串：字符串原样；数字/bool 转字符串（Mojang JSON 字段类型不稳，
    /// 如 majorVersion 有时是数字有时是字符串）；其他 null。
    /// </summary>
    private static string? StrOf(JsonNode? node) =>
        node switch
        {
            JsonValue v when v.TryGetValue(out string? s) => s,
            JsonValue v when v.TryGetValue(out long l) => l.ToString(CultureInfo.InvariantCulture),
            JsonValue v when v.TryGetValue(out double d) => d.ToString(CultureInfo.InvariantCulture),
            JsonValue v when v.TryGetValue(out bool b) => b ? "true" : "false",
            _ => null,
        };
}
