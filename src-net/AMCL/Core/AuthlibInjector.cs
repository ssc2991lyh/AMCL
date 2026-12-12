namespace AMCL.Core;

/// <summary>
/// authlib-injector 释放器：把内嵌 jar 写到 &lt;baseDir&gt;\authlib-injector.jar 供 -javaagent 使用。
/// 外置登录（Yggdrasil）账号进游戏后，皮肤/披风获取与完整会话由该 agent 重定向到皮肤站
/// （没有它：进服不受影响——令牌已传真；但游戏内看别人/自己都是默认皮肤）。
/// jar 版本 1.2.8（2026-07 发布，Apache-2.0），随启动器升级；旧版 1.2.x 兼容故不强制覆盖。
/// </summary>
public static class AuthlibInjector
{
    /// <summary>释放（已存在则复用）并返回 jar 全路径；失败返回 null（调用方跳过 javaagent）。</summary>
    public static string? Ensure(string baseDir)
    {
        try
        {
            var dest = Path.Combine(baseDir, "authlib-injector.jar");
            // 已存在且非空即复用：避免启动器多开/游戏在跑时覆盖占用
            if (File.Exists(dest) && new FileInfo(dest).Length > 0) return dest;
            using var s = System.Reflection.Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("AMCL.Assets.authlib-injector.jar");
            if (s == null) return null;
            Directory.CreateDirectory(baseDir);
            var tmp = dest + ".tmp";
            using (var fs = File.Create(tmp)) s.CopyTo(fs);
            File.Move(tmp, dest, overwrite: true);
            return dest;
        }
        catch
        {
            return null;
        }
    }
}
