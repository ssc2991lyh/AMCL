package com.amcl.launcher.core;

import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.concurrent.Callable;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;

/**
 * 多线程下载：client / libraries（含 natives）/ assets，带进度回调与文件级缓存校验。
 */
public class DownloadManager {

    public interface ProgressCallback {
        /** done 已完成文件数，total 总文件数，current 当前文件名。 */
        void onProgress(int done, int total, String current);

        void onError(String message);
    }

    private final Path baseDir;
    private final int threads;

    public DownloadManager(Path baseDir) {
        this(baseDir, 8);
    }

    public DownloadManager(Path baseDir, int threads) {
        this.baseDir = baseDir;
        this.threads = Math.max(1, threads);
    }

    /** 下载整个版本：client.jar + libraries（含 natives）+ assets 对象。 */
    public void downloadVersion(String id, Map<String, Object> detail, ProgressCallback cb) throws Exception {
        Path vDir = baseDir.resolve("versions").resolve(id);
        Files.createDirectories(vDir);
        Path libDir = baseDir.resolve("libraries");
        Files.createDirectories(libDir);
        Path nativesDir = vDir.resolve("natives");

        List<Callable<String>> tasks = new ArrayList<>();
        List<String> names = new ArrayList<>();

        // 1. client.jar
        Object clientObj = JsonUtil.get(detail, "downloads.client");
        if (clientObj instanceof Map) {
            Map<String, Object> client = JsonUtil.asObject(clientObj);
            String clientUrl = JsonUtil.asString(client.get("url"), null);
            long size = JsonUtil.asLong(client.get("size"), 0);
            if (clientUrl != null && !clientUrl.isBlank()) {
                Path dest = vDir.resolve(id + ".jar");
                names.add(id + ".jar (client)");
                tasks.add(() -> downloadFile(clientUrl, dest, size).toString());
            }
        }

        // 2. libraries（rules 过滤 + natives）
        List<Object> libs = JsonUtil.asList(JsonUtil.get(detail, "libraries"));
        for (Object o : libs) {
            Map<String, Object> lib = JsonUtil.asObject(o);
            if (!isAllowed(lib)) continue;
            Map<String, Object> downloads = JsonUtil.asObject(lib.get("downloads"));
            Map<String, Object> artifact = JsonUtil.asObject(downloads.get("artifact"));
            if (!artifact.isEmpty()) {
                String libUrl = JsonUtil.asString(artifact.get("url"), null);
                String libPath = JsonUtil.asString(artifact.get("path"), null);
                if (libUrl != null && !libUrl.isBlank() && libPath != null && !libPath.isBlank()) {
                    Path dest = libDir.resolve(libPath.replace('/', java.io.File.separatorChar));
                    names.add(libPath);
                    tasks.add(() -> downloadFile(libUrl, dest, JsonUtil.asLong(artifact.get("size"), 0)).toString());
                }
            }
            Map<String, Object> natives = JsonUtil.asObject(lib.get("natives"));
            String nativeKey = JsonUtil.asString(natives.get("windows"), null);
            if (nativeKey != null) {
                Map<String, Object> classifiers = JsonUtil.asObject(downloads.get("classifiers"));
                Map<String, Object> nativeDownload = JsonUtil.asObject(classifiers.get(nativeKey));
                if (!nativeDownload.isEmpty()) {
                    String nUrl = JsonUtil.asString(nativeDownload.get("url"), null);
                    String nPath = JsonUtil.asString(nativeDownload.get("path"), null);
                    if (nUrl != null && !nUrl.isBlank() && nPath != null && !nPath.isBlank()) {
                        Path jar = libDir.resolve(nPath.replace('/', java.io.File.separatorChar));
                        names.add(nPath + " (natives)");
                        tasks.add(() -> {
                            Path d = downloadFile(nUrl, jar, JsonUtil.asLong(nativeDownload.get("size"), 0));
                            unzip(d, nativesDir);
                            return d.toString();
                        });
                    }
                }
            }
        }

        // 3. asset index
        Object assetIndexObj = JsonUtil.get(detail, "assetIndex");
        Map<String, Object> assetIndex = JsonUtil.asObject(assetIndexObj);
        if (!assetIndex.isEmpty()) {
            String aiUrl = JsonUtil.asString(assetIndex.get("url"), null);
            String aiId = JsonUtil.asString(assetIndex.get("id"), "legacy");
            if (aiUrl != null && !aiUrl.isBlank()) {
                Path aiFile = baseDir.resolve("assets").resolve("indexes").resolve(aiId + ".json");
                names.add(aiId + ".json (asset index)");
                tasks.add(() -> downloadFile(aiUrl, aiFile, JsonUtil.asLong(assetIndex.get("size"), 0)).toString());
            }
        }

        int total = tasks.size();
        if (total == 0) {
            cb.onProgress(0, 0, "无待下载文件");
            return;
        }
        runTasks(tasks, names, cb);

        // 4. assets objects（索引下载成功后按 hash 拉取对象文件）
        if (!assetIndex.isEmpty()) {
            String aiId = JsonUtil.asString(assetIndex.get("id"), "legacy");
            Path aiFile = baseDir.resolve("assets").resolve("indexes").resolve(aiId + ".json");
            if (Files.isReadable(aiFile)) {
                downloadAssets(aiFile, cb);
            }
        }
    }

