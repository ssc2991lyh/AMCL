package com.amcl.launcher.ui;

import com.amcl.launcher.core.AuthManager;
import com.amcl.launcher.core.DownloadManager;
import com.amcl.launcher.core.GameLauncher;
import com.amcl.launcher.core.VersionManager;
import javafx.application.Platform;
import javafx.concurrent.Task;
import javafx.geometry.Insets;
import javafx.geometry.Pos;
import javafx.scene.Parent;
import javafx.scene.control.Button;
import javafx.scene.control.Label;
import javafx.scene.control.ListView;
import javafx.scene.control.ProgressBar;
import javafx.scene.control.TextField;
import javafx.scene.layout.BorderPane;
import javafx.scene.layout.HBox;
import javafx.scene.layout.Priority;
import javafx.scene.layout.Region;
import javafx.scene.layout.VBox;

import java.io.File;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;
import java.util.Map;

/**
 * 主界面：左导航 / 中央首页（离线登录 + 版本列表 + 下载进度）/ 右侧状态卡片 / 底部启动栏。
 * 保留骨架暖黄主题样式类，把功能按钮接上真实逻辑。
 */
public class MainView {

    private final BorderPane root = new BorderPane();
    private final Path baseDir;

    private final AuthManager auth;
    private final VersionManager versions;
    private final DownloadManager downloads;
    private final GameLauncher launcher;

    private final TextField nameField = new TextField();
    private final Button loginButton = new Button("离线登录");
    private final Label accountLabel = new Label("未登录");
    private final ListView<VersionManager.VersionEntry> versionList = new ListView<>();
    private final Button refreshButton = new Button("刷新版本");
    private final Button downloadButton = new Button("下载选中版本");
    private final ProgressBar progressBar = new ProgressBar(0);
    private final Label progressLabel = new Label("就绪");
    private final Button startButton = new Button("开始游戏");
    private final Label statusAccount = new Label("未登录");
    private final Label statusVersion = new Label("未选择");
    private final Label statusDownload = new Label("无");
    private final Label bottomHint = new Label("请先登录并下载版本");
    private final Label placeholder = new Label("该功能将在后续版本开放");

    private String currentVersionId;
    private volatile Map<String, Object> currentDetail;

    public MainView() {
        this.baseDir = Path.of(System.getProperty("amcl.home",
                System.getProperty("user.dir") + File.separator + ".amcl"));
        this.auth = new AuthManager(baseDir);
        this.versions = new VersionManager(baseDir);
        this.downloads = new DownloadManager(baseDir);
        this.launcher = new GameLauncher(baseDir, auth);

        auth.load();
        if (auth.getCurrent() != null) {
            nameField.setText(auth.getCurrent().name);
            accountLabel.setText("当前账号: " + auth.getCurrent().name);
            statusAccount.setText(auth.getCurrent().name);
        }

        buildUi();
        bindEvents();
    }

    public Parent getRoot() {
        return root;
    }

    private void buildUi() {
        root.getStyleClass().add("root-pane");
        root.setLeft(buildNav());
        root.setCenter(buildCenter());
        root.setRight(buildSide());
        root.setBottom(buildBottom());
    }

    private VBox buildNav() {
        VBox nav = new VBox(8);
        nav.getStyleClass().add("nav-pane");
        nav.setPadding(new Insets(16, 12, 16, 12));
        nav.setPrefWidth(180);

        Label title = new Label("AMCL");
        title.getStyleClass().add("nav-title");
        nav.getChildren().add(title);

        String[] items = {"首页", "版本管理", "模组", "设置"};
        for (String item : items) {
            Button b = new Button(item);
            b.getStyleClass().add("nav-item");
            b.setMaxWidth(Double.MAX_VALUE);
            if (item.equals("首页")) b.getStyleClass().add("nav-item-selected");
            b.setOnAction(e -> showNav(item, b));
            nav.getChildren().add(b);
        }
        return nav;
    }

