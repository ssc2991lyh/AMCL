package com.amcl.launcher.core;

import java.io.File;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.stream.Stream;

/**
 * 组装 JVM 参数并用 ProcessBuilder 启动 Minecraft。
 */
public class GameLauncher {

    public static class LaunchResult {
        public final Process process;
        public final Path logFile;
        public final List<String> command;

        public LaunchResult(Process process, Path logFile, List<String> command) {
            this.process = process;
            this.logFile = logFile;
            this.command = command;
        }
    }

    private final Path baseDir;
    private final AuthManager authManager;

    public GameLauncher(Path baseDir, AuthManager authManager) {
        this.baseDir = baseDir;
        this.authManager = authManager;
    }

    /** 启动游戏。要求版本已下载（client.jar 与 libraries 存在）。 */
    public LaunchResult launch(String versionId, Map<String, Object> detail, String gameName) throws IOException {
        AuthManager.Account account = authManager.getCurrent();
        if (account == null) throw new IOException("请先登录（输入离线昵称）");

        Path vDir = baseDir.resolve("versions").resolve(versionId);
        Path clientJar = vDir.resolve(versionId + ".jar");
        if (!Files.isReadable(clientJar)) throw new IOException("版本尚未下载: " + versionId);

        // 1. classpath：client.jar + libraries 下全部 jar
        List<Path> classpath = new ArrayList<>();
        classpath.add(clientJar);
        Path libDir = baseDir.resolve("libraries");
        if (Files.isDirectory(libDir)) {
            try (Stream<Path> s = Files.walk(libDir)) {
                s.filter(p -> p.toString().endsWith(".jar")).forEach(classpath::add);
            }
        }
        String cp = String.join(File.pathSeparator,
                classpath.stream().map(p -> p.toAbsolutePath().toString()).toList());

        // 2. natives 目录
        Path nativesDir = vDir.resolve("natives");
        Files.createDirectories(nativesDir);

        // 3. 游戏与资源目录
        Path gameDir = baseDir.resolve("games").resolve(gameName != null && !gameName.isBlank() ? gameName : versionId);
        Files.createDirectories(gameDir);
        Path assetsRoot = baseDir.resolve("assets");
        Files.createDirectories(assetsRoot);

        // 4. 参数组装
        List<String> gameArgs = buildGameArgs(detail, versionId, account, gameDir, assetsRoot);
        String mainClass = JsonUtil.asString(JsonUtil.get(detail, "mainClass"), "net.minecraft.client.main.Main");

        List<String> command = new ArrayList<>();
        command.add(javaExecutable());
        command.add("-cp");
        command.add(cp);
        command.add("-Djava.library.path=" + nativesDir.toAbsolutePath());
        command.add("-Xmx2G");
        command.add("-XX:+UseG1GC");
        command.add(mainClass);
        command.addAll(gameArgs);

        Path logFile = baseDir.resolve("run.log");
        ProcessBuilder pb = new ProcessBuilder(command);
        pb.redirectErrorStream(true);
        pb.redirectOutput(ProcessBuilder.Redirect.appendTo(logFile.toFile()));
        pb.directory(gameDir.toFile());
        Process process = pb.start();
        return new LaunchResult(process, logFile, command);
    }

    private List<String> buildGameArgs(Map<String, Object> detail, String versionId,
                                       AuthManager.Account account, Path gameDir, Path assetsRoot) {
        String assetsIndex = JsonUtil.asString(JsonUtil.get(detail, "assetIndex.id"), "legacy");
        String versionType = JsonUtil.asString(detail.get("type"), "release");

        Map<String, String> tokens = new LinkedHashMap<>();
        tokens.put("auth_player_name", account.name);
        tokens.put("auth_uuid", account.uuid.replace("-", ""));
        tokens.put("auth_access_token", "0");
        tokens.put("auth_session", "token:0:" + account.uuid.replace("-", ""));
        tokens.put("user_type", account.offline ? "legacy" : "mojang");
        tokens.put("version_name", versionId);
        tokens.put("version_type", versionType);
        tokens.put("game_directory", gameDir.toAbsolutePath().toString());
        tokens.put("assets_root", assetsRoot.toAbsolutePath().toString());
        tokens.put("assets_index_name", assetsIndex);
        tokens.put("resolution_width", "854");
        tokens.put("resolution_height", "480");
        tokens.put("natives_directory",
                baseDir.resolve("versions").resolve(versionId).resolve("natives").toAbsolutePath().toString());
        tokens.put("launcher_name", "AMCL");
        tokens.put("launcher_version", "0.1.0");
        tokens.put("classpath", "");
        tokens.put("user_properties", "{}");

        List<String> args = new ArrayList<>();
        Object arguments = detail.get("arguments");
        if (arguments instanceof Map) {
            List<Object> game = JsonUtil.asList(((Map<?, ?>) arguments).get("game"));
            for (Object o : game) {
                if (o instanceof String) {
                    args.add(replaceTokens((String) o, tokens));
                }
                // arguments.game 中 {rule,value} 结构的条件参数暂不处理（v0.1）
            }
        } else {
            String mcArgs = JsonUtil.asString(detail.get("minecraftArguments"), "");
            if (!mcArgs.isBlank()) {
                for (String token : mcArgs.split(" ")) {
                    if (!token.isBlank()) args.add(replaceTokens(token, tokens));
                }
            }
        }
        return args;
    }

    private static String replaceTokens(String s, Map<String, String> tokens) {
        String out = s;
        for (Map.Entry<String, String> e : tokens.entrySet()) {
            out = out.replace("${" + e.getKey() + "}", e.getValue());
        }
        return out;
    }

    private static String javaExecutable() {
        String home = System.getProperty("java.home", "");
        String exe = home + File.separator + "bin" + File.separator + "java" + (isWindows() ? ".exe" : "");
        return new File(exe).exists() ? exe : "java";
    }

    private static boolean isWindows() {
        return System.getProperty("os.name", "").toLowerCase().contains("win");
    }
}