    /** 并行执行下载任务并统一回调进度。 */
    private void runTasks(List<Callable<String>> tasks, List<String> names, ProgressCallback cb) throws Exception {
        int total = tasks.size();
        ExecutorService pool = Executors.newFixedThreadPool(Math.min(threads, total));
        try {
            List<Future<String>> futures = new ArrayList<>();
            for (Callable<String> t : tasks) futures.add(pool.submit(t));
            int done = 0;
            for (int i = 0; i < futures.size(); i++) {
                try {
                    futures.get(i).get();
                    done++;
                    cb.onProgress(done, total, names.get(i));
                } catch (Exception e) {
                    cb.onError("下载失败: " + names.get(i) + " -> " + e.getMessage());
                    throw e;
                }
            }
        } finally {
            pool.shutdownNow();
        }
    }

    /** 根据 assets index 下载对象文件。 */
    private void downloadAssets(Path indexFile, ProgressCallback cb) throws Exception {
        Object root = JsonUtil.parse(Files.readString(indexFile, StandardCharsets.UTF_8));
        Map<String, Object> objects = JsonUtil.asObject(JsonUtil.get(root, "objects"));
        if (objects.isEmpty()) return;

        Path objectsDir = baseDir.resolve("assets").resolve("objects");
        Files.createDirectories(objectsDir);

        List<String> hashes = new ArrayList<>();
        List<Long> sizes = new ArrayList<>();
        for (Map.Entry<String, Object> e : objects.entrySet()) {
            Map<String, Object> meta = JsonUtil.asObject(e.getValue());
            String hash = JsonUtil.asString(meta.get("hash"), null);
            long size = JsonUtil.asLong(meta.get("size"), 0);
            if (hash != null && hash.length() == 40) {
                hashes.add(hash);
                sizes.add(size);
            }
        }
        int total = hashes.size();
        if (total == 0) return;

        ExecutorService pool = Executors.newFixedThreadPool(Math.min(threads, total));
        try {
            List<Future<Boolean>> futures = new ArrayList<>();
            for (int i = 0; i < total; i++) {
                final String h = hashes.get(i);
                final long sz = sizes.get(i);
                futures.add(pool.submit(() -> {
                    Path dest = objectsDir.resolve(h.substring(0, 2)).resolve(h);
                    return downloadFile(
                            "https://resources.download.minecraft.net/" + h.substring(0, 2) + "/" + h, dest, sz) != null;
                }));
            }
            int done = 0;
            for (int i = 0; i < futures.size(); i++) {
                try {
                    futures.get(i).get();
                    done++;
                    cb.onProgress(done, total, "assets/" + hashes.get(i).substring(0, 8));
                } catch (Exception e) {
                    cb.onError("资产下载失败: " + e.getMessage());
                    throw e;
                }
            }
        } finally {
            pool.shutdownNow();
        }
    }

