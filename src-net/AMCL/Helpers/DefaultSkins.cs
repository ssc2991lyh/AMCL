namespace AMCL.Helpers;

/// <summary>
/// 离线账号默认头像皮肤（Steve / Alex）。
/// 选择规则照搬 PCL（ModMinecraft.vb McSkinSex）：UUID 第 7/15/23/31 位十六进制异或，
/// 奇 → Alex（细臂），偶 → Steve。皮肤 PNG 内嵌程序集（Assets/Skins/，合计约 4.5KB）。
/// </summary>
public static class DefaultSkins
{
    /// <summary>按 UUID 选默认皮肤模型（"Steve" / "Alex"）。</summary>
    public static string ModelFor(string? uuid)
    {
        var id = (uuid ?? "").Replace("-", "");
        if (id.Length != 32) return "Steve";
        var v = Hex(id[7]) ^ Hex(id[15]) ^ Hex(id[23]) ^ Hex(id[31]);
        return v % 2 != 0 ? "Alex" : "Steve";
    }

    private static int Hex(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => 0,
    };

    /// <summary>取默认皮肤 PNG 字节；资源缺失返回 null。</summary>
    public static byte[]? SkinBytes(string? uuid)
    {
        var name = "AMCL.Assets.Skins." + ModelFor(uuid) + ".png";
        using var s = System.Reflection.Assembly.GetExecutingAssembly()
            .GetManifestResourceStream(name);
        if (s == null) return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}
