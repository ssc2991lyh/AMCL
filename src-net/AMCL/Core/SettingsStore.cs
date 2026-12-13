using System.Text.Json;
using System.Text.Json.Serialization;

namespace AMCL.Core;

/// <summary>应用设置（&lt;baseDir&gt;/settings.json）。</summary>
public sealed class AppSettings
{
    /// <summary>手动指定的 java.exe 全路径（空 = 自动检测）。</summary>
    public string ManualJavaPath { get; set; } = "";

    /// <summary>新建实例默认内存上限（MB）。</summary>
    public int DefaultMemoryMb { get; set; } = 2048;

    /// <summary>内存分配模式：auto = 按系统内存自动（哥哥 2026-13 引用 PCL 的思路），manual = 用 DefaultMemoryMb。</summary>
    public bool MemoryAuto { get; set; } = true;

    /// <summary>下载源：auto = BMCLAPI 健康走镜像失败回官方（默认）；mirror = 只走镜像；official = 只走官方。</summary>
    public string DownloadSource { get; set; } = "auto";

    /// <summary>主页背景图路径（%APPDATA%\AMCL\backgrounds\ 内的副本；空 = 默认渐变）。</summary>
    public string BackgroundImagePath { get; set; } = "";

    /// <summary>主页启动栏选中的实例 Id（空 = 自动选最近玩过的）。</summary>
    public string SelectedInstanceId { get; set; } = "";

    /// <summary>启动游戏后自动最小化主窗口。</summary>
    public bool MinimizeOnLaunch { get; set; } = true;

    /// <summary>启动后自动进入的服务器（ip[:port]，空 = 不进；1.19.4+ 走 QuickPlay，旧版走 --server/--port）。</summary>
    public string ServerAddress { get; set; } = "";

    /// <summary>自定义 JVM 参数（空格分隔，追加在主类前；空 = 用内置调优组）。</summary>
    public string CustomJvmArgs { get; set; } = "";

    /// <summary>
    /// CurseForge 官方 API Key（空 = 不用 CurseForge 通路）。
    /// <para>CurseForge 不允许把 key 随客户端分发，所以只能让用户自己去
    /// <c>console.curseforge.com</c> 免费申请一个填这里。Modrinth 不需要 key，永远是主力。</para>
    /// </summary>
    public string CurseForgeApiKey { get; set; } = "";

    /// <summary>
    /// 用户从列表里「删掉」的自动导入版本（版本目录仍在，但不该再被自动补回来）。
    /// 没有这份黑名单的话，删掉一个导入实例、下次刷新又原地满血复活。
    /// </summary>
    public List<string> IgnoredVersions { get; set; } = new();

    // ⚠️ 不要再加「Yggdrasil API 根」这类全局设置：
    // LittleSkin 的 API 根是固定的（https://littleskin.cn/api/yggdrasil），
    // 别的皮肤站属于「一次登录一个站点」，站点由登录对话框按账号选择并存进 account.YggdrasilRoot，
    // 全局覆盖只会让人以为能改 LittleSkin 地址（2026-10-24 哥哥指出后已删除）。
}

public static class SettingsStore
{
    public static AppSettings Load(string baseDir)
    {
        var file = Path.Combine(baseDir, "settings.json");
        try
        {
            if (!File.Exists(file)) return new AppSettings();
            // 源生成 JSON（AOT 兼容），勿改回反射版 JsonSerializer
            return JsonSerializer.Deserialize(File.ReadAllText(file), AppJsonContext.Default.AppSettings) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static void Save(string baseDir, AppSettings settings)
    {
        var file = Path.Combine(baseDir, "settings.json");
        Directory.CreateDirectory(baseDir);
        File.WriteAllText(file, JsonSerializer.Serialize(settings, AppJsonContext.Default.AppSettings));
    }
}