    /**
     * 下载单个文件：已存在且 size 匹配则跳过；先写 .part 再原子重命名。
     * 传入官方原始地址即可，镜像选择与回退在内部完成：
     * 镜像健康走镜像；镜像失败立即熔断并回退官方原地址重试。
     */
    public Path downloadFile(String url, Path dest, long expectedSize) throws IOException {
        Files.createDirectories(dest.getParent());
        if (Files.exists(dest) && expectedSize > 0 && Files.size(dest) == expectedSize) {
            return dest; // 已缓存
        }
        String primary = MirrorManager.pick(url);
        try {
            return doDownload(primary, dest, expectedSize);
        } catch (IOException e) {
            if (!primary.equals(url)) {
                // 镜像这波挂了：熔断，后续文件直接走官方，不再逐个等镜像超时
                MirrorManager.markDead();
                return doDownload(url, dest, expectedSize);
            }
            throw e;
        }
    }

    /** 带重试的下载：应对瞬时网络故障，最多 3 次尝试，退避 300ms / 600ms。 */
    private static Path doDownload(String url, Path dest, long expectedSize) throws IOException {
        IOException last = null;
        for (int attempt = 0; attempt < 3; attempt++) {
            try {
                return doDownloadOnce(url, dest, expectedSize);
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

    private static Path doDownloadOnce(String url, Path dest, long expectedSize) throws IOException {
        Path tmp = dest.resolveSibling(dest.getFileName() + ".part");
        HttpURLConnection conn = null;
        try {
            conn = (HttpURLConnection) URI.create(url).toURL().openConnection();
            conn.setConnectTimeout(15000);
            conn.setReadTimeout(30000);
            conn.setRequestProperty("User-Agent", "AMCL/0.1.0");
            conn.setInstanceFollowRedirects(true);
            int code = conn.getResponseCode();
            if (code != 200) throw new IOException("HTTP " + code + " : " + url);
            try (InputStream in = conn.getInputStream()) {
                Files.copy(in, tmp, StandardCopyOption.REPLACE_EXISTING);
            }
            Files.move(tmp, dest, StandardCopyOption.REPLACE_EXISTING);
            if (expectedSize > 0 && Files.size(dest) != expectedSize) {
                throw new IOException("大小校验失败: " + dest.getFileName() + " 期望 " + expectedSize + " 字节");
            }
            return dest;
        } finally {
            if (conn != null) conn.disconnect();
            Files.deleteIfExists(tmp);
        }
    }

    /** 解压 zip 到目标目录（用于 natives）。 */
    private static void unzip(Path zip, Path destDir) throws IOException {
        Files.createDirectories(destDir);
        try (ZipInputStream zis = new ZipInputStream(Files.newInputStream(zip))) {
            ZipEntry entry;
            while ((entry = zis.getNextEntry()) != null) {
                if (entry.isDirectory()) continue;
                Path out = destDir.resolve(entry.getName()).normalize();
                if (!out.startsWith(destDir.normalize())) continue;
                Files.createDirectories(out.getParent());
                Files.copy(zis, out, StandardCopyOption.REPLACE_EXISTING);
                zis.closeEntry();
            }
        }
    }

    /** 判断 library 在当前系统（Windows）下是否允许（rules 过滤）。 */
    static boolean isAllowed(Map<String, Object> lib) {
        List<Object> rules = JsonUtil.asList(lib.get("rules"));
        if (rules.isEmpty()) return true;
        boolean allowed = false;
        for (Object r : rules) {
            Map<String, Object> rule = JsonUtil.asObject(r);
            String action = JsonUtil.asString(rule.get("action"), "allow");
            if (osMatches(JsonUtil.asObject(rule.get("os")))) {
                allowed = "allow".equals(action);
            }
        }
        return allowed;
    }

    private static boolean osMatches(Map<String, Object> os) {
        if (os.isEmpty()) return true;
        String name = JsonUtil.asString(os.get("name"), "");
        if (!name.isEmpty() && !"windows".equals(name)) return false;
        String arch = JsonUtil.asString(os.get("arch"), "");
        if (!arch.isEmpty()) {
            String a = System.getProperty("os.arch", "amd64").toLowerCase();
            if (arch.contains("64") && !a.contains("64")) return false;
            if (arch.contains("32") && !a.contains("64")) return false;
        }
        String version = JsonUtil.asString(os.get("version"), "");
        if (!version.isEmpty()) return false; // 简化：不匹配特定 Windows 版本规则
        return true;
    }
}