    private VBox buildCenter() {
        VBox center = new VBox(12);
        center.getStyleClass().add("center-pane");
        center.setPadding(new Insets(16));

        // 账号区
        Label accountTitle = new Label("离线登录");
        accountTitle.getStyleClass().add("section-title");
        nameField.setPromptText("输入游戏昵称");
        nameField.setPrefWidth(200);
        HBox accountRow = new HBox(8, new Label("昵称:"), nameField, loginButton, accountLabel);
        accountRow.setAlignment(Pos.CENTER_LEFT);

        // 版本区
        Label versionTitle = new Label("版本列表");
        versionTitle.getStyleClass().add("section-title");
        HBox versionRow = new HBox(8, refreshButton, downloadButton);
        versionList.setPrefHeight(260);
        versionList.setPlaceholder(new Label("点击「刷新版本」拉取清单"));

        // 进度区
        progressBar.setPrefWidth(320);
        HBox progressRow = new HBox(8, progressBar, progressLabel);
        progressRow.setAlignment(Pos.CENTER_LEFT);

        center.getChildren().addAll(accountTitle, accountRow, versionTitle, versionRow, versionList, progressRow);
        return center;
    }

    private VBox buildSide() {
        VBox side = new VBox(12);
        side.getStyleClass().add("side-pane");
        side.setPadding(new Insets(16));
        side.setPrefWidth(240);

        Label sideTitle = new Label("状态");
        sideTitle.getStyleClass().add("section-title");
        side.getChildren().addAll(
                sideTitle,
                statusCard("当前账号", statusAccount),
                statusCard("选择版本", statusVersion),
                statusCard("下载状态", statusDownload),
                statusCard("游戏目录", new Label(baseDir.toAbsolutePath().toString())));
        return side;
    }

    private VBox statusCard(String name, Label value) {
        VBox card = new VBox(4);
        card.getStyleClass().add("status-card");
        Label key = new Label(name);
        key.getStyleClass().add("status-name");
        value.getStyleClass().add("status-value");
        value.setWrapText(true);
        card.getChildren().addAll(key, value);
        return card;
    }

    private HBox buildBottom() {
        HBox bottom = new HBox(12);
        bottom.getStyleClass().add("bottom-bar");
        bottom.setAlignment(Pos.CENTER_RIGHT);
        bottom.setPadding(new Insets(12, 16, 12, 16));
        startButton.getStyleClass().add("start-button");
        Region spacer = new Region();
        HBox.setHgrow(spacer, Priority.ALWAYS);
        bottom.getChildren().addAll(bottomHint, spacer, startButton);
        return bottom;
    }

    private void showNav(String name, Button button) {
        if (name.equals("首页")) {
            root.setCenter(buildCenter());
        } else {
            placeholder.setStyle("-fx-font-size: 14px; -fx-text-fill: #A07A45;");
            root.setCenter(new VBox(placeholder));
        }
    }

