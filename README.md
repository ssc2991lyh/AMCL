# AMCL · All Minecraft Launcher

> 为 Windows 打造的轻量 Minecraft 启动器：**单文件绿色 exe、零安装、离网可用**，对老机器友好。

当前主线是 **.NET 10 + WinUI 3**（Windows App SDK 2.x），编译产物就是一个 `AMCL.exe`：不用装运行时、不用 MSIX 打包，双击即用。

<img src="verify_home.png" width="720" alt="主页" />

## 特性

**账号**

- 离线登录：按昵称生成稳定 UUID，换机器也不会丢存档归属
- 外置登录（Yggdrasil / LittleSkin 等）：自动注入 `authlib-injector`，游戏内皮肤与完整会话都正常
- 微软正版：设备码流程已搭好骨架，Azure 应用注册完成后接入（见「已知限制」）

**实例**

- 一键接管现成的 `.minecraft`：扫描 `versions/`，自动导入 PCL 等启动器装好的版本，能识别「版本隔离」并把 mods / saves 指到正确目录
- 每个实例可单独设置内存、额外 JVM 参数、窗口尺寸、指定 Java
- 实例图标：内置方块风预设（红石块、红石灯、草方块……）、从 Modrinth 拉整合包图标、或直接选本地图片

**下载**

- 原版全版本（走 BMCLAPI 镜像，国内一般满速），带正式版 / 快照筛选
- 模组加载器：Forge、NeoForge、Fabric、Quilt、OptiFine、Cleanroom，可一键建实例，也可只导出安装器 jar 带去别处用
- Modrinth 搜索：模组 / 整合包 / 资源包 / 光影 / 数据包，能直接下载到指定实例的对应目录

**启动链路**

- 进度可视化：检查账号 → 获取正版令牌 → 补全文件 → 等待游戏窗口出现
- 补文件是**本地优先的增量体检**：已存在且大小匹配的文件直接跳过，缺什么补什么
- classpath 按 Maven 坐标去重（同坐标保留高版本），不会因为 `asm` 这类库重复把 Fabric 直接憋死
- natives 自动解压到 `versions/<id>/natives`；命令行超过 Windows 32K 上限自动改走 Java 9+ 的 `@argfile`
- **失败可诊断**：进程在窗口出现前退出会直接报退出码 + 日志末尾，而不是假装「启动成功」

**Java**

- 自动扫描常见安装目录，也可手动指定
- 按版本 JSON 要求的 Java 大版本挑 JDK（8 / 17 / 21 / 25 并存也不会挑错）

## 截图

| 账号 | 实例 |
|---|---|
| <img src="page_accounts.png" width="380" /> | <img src="page_instances.png" width="380" /> |

<img src="page_java.png" width="720" alt="Java 管理" />

## 运行

1. 下载 `AMCL.exe`（单文件，约 96 MB）
2. 放到任意目录双击运行，不需要安装
3. 先在「账户管理」登录（离线昵称也行），再在「实例管理」选择游戏目录或导入现成版本

系统要求：Windows 10 1809 及以上 / Windows 11，x64。首次启动会自我解压到 `%TEMP%\.net\`，这是 .NET 单文件应用的固有行为。

## 从源码构建

需要 .NET 10 SDK：

```powershell
dotnet publish src-net/AMCL/AMCL.csproj -c Release -r win-x64 -o publish
```

产物为 `publish/AMCL.exe`（self-contained + single-file + 压缩，csproj 里已配好全部属性，不需要额外参数）。

Core 层有纯逻辑冒烟测试，不依赖 UI 和网络：

```powershell
dotnet run --project src-net/tests/AMCL.Core.Smoke
```

## 目录结构

```
src-net/              .NET 10 + WinUI 3 主线（当前维护）
  AMCL/               应用工程：Core / Helpers / ViewModels / Views
  tests/              Core 冒烟测试
src/                  Java 17 + JavaFX 早期原型（已冻结，仅作逻辑蓝本）
pom.xml               上述 Java 原型的 Maven 配置
```

## 数据目录

| 位置 | 内容 |
|---|---|
| `%APPDATA%\AMCL` | 账号、设置、Java 列表、实例图标、皮肤缓存、日志（固定，不随游戏目录变） |
| 游戏目录（可选） | `versions` / `libraries` / `assets` / `instances.json`，可在「实例管理」里切换 |

游戏目录记录在 `%APPDATA%\AMCL\root.txt`。启动器日志在 `%APPDATA%\AMCL\logs\amcl.log`，游戏自身的 stdout/stderr 在游戏目录下的 `run.log`。

## 已知限制

- 微软正版登录尚未接入（需要 Azure 应用注册），目前用离线或外置登录
- 仅支持 Windows
- NativeAOT 未开启（需要 MSVC 链接器），当前为 JIT + 单文件压缩，体积约 96 MB

## 许可证

[AGPL-3.0](LICENSE)

内嵌的 `authlib-injector.jar` 来自 [yushijinhun/authlib-injector](https://github.com/yushijinhun/authlib-injector)，遵循其 Apache-2.0 许可证。
