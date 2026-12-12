---
AIGC:
    Label: "1"
    ContentProducer: 001191440300708461136T1XGW3
    ProduceID: 5567fbd2e853fc52dbb1e165e87cd3d4_efef0225cd1111f1898e525400248c00
    ReservedCode1: n+b1WDEDpUcHUgBUYuH5XKuTPZbLr4Xhqwn+X/NXRhjGZwwI1iGIJ4yDMd8021IYTnj4hQ+eG4MJMWjLVogRCdPpykGd9VbJyDGAOPE3NIlTvvtb5/UIBlP734JQZQffPNjoezj+DuG5xhV5aVtcE/KIqafPJ6yEGQvcrhwa4bTs8FwTf0m/NyiTKu0=
    ContentPropagator: 001191440300708461136T1XGW3
    PropagateID: 5567fbd2e853fc52dbb1e165e87cd3d4_efef0225cd1111f1898e525400248c00
    ReservedCode2: n+b1WDEDpUcHUgBUYuH5XKuTPZbLr4Xhqwn+X/NXRhjGZwwI1iGIJ4yDMd8021IYTnj4hQ+eG4MJMWjLVogRCdPpykGd9VbJyDGAOPE3NIlTvvtb5/UIBlP734JQZQffPNjoezj+DuG5xhV5aVtcE/KIqafPJ6yEGQvcrhwa4bTs8FwTf0m/NyiTKu0=
---

# AMCL（All Minecraft Launcher）

> **⚠️ 状态（2026-10-23）：Java 版已冻结，主线推倒重做转 .NET + WinUI 3。**
> 本目录 Java 源码保留作逻辑蓝本，不再维护；目标与方案见 `单exe化目标.txt`（v0.3）。

基于 Java 17 + JavaFX 21 的 Minecraft 启动器 v0.1（Maven 构建，暖黄主题 UI，已实现最小闭环）。

## 项目结构

```
AMCL/
├── pom.xml
├── src/main/java/com/amcl/launcher/
│   ├── LauncherApp.java        # JavaFX 入口
│   ├── core/
│   │   ├── AuthManager.java    # 账号鉴权（离线登录 / Mojang 正版占位）
│   │   ├── VersionManager.java # 版本管理（拉取清单 / 解析 JSON / 本地目录）
│   │   ├── DownloadManager.java# 下载管理（多线程 + 失败重试）
│   │   ├── MirrorManager.java  # 镜像管理（BMCLAPI 健康探测 / 自动回退官方）
│   │   └── GameLauncher.java   # 游戏进程管理（ProcessBuilder 拉起 JVM）
│   └── ui/
│       └── MainView.java       # 主界面（左导航 / 版本信息 / 状态卡片 / 启动按钮）
└── src/main/resources/
    ├── css/app.css             # 暖黄主题样式表
    └── view/main.fxml          # 主界面 FXML 布局（与 MainView 结构对应）
```

## 环境要求

- JDK 17+
- Maven 3.6+

## 运行方式

```bash
# 使用 javafx-maven-plugin 运行
mvn clean javafx:run

# 仅编译
mvn clean compile

# 打包（配合 jlink goal 生成镜像）
mvn clean package
```

游戏文件（auth.json / versions / libraries / assets / run.log）默认存放在运行目录下的 `.amcl` 文件夹，
可通过 JVM 参数 `-Damcl.home=<目录>` 指定其他位置。

## 已实现功能（v0.1）

- 离线登录：输入昵称生成稳定离线 UUID（`OfflinePlayer:` 前缀），持久化到 `.amcl/auth.json`，启动自动恢复
- 版本清单：从 BMCLAPI（失败自动回退 Mojang 官方）拉取版本列表并展示（release/snapshot/old_beta）
- 版本下载：多线程（8 线程）下载 client.jar / libraries（含 natives 解压）/ asset index / assets 对象，
  文件级 size 缓存校验（已存在且大小一致跳过），瞬时失败自动重试（3 次，退避 300/600ms），UI 实时进度
- 镜像策略（MirrorManager）：BMCLAPI 优先，但带健康探测——镜像半死时（如 302 跳转到不可达的
  FRP 隧道）自动熔断并直连 Mojang 官方源，单文件镜像失败也会立即回退官方重试，不会逐个文件干等超时；
  探测结果缓存 3 分钟。`VersionManager.mirror()` 纯改写方法已废弃，请勿直接使用
- 游戏启动：解析版本 JSON（新版 `arguments.game` / 旧版 `minecraftArguments`）替换令牌，
  组装 classpath + natives 目录 + JVM 参数（-Xmx2G -XX:+UseG1GC），ProcessBuilder 拉起游戏进程，
  输出重定向到 `.amcl/run.log`
- 暖黄主题 UI：离线登录 / 版本列表 / 下载进度 / 状态卡片 / 开始游戏按钮已全部接通真实逻辑

## 打包思路（jlink / jpackage）

1. **jlink 精简运行时**：使用 `javafx-maven-plugin` 的 `jlink` goal，仅包含
   `javafx.base` / `javafx.graphics` / `javafx.controls` 等必需模块，生成自定义精简 JRE 到 `target/image`。
2. **jpackage 打包**：在 jlink 镜像基础上用 `jpackage` 生成免安装程序（Windows 可产出 .msi / .exe）：

```bash
jpackage --input target/image --name AMCL --main-class com.amcl.launcher.LauncherApp \
         --main-jar AMCL-0.1.0-SNAPSHOT.jar --type msi --dest target/dist
```

3. 也可在 pom.xml 中引入 `jpackage-maven-plugin`（如 org.panteleyev:jpackage-maven-plugin）自动完成上述流程。

## 后续规划

- Mojang 正版登录（Yggdrasil 认证）
- 版本隔离与多版本并行下载队列
- 下载源手动切换（官方 / BMCLAPI / 自定义）
- 内存 / Java 参数可视化配置
*（内容由AI生成，仅供参考）*
*（内容由AI生成，仅供参考）*
