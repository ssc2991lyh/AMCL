package com.amcl.launcher.core;

import java.net.HttpURLConnection;
import java.net.URI;

/**
 * 下载镜像管理：BMCLAPI 优先，带健康探测与自动回退官方源。
 *
 * <p>背景（2026-10-21）：BMCLAPI 的文件请求会 302 跳转到 Sakura FRP 隧道
 * （bmclapiXX.sakura.sld.tw），隧道不可达时表现为连接重置/超时——域名活着但取不到文件。
 * 旧实现盲目把官方 URL 改写为镜像 URL，一旦镜像半死，版本详情与全部下载都会失败。
 *
 * <p>现在的策略：
 * <ul>
 *   <li>{@link #pick(String)} 每次请求前选择镜像或官方：镜像健康（探测缓存有效）走镜像，否则直连官方；</li>
 *   <li>首次使用触发一次健康探测（跟随重定向，直接验证隧道可达性，最长约 8 秒），结果缓存 3 分钟；</li>
 *   <li>单个文件经镜像失败时 {@link #markDead()} 立即熔断，后续文件全部直连官方，不会逐个等镜像超时。</li>
 * </ul>
 */
public final class MirrorManager {

    private static final String MIRROR_ROOT = "https://bmclapi2.bangbang93.com";

    /** 探测目标：BMCLAPI 版本清单。跟随重定向才能覆盖真实故障点（重定向目标 Sakura 隧道）。 */
    private static final String PROBE_URL = MIRROR_ROOT + "/mc/game/version_manifest.json";

    /** 探测结果缓存时长，避免半死镜像被反复探测拖慢下载。 */
    private static final long PROBE_TTL_MS = 3 * 60 * 1000;

    private static final Object LOCK = new Object();
    private static volatile boolean alive = false;
    private static volatile long lastProbeAt = 0;

    private MirrorManager() {
    }

    /** 纯 URL 改写：官方地址 -> BMCLAPI 镜像地址（非官方地址原样返回）。 */
    public static String toMirror(String url) {
        if (url == null) return null;
        return url
                .replace("https://launchermeta.mojang.com/", MIRROR_ROOT + "/")
                .replace("https://piston-meta.mojang.com/", MIRROR_ROOT + "/")
                .replace("https://piston-data.mojang.com/", MIRROR_ROOT + "/")
                .replace("https://launcher.mojang.com/", MIRROR_ROOT + "/")
                .replace("https://libraries.minecraft.net/", MIRROR_ROOT + "/maven/")
                .replace("https://resources.download.minecraft.net/", MIRROR_ROOT + "/assets/")
                .replace("https://s3.amazonaws.com/Minecraft.Download/", MIRROR_ROOT + "/");
    }

    /**
     * 选择实际请求地址。
     *
     * @param officialUrl 官方原始地址（Mojang / libraries.minecraft.net 等）
     * @return 镜像健康则返回镜像地址，否则返回官方原地址；非官方地址原样返回
     */
    public static String pick(String officialUrl) {
        if (officialUrl == null) return null;
        String mirror = toMirror(officialUrl);
        if (mirror.equals(officialUrl)) return officialUrl;
        return isAlive() ? mirror : officialUrl;
    }

    /** 镜像当前是否可用（探测结果带 TTL 缓存，首次调用会触发探测）。 */
    public static boolean isAlive() {
        long now = System.currentTimeMillis();
        if (now - lastProbeAt > PROBE_TTL_MS) {
            synchronized (LOCK) {
                if (now - lastProbeAt > PROBE_TTL_MS) {
                    alive = probe();
                    lastProbeAt = System.currentTimeMillis();
                }
            }
        }
        return alive;
    }

    /** 某个经镜像的请求失败时调用：立即熔断，后续请求全部直连官方。 */
    public static void markDead() {
        alive = false;
        lastProbeAt = System.currentTimeMillis();
    }

    /** 强制重新探测（供设置页手动重试镜像使用）。 */
    public static void reProbe() {
        synchronized (LOCK) {
            alive = probe();
            lastProbeAt = System.currentTimeMillis();
        }
    }

    /** 健康探测：跟随重定向 GET 清单，只有拿到 200 才算活。任何异常/非 200 视为死。 */
    private static boolean probe() {
        HttpURLConnection conn = null;
        try {
            conn = (HttpURLConnection) URI.create(PROBE_URL).toURL().openConnection();
            conn.setConnectTimeout(2000);
            conn.setReadTimeout(3000);
            conn.setRequestProperty("User-Agent", "AMCL/0.1.0");
            conn.setInstanceFollowRedirects(true);
            return conn.getResponseCode() == 200;
        } catch (Exception e) {
            return false;
        } finally {
            if (conn != null) conn.disconnect();
        }
    }
}