    private void bindEvents() {
        loginButton.setOnAction(e -> {
            String name = nameField.getText();
            if (name == null || name.trim().isEmpty()) {
                progressLabel.setText("请输入昵称");
                return;
            }
            try {
                AuthManager.Account acc = auth.loginOffline(name);
                accountLabel.setText("当前账号: " + acc.name);
                statusAccount.setText(acc.name);
                progressLabel.setText("已登录: " + acc.name);
            } catch (Exception ex) {
                progressLabel.setText("登录失败: " + ex.getMessage());
            }
        });

        refreshButton.setOnAction(e -> {
            refreshButton.setDisable(true);
            progressLabel.setText("正在拉取版本清单...");
            Task<List<VersionManager.VersionEntry>> task = new Task<>() {
                @Override
                protected List<VersionManager.VersionEntry> call() throws Exception {
                    return versions.fetchVersionManifest();
                }
            };
            task.setOnSucceeded(ev -> {
                List<VersionManager.VersionEntry> list = task.getValue();
                versionList.getItems().clear();
                versionList.getItems().addAll(list);
                refreshButton.setDisable(false);
                progressLabel.setText("版本清单已刷新，共 " + list.size() + " 个版本");
            });
            task.setOnFailed(ev -> {
                refreshButton.setDisable(false);
                progressLabel.setText("拉取失败: " + task.getException().getMessage());
            });
            new Thread(task).start();
        });

        versionList.getSelectionModel().selectedItemProperty().addListener((obs, oldV, newV) -> {
            if (newV == null) return;
            currentVersionId = newV.id;
            statusVersion.setText(newV.id);
            progressLabel.setText("已选择版本: " + newV.id);
            try {
                currentDetail = versions.loadLocalVersionDetail(newV.id);
            } catch (Exception ex) {
                currentDetail = null;
            }
            if (currentDetail != null && Files.isReadable(versions.clientJar(newV.id))) {
                statusDownload.setText("已下载");
                bottomHint.setText("版本已就绪，可直接启动");
                startButton.setDisable(false);
            } else if (currentDetail != null) {
                statusDownload.setText("未下载完");
                bottomHint.setText("点击「下载选中版本」获取游戏文件");
                startButton.setDisable(true);
            } else {
                statusDownload.setText("未下载");
                bottomHint.setText("点击「下载选中版本」获取游戏文件");
                startButton.setDisable(true);
            }
        });

        downloadButton.setOnAction(e -> {
            VersionManager.VersionEntry entry = versionList.getSelectionModel().getSelectedItem();
            if (entry == null) {
                progressLabel.setText("请先在列表中选择版本");
                return;
            }
            downloadButton.setDisable(true);
            refreshButton.setDisable(true);
            progressBar.setProgress(0);
            progressLabel.setText("正在获取版本详情: " + entry.id);
            Task<Void> task = new Task<>() {
                @Override
                protected Void call() throws Exception {
                    Map<String, Object> detail = versions.fetchVersionDetail(entry.id);
                    currentDetail = detail;
                    downloads.downloadVersion(entry.id, detail, new DownloadManager.ProgressCallback() {
                        @Override
                        public void onProgress(int done, int total, String current) {
                            Platform.runLater(() -> {
                                progressBar.setProgress(total == 0 ? 1 : (double) done / total);
                                progressLabel.setText(current + "  (" + done + "/" + total + ")");
                            });
                        }

                        @Override
                        public void onError(String message) {
                            Platform.runLater(() -> progressLabel.setText(message));
                        }
                    });
                    return null;
                }
            };
            task.setOnSucceeded(ev -> {
                downloadButton.setDisable(false);
                refreshButton.setDisable(false);
                progressBar.setProgress(1);
                progressLabel.setText("下载完成，可以启动游戏了");
                statusDownload.setText("已下载");
                bottomHint.setText("版本已就绪，可直接启动");
                startButton.setDisable(false);
            });
            task.setOnFailed(ev -> {
                downloadButton.setDisable(false);
                refreshButton.setDisable(false);
                progressLabel.setText("下载失败: " + task.getException().getMessage());
                statusDownload.setText("失败");
            });
            new Thread(task).start();
        });

        startButton.setOnAction(e -> {
            if (currentVersionId == null) {
                progressLabel.setText("请先选择版本");
                return;
            }
            Map<String, Object> detail = currentDetail;
            if (detail == null) {
                try {
                    detail = versions.loadLocalVersionDetail(currentVersionId);
                    currentDetail = detail;
                } catch (Exception ignored) { }
            }
            if (detail == null) {
                progressLabel.setText("版本详情缺失，请先下载版本");
                return;
            }
            try {
                GameLauncher.LaunchResult result = launcher.launch(currentVersionId, detail, currentVersionId);
                progressLabel.setText("游戏已启动 (PID " + result.process.pid() + ")");
                statusDownload.setText("运行中");
                bottomHint.setText("游戏进程已拉起，日志见 run.log");
            } catch (Exception ex) {
                progressLabel.setText("启动失败: " + ex.getMessage());
            }
        });
    }
}
