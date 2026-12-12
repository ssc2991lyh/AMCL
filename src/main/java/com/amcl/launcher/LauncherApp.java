package com.amcl.launcher;

import com.amcl.launcher.ui.MainView;
import javafx.application.Application;
import javafx.scene.Scene;
import javafx.stage.Stage;

/**
 * AMCL 入口：Java 17 + JavaFX 21，暖黄主题。
 */
public class LauncherApp extends Application {

    @Override
    public void start(Stage stage) {
        MainView view = new MainView();
        Scene scene = new Scene(view.getRoot(), 960, 640);
        String css = getClass().getResource("/css/app.css") == null
                ? null : getClass().getResource("/css/app.css").toExternalForm();
        if (css != null) {
            scene.getStylesheets().add(css);
        }
        stage.setTitle("AMCL - Minecraft 启动器");
        stage.setScene(scene);
        stage.show();
    }

    public static void main(String[] args) {
        launch(args);
    }
}
