package com.amcl.launcher.core;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.UUID;

/**
 * 离线登录与账号持久化（.amcl/auth.json）。
 * 离线 UUID 由昵称按 "OfflinePlayer:" 前缀生成，保证同一昵称 UUID 稳定。
 */
public class AuthManager {

    public static class Account {
        public final String name;
        public final String uuid;
        public final boolean offline;

        public Account(String name, String uuid, boolean offline) {
            this.name = name;
            this.uuid = uuid;
            this.offline = offline;
        }
    }

    private final Path authFile;
    private Account current;

    public AuthManager(Path baseDir) {
        this.authFile = baseDir.resolve("auth.json");
    }

    /** 离线登录：生成稳定离线 UUID 并持久化。 */
    public synchronized Account loginOffline(String name) {
        if (name == null || name.trim().isEmpty()) {
            throw new IllegalArgumentException("昵称不能为空");
        }
        String trimmed = name.trim();
        String uuid = UUID.nameUUIDFromBytes(("OfflinePlayer:" + trimmed).getBytes(StandardCharsets.UTF_8)).toString();
        current = new Account(trimmed, uuid, true);
        save();
        return current;
    }

    public synchronized Account getCurrent() {
        return current;
    }

    /** 启动时恢复上次登录账号。 */
    public synchronized void load() {
        if (!Files.isReadable(authFile)) return;
        try {
            String text = Files.readString(authFile, StandardCharsets.UTF_8);
            Map<String, Object> map = JsonUtil.asObject(JsonUtil.parse(text));
            String name = JsonUtil.asString(map.get("name"), null);
            String uuid = JsonUtil.asString(map.get("uuid"), null);
            if (name != null && uuid != null) {
                current = new Account(name, uuid, JsonUtil.asBool(map.get("offline"), true));
            }
        } catch (IOException ignored) { }
    }

    private void save() {
        try {
            Files.createDirectories(authFile.getParent());
            Map<String, Object> map = new LinkedHashMap<>();
            map.put("name", current.name);
            map.put("uuid", current.uuid);
            map.put("offline", current.offline);
            Files.writeString(authFile, JsonUtil.toJson(map), StandardCharsets.UTF_8);
        } catch (IOException e) {
            throw new IllegalStateException("保存账号信息失败: " + authFile, e);
        }
    }
}
