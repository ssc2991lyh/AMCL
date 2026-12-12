package com.amcl.launcher.core;

import java.io.IOException;
import java.net.HttpURLConnection;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;

/**
 * 版本清单拉取 / 版本 JSON 解析 / 本地版本目录。
 * 下载源调度由 {@link MirrorManager} 负责：BMCLAPI 健康时优先，探测/请求失败自动回退 Mojang 官方。
 */
public class VersionManager {

    public static class VersionEntry {
        public final String id;
        public final String type;
        public final String url;

        public VersionEntry(String id, String type, String url) {
            this.id = id;
            this.type = type;
            this.url = url;
        }

        @Override
        public String toString() {
            return id + "  [" + type + "]";
        }
    }

    private static final String MANIFEST_MOJANG = "https://launchermeta.mojang.com/mc/game/version_manifest.json";

    private final Path baseDir;

    public VersionManager(Path baseDir) {
        this.baseDir = baseDir;
    }

    /** 拉取版本清单，返回 manifest 中的版本列表。 */
    public List<VersionEntry> fetchVersionManifest() throws IOException {
        // 只传官方地址，镜像优先/探测/回退由 MirrorManager 内部完成
        String json = fetchAuto(MANIFEST_MOJANG);
        if (json == null || json.isBlank()) {
            throw new IOException("版本清单拉取失败（BMCLAPI 与 Mojang 均不可用）");
        }
        Object root = JsonUtil.parse(json);
        List<Object> versions = JsonUtil.asList(JsonUtil.get(root, "versions"));
        List<VersionEntry> result = new ArrayList<>();
        for (Object o : versions) {
            Map<String, Object> v = JsonUtil.asObject(o);
            result.add(new VersionEntry(
                    JsonUtil.asString(v.get("id"), ""),
                    JsonUtil.asString(v.get("type"), "release"),
                    JsonUtil.asString(v.get("url"), "")));
        }
        return result;
    }

    /** 拉取并缓存版本 JSON 到 versions/&lt;id&gt;/&lt;id&gt;.json。 */
    public Map<String, Object> fetchVersionDetail(String id) throws IOException {
        List<VersionEntry> manifest = fetchVersionManifest();
        VersionEntry target = null;
        for (VersionEntry e : manifest) {
            if (e.id.equals(id)) {
                target = e;
                break;
            }
        }
        if (target == null || target.url == null || target.url.isBlank()) {
            throw new IOException("清单中未找到版本: " + id);
        }
        String detail = fetchAuto(target.url);
        if (detail == null || detail.isBlank()) throw new IOException("版本详情拉取失败: " + id);
        Map<String, Object> map = JsonUtil.asObject(JsonUtil.parse(detail));
        Path dir = versionDir(id);
        Files.createDirectories(dir);
        Files.writeString(dir.resolve(id + ".json"), detail, StandardCharsets.UTF_8);
        return map;
    }

    /** 返回本地版本 JSON（未缓存返回 null）。 */
    public Map<String, Object> loadLocalVersionDetail(String id) throws IOException {
        Path json = versionDir(id).resolve(id + ".json");
        if (!Files.isReadable(json)) return null;
        return JsonUtil.asObject(JsonUtil.parse(Files.readString(json, StandardCharsets.UTF_8)));
    }

    public Path versionDir(String id) {
        return baseDir.resolve("versions").resolve(id);
    }

    public Path clientJar(String id) {
        return versionDir(id).resolve(id + ".jar");
    }

    public Path assetsDir() {
        return baseDir.resolve("assets");
    }

    public Path librariesDir() {
        return baseDir.resolve("libraries");
    }

    /**
     * @deprecated 纯改写不带回退，镜像死亡时会把所有请求带进死路。
     *             请改用 {@link MirrorManager#pick(String)}；保留仅为兼容旧调用。
     */
    @Deprecated
    public static String mirror(String url) {
        return MirrorManager.toMirror(url);
    }

    /**
     * 经镜像管理器拉取字符串：镜像健康走镜像；镜像请求失败立即熔断并回退官方原地址重试。
     */
    private static String fetchAuto(String url) throws IOException {
        String primary = MirrorManager.pick(url);
        try {
            return fetchString(primary);
        } catch (IOException e) {
            if (!primary.equals(url)) {
                MirrorManager.markDead();
                return fetchString(url);
            }
            throw e;
        }
    }

    /**
     * 带重试的字符串拉取：应对瞬时网络故障（冷启动连接失败、代理 502、连接重置等）。
     * 最多 3 次尝试，退避 300ms / 600ms。
     */
    private static String fetchString(String url) throws IOException {
        IOException last = null;
        for (int attempt = 0; attempt < 3; attempt++) {
            try {
                return fetchStringOnce(url);
            } catch (IOException e) {
                last = e;
                if (attempt < 2) {
                    try {
                        Thread.sleep(300L * (attempt + 1));
                    } catch (InterruptedException ie) {
                        Thread.currentThread().interrupt();
                        break;
                    }
                }
            }
        }
        throw last;
    }

    private static String fetchStringOnce(String url) throws IOException {
        HttpURLConnection conn = null;
        try {
            conn = (HttpURLConnection) URI.create(url).toURL().openConnection();
            conn.setConnectTimeout(10000);
            conn.setReadTimeout(15000);
            conn.setRequestProperty("User-Agent", "AMCL/0.1.0");
            conn.setInstanceFollowRedirects(true);
            int code = conn.getResponseCode();
            if (code != 200) throw new IOException("HTTP " + code + " for " + url);
            return new String(conn.getInputStream().readAllBytes(), StandardCharsets.UTF_8);
        } finally {
            if (conn != null) conn.disconnect();
        }
    }
}
