namespace AMCL.Helpers;

/// <summary>
/// 一个可选图标（内置预设 或 Modrinth 在线结果，两者共用这个模型）。
/// </summary>
public sealed class IconPreset
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>落盘后的绝对路径（在线结果下载到临时文件，再走 InstanceIconStore 装进图标目录）。</summary>
    public string Path { get; init; } = "";
    /// <summary>缩略图（构造时在 UI 线程上创建）。</summary>
    public Microsoft.UI.Xaml.Media.ImageSource? Thumb { get; init; }
}

/// <summary>
/// 内置预设图标：随程序内嵌的一批 MC 方块风 PNG
/// （草方块 / 圆石 / 红石块 / 红石灯 / 金块 / 命令方块 / 鸡蛋 …）。
/// <para>素材内嵌在 <c>Assets/InstanceIcons/Presets/*.png</c>（见 <see cref="AssetImages"/>），
/// 首次使用时释放成真文件落到 <c>%APPDATA%\AMCL\icons\_presets\</c>——
/// 因为 <see cref="InstanceIconStore.Install"/> 只认磁盘路径，要 File.Copy 过去。
/// 释放是幂等的：目标已存在就直接跳过，改素材后删掉 _presets 目录即可重刷。</para>
/// </summary>
public static class IconPresets
{
    public static string Dir => System.IO.Path.Combine(InstanceIconStore.Dir, "_presets");

    /// <summary>预设清单（素材文件名不含后缀, 中文名）。顺序即 UI 显示顺序。</summary>
    public static readonly (string File, string Name)[] Catalog =
    {
        ("grass", "草方块"),
        ("grass_path", "草径"),
        ("cobblestone", "圆石"),
        ("redstone_block", "红石块"),
        ("redstone_lamp_on", "红石灯（亮）"),
        ("redstone_lamp_off", "红石灯（灭）"),
        ("gold_block", "金块"),
        ("command_block", "命令方块"),
        ("egg", "鸡蛋"),
    };

    /// <summary>把全部预设释放到磁盘（已存在的跳过），返回带缩略图的列表。必须在 UI 线程调。</summary>
    public static List<IconPreset> Load()
    {
        var list = new List<IconPreset>();
        try
        {
            System.IO.Directory.CreateDirectory(Dir);
        }
        catch (Exception ex)
        {
            DebugLog.Write(ex, "IconPresets.Load");
            return list;
        }

        foreach (var (file, name) in Catalog)
        {
            var path = System.IO.Path.Combine(Dir, file + ".png");
            try
            {
                if (!File.Exists(path))
                {
                    var bytes = AssetImages.Bytes($"InstanceIcons/Presets/{file}.png");
                    if (bytes is not { Length: > 0 })
                    {
                        DebugLog.Write($"预设图标素材缺失: {file}.png");
                        continue;
                    }
                    File.WriteAllBytes(path, bytes);
                }

                list.Add(new IconPreset
                {
                    Id = file,
                    Name = name,
                    Path = path,
                    Thumb = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(path)),
                });
            }
            catch (Exception ex)
            {
                DebugLog.Write(ex, $"IconPresets.{file}");
            }
        }
        return list;
    }
}
