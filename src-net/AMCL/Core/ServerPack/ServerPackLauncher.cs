namespace AMCL.Core.ServerPack;

/// <summary>
/// 判断某个实例的梦鱼整合包「归谁更新」。
/// <para>两种形态共存是刻意的（2026-12-14）：</para>
/// <list type="bullet">
/// <item>部署包导入的实例带 <c>-javaagent</c> → 还原交给玩家端程序，我们不插手</item>
/// <item>只接了绑定文件（或我们自己的更新跑过一次）→ 归 AMCL 自己管</item>
/// </list>
/// </summary>
public static class ServerPackLauncher
{
    public static bool HasBinding(GameInstance instance)
        => !string.IsNullOrWhiteSpace(instance.GameDir)
           && File.Exists(Path.Combine(instance.GameDir!, ".dreamingfish-bootstrap", "project-binding.json"));

    /// <summary>带 javaagent 的是阶段一那种「玩家端自己还原」的包。</summary>
    public static bool UsesPlayerAgent(GameInstance instance)
        => (instance.ExtraJvmArgs ?? "").Contains("bootstrap-agent.jar", StringComparison.OrdinalIgnoreCase)
           || (instance.ExtraJvmArgs ?? "").Contains("dreamingfish-bootstrap", StringComparison.OrdinalIgnoreCase);

    /// <summary>启动前由 AMCL 跑更新闸门吗。</summary>
    public static bool IsManagedByAmcl(GameInstance instance)
        => HasBinding(instance) && !UsesPlayerAgent(instance);
}
