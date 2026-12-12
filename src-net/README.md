# AMCL（All Minecraft Launcher · .NET / WinUI 3 线）

> 2026-10-24 起项目推倒重做为 .NET + WinUI 3 路线（原 Java 17 + JavaFX 21 代码冻结在 `../src/`，
> core 五件套逻辑逐类移植到本工程 `Core/` 并做了增强）。目标：**单文件绿色 exe、零安装、Win10 1809+、离网可用、启动快、老机型友好**。

## 环境要求

- .NET 10 SDK（`dotnet --version` ≥ 10.0）
- Windows 10 1809 (17763) 及以上
- 本地 `dotnet run` 调试需开启 Windows 开发者模式（`ms-settings:developers`）；
  **调试完请关闭**。直接跑发布产物（publish）不需要开发者模式。

## 构建与发布

```bash
# 开发调试（需开发者模式）
dotnet run --project AMCL

# 单文件绿色发布（零安装，产出单 exe；csproj 已内置全部属性，直接 publish 即可）
dotnet publish AMCL -c Release
```

产物在 `AMCL/bin/Release/net10.0-windows10.0.26100.0/win-x64/publish/`。
当前为 **JIT + 单文件压缩线**（`PublishAot=false`，2026-10-24 实测 **90.8MB**，
启动验证：进程 Running、窗口 Title=[AMCL]、PrintWindow 截图确认主页渲染正常、WS ~135MB）。
`PublishAot=true` 可切 NativeAOT（预计 25-35MB、启动 ~0.5s），但**本机需先装
MSVC 链接器**（VS C++ 工作负载，见坑7），否则编译在链接阶段失败。
首次启动会解压到 `%TEMP%\.net\`（.NET single-file 固有行为，非 exe 同级；
需要固定位置可设 `DOTNET_BUNDLE_EXTRACT_BASE_DIR`）。

## 架构

```
AMCL/
├── Core/                      # 纯逻辑层，零 UI 依赖，可单测
│   ├── Net.cs                 #   共享 HttpClient（连接复用/UA/解压）
│   ├── JsonExtensions.cs      #   JsonNode 安全取值（缺失/类型不符不抛）
│   ├── AuthModels.cs          #   Account 模型 + LoginType 枚举（离线/微软/Yggdrasil）
│   ├── AuthManager.cs         #   多账号管理（accounts.json，旧 auth.json 自动迁移）
│   ├── Auth/
│   │   ├── YggdrasilAuth.cs   #   Yggdrasil 客户端（LittleSkin，authenticate/refresh/validate/signout + ALI）
│   │   └── MicrosoftAuth.cs   #   微软正版占位桩（设备码流，Azure 注册完成后接入）
│   ├── VersionManager.java→.cs #  版本清单/详情，本地缓存优先
│   ├── DownloadManager.cs     #   8 线程下载（client/libraries/natives/assets）
│   ├── MirrorManager.cs       #   BMCLAPI 健康探测 + 熔断 + 自动回退官方
│   ├── JavaDetector.cs        #   按 javaVersion.majorVersion 选 java.exe（新增）
│   ├── GameLauncher.cs        #   JVM 参数组装 + 进程拉起 + 日志泵（传真 accessToken）
│   ├── LaunchHelper.cs        #   启动公共流程（主页/实例页共用）
│   ├── InstanceStore.cs       #   实例列表持久化（Java/Bedrock 两类）
│   ├── SettingsStore.cs       #   设置持久化（背景图/选中实例/最小化/Yggdrasil 地址）
│   └── CoreServices.cs        #   服务组装（数据目录 %APPDATA%\AMCL）
├── Helpers/                   # 主工程层（可用 WinRT）
│   ├── SkinHeadRenderer.cs    #   皮肤 8×8 头+帽子层合成，最近邻放大
│   ├── SkinStore.cs           #   皮肤下载缓存 + 头像位图源
│   └── BackgroundStore.cs     #   背景图复制到 backgrounds/ 管理
├── ViewModels/                # CommunityToolkit.Mvvm
├── Views/                     # HomePage（主页）/ InstancesPage / SettingsPage / LoginDialog
├── MainWindow.xaml            # NavigationView 骨架（主页默认落地）
└── AMCL.csproj               # 六属性单文件发布配置（勿拆）
```

## 功能形态（2026-10-24 晚）

- **主页**：全屏背景图（默认渐变，右键空白处更换/恢复，支持 png/jpg/webp/bmp）+
  左下玩家卡（真皮肤头像/首字母头像 + 登录方式徽标，点击出账号 flyout：切换/退出/添加）+
  右下启动栏（选中实例 + 启动 + 「>」进实例管理，启动后按设置最小化）
- **三种登录方式**：离线（即时可用）/ Littleskin 外置登录（Yggdrasil 全流程，
  API 地址可自定义、支持 ALI 域名补全、多角色选择）/ 微软正版（占位，
  `Core/Auth/MicrosoftAuth.cs` 留好设备码流接口，Azure 应用注册完成后填入 client id 即通）
- **真皮肤头像**：Yggdrasil 角色档案 textures 解析出皮肤 URL → 下载缓存 →
  8×8 头部 + 帽子层合成 → 圆形显示；离线账号退首字母彩色头像
- **联机就绪**：外置登录账号启动时传真真实 accessToken（`authlib-injector`
  服务端校验必需），离线账号维持 "0"

## 关键设计决策

| 决策 | 理由 |
|---|---|
| JRE 不内置，玩家自装 + 检测引导 | 内嵌 8/17/21 三套 +70MB，违背体积目标；引导页顺带治了"没 Java 莫名崩溃" |
| 镜像探测跟随重定向 | BMCLAPI 2026-10-21 猝死根因：302 跳 Sakura FRP 隧道，域名活着但取不到文件；不跟随重定向探测不到真实故障点 |
| 拉取/下载 3 次重试 | 实测首次请求常撞代理冷启动 502，重试第二次即通 |
| 数据目录 `%APPDATA%\AMCL` | 不随 exe 位置变动；single-file 解压在临时目录，不能拿 AppContext.BaseDirectory 存数据 |
| `WinUISDKReferences=false` + 固定版本号 | 浮动版本 `Version="*"` 会让 restore 反复查版本列表，弱网下卡死 |

## 已知坑（踩过，别再踩）

1. **csproj 单文件属性缺一即启动崩**（0xc000027b）：`WindowsAppSDKSelfContained` / `SelfContained` / `PublishSingleFile` / `RuntimeIdentifier` / `EnableMsixTooling=**true**` / `WindowsPackageType=None`。⚠️ WinAppSDK 2.x 与早期 1.x 调研结论相反：SingleFile 必须 `EnableMsixTooling=true`（.pri 资源生成走 MSIX 工具链），置 false 直接构建失败
2. **`Assembly.Location` 在 single-file 下是空串**——路径代码一律用 `AppContext.BaseDirectory`
3. unpackaged 无 package identity：Store 自动更新/后台任务没了；文件关联要走 Win32 注册表
4. NuGet 包目录（`~/.nuget/packages`）在沙箱环境下偶发提取 Access denied，固定版本号 + 清理残缺缓存目录可解
5. **WB 沙箱拦截 `M:\Users\...\.nuget\packages` 写入**（NuGet 报 Access denied 的真身）——本机 `nuget.config` 把 globalPackagesFolder 固定到 `D:\Users\Seve Epoch\Desktop\Agent_Desktop\.nuget-packages`；该文件含本机绝对路径，已被 .gitignore 挡下，克隆仓库后需本地重建
6. **NativeAOT 三坑**：① `PublishTrimmed` 不能显式置 false（AOT 隐含裁剪，置 false 直接 error），要么删掉该属性要么只在非 AOT 分支设；② ILCompiler 不要显式 `PackageReference`（`PublishAot=true` 时 SDK 自动拉匹配版本，显式引用会版本冲突）；③ JSON 序列化必须源生成（`AppJsonContext`），反射版 `JsonSerializer.Serialize` 在 AOT 下丢元数据
7. **AOT 下 `PublishReadyToRun` 冗余**（自带全量预编译），组合使用会告警，统一置 false
8. **LittleSkin/Blessing Skin 新版（2026-10 实测）认证响应极简**：`authenticate` 的 availableProfiles **不带** `properties.textures`，`refresh` 返回的 selectedProfile 也不带——**皮肤 URL 只能从公开端点拿**：`GET {root}/sessionserver/session/minecraft/profile/{uuid}`（Yggdrasil 标准端点，无需登录态，404=角色未公开）。老代码从登录响应解析 skinUrl 会永远 null（头像只剩首字母）
9. **LittleSkin refresh 强制带 selectedProfile**：不带直接 400「访问令牌未绑定角色」；且 authenticate 下发的令牌**本身未绑定角色**——登录流程选完角色必须立刻「带角色 refresh」换绑，否则①续期即挂 ②进 online-mode + authlib-injector 服务器 join 被拒。RefreshAsync 内部只回传 id/name（profile 自带的 properties 序列化进请求体，部分服 400）
10. **XAML Border 只能有一个子元素**（头像图+首字母字得套 Grid 用 Visibility 切换）；x:Bind 的 bool→Visibility 是原生隐式转换，无需转换器
11. **ContentDialog 的 PrimaryButton 点了就关**——登录类对话框要在 `PrimaryButtonClick` 里 `args.GetDeferral()` 等异步命令跑完，失败 `args.Cancel = true` 拦住关闭
12. **bash 起 GUI 进程随工具调用被杀**——长驻验证用 Bash `run_in_background`；截图验证用 PrintWindow（`src-net/shot.ps1`，不抢焦点）；**publish 前先杀占用 exe 的进程**，否则 GenerateBundle 报 MSB4018（Stop-Process 稳，bash 的 `taskkill //F` 会被 MSYS 转义坑）
8. **XAML 里 `Border` 只能有一个子元素**——头像那种「图 + 兜底文字」要套一层 `Grid`
9. **XAML 枚举赋值不能带类型前缀**：`DefaultButton="Close"`，写 `ContentDialogButton.Close` 直接 WMC0055
10. **`SoftwareBitmap.CreateCopyFromBuffer` 投影重载签名不稳**（5 参/7 参对不上）——皮肤头像改用 `BitmapEncoder`（PNG）编解码往返生成 `SoftwareBitmap`，稳
11. `byte[].AsBuffer()` 要 `using System.Runtime.InteropServices.WindowsRuntime`；`SoftwareBitmapSource`/`BitmapImage` 在 `Microsoft.UI.Xaml.Media.Imaging`，`ImageSource`/`SolidColorBrush` 在 `Microsoft.UI.Xaml.Media`
12. 后台起 GUI 验证：bash `&` 起的进程随工具调用结束被杀，要用 Bash 工具 `run_in_background`；截图验证用 `PrintWindow`（被遮挡也能抓，不抢焦点），脚本见 `src-net/shot.ps1`

## 红线（延续 PCL 调研结论）

- 不内置任何下载入口（版本文件下载是 Mojang 官方源直取，属启动器必备能力）
- 未正版购买的用户请支持 Mojang——关于页常驻正版劝导文案
