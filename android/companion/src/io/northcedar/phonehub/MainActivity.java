package io.northcedar.phonehub;

import android.app.Activity;
import android.content.Intent;
import android.content.res.ColorStateList;
import android.content.res.Configuration;
import android.graphics.Insets;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.view.Gravity;
import android.view.View;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.widget.Button;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.Switch;
import android.widget.TextView;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

public final class MainActivity extends Activity {
    private final Handler main = new Handler(Looper.getMainLooper());
    private final ExecutorService io = Executors.newSingleThreadExecutor();
    private final Runnable refresh = () -> query(PanelProtocol.STATUS);
    private boolean visible;
    private boolean busy;
    private int queuedCommand;
    private boolean dark;
    private int state = Integer.MIN_VALUE;
    private TextView status;
    private TextView detail;
    private View dot;
    private Switch sync;
    private Button reconnect;

    @Override protected void onCreate(Bundle saved) {
        super.onCreate(saved);
        dark = (getResources().getConfiguration().uiMode & Configuration.UI_MODE_NIGHT_MASK) == Configuration.UI_MODE_NIGHT_YES;
        getWindow().setDecorFitsSystemWindows(false);
        int flags = WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS | WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS;

        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        scroll.setBackgroundColor(color(0xfff5f3eb, 0xff151b17));
        scroll.setOnApplyWindowInsetsListener((view, insets) -> {
            Insets safe = insets.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout());
            view.setPadding(safe.left, safe.top, safe.right, safe.bottom);
            WindowInsetsController controller = view.getWindowInsetsController();
            if (controller != null) controller.setSystemBarsAppearance(dark ? 0 : flags, flags);
            return insets;
        });
        FrameLayout frame = new FrameLayout(this);
        scroll.addView(frame);
        int ink = color(0xff202c24, 0xffedf4eb);
        int muted = color(0xff526052, 0xffb6c6b8);
        LinearLayout page = column();
        page.setPadding(dp(24), dp(20), dp(24), dp(28));
        int width = getResources().getConfiguration().screenWidthDp > 560 ? dp(520) : -1;
        frame.addView(page, new FrameLayout.LayoutParams(width, -2, Gravity.TOP | Gravity.CENTER_HORIZONTAL));

        TextView title = label("手机互通", 25, ink, true);
        title.setAccessibilityHeading(true);
        page.addView(title);

        LinearLayout card = column();
        card.setPadding(dp(24), dp(25), dp(24), dp(24));
        card.setBackground(shape(color(0xff234932, 0xff263d30), 16));
        page.addView(card, block(30));
        LinearLayout connection = new LinearLayout(this);
        connection.setGravity(Gravity.CENTER_VERTICAL);
        card.addView(connection);
        dot = new View(this);
        dot.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        connection.addView(dot, new LinearLayout.LayoutParams(dp(8), dp(8)));
        TextView connectionName = label("手机热点", 14, 0xffc4dbc7, false);
        LinearLayout.LayoutParams connectionLabel = new LinearLayout.LayoutParams(-2, -2);
        connectionLabel.setMarginStart(dp(10));
        connection.addView(connectionName, connectionLabel);
        status = label("正在检查连接", 32, 0xfff4f8f0, true);
        status.setAccessibilityHeading(true);
        status.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        card.addView(status, block(12));
        detail = label("", 15, 0xffdaeadc, false);
        detail.setLineSpacing(dp(3), 1);
        card.addView(detail, block(10));

        sync = new Switch(this);
        sync.setText("启用同步");
        sync.setTextSize(17);
        sync.setTextColor(ink);
        sync.setMinHeight(dp(64));
        sync.setPadding(dp(17), dp(6), dp(17), dp(6));
        sync.setSwitchPadding(dp(12));
        sync.setThumbTintList(checkedTint(color(0xff266b3b, 0xffaee0ac), color(0xff687569, 0xffa8b5a9)));
        sync.setTrackTintList(checkedTint(color(0xffa1c6a5, 0xff42634a), color(0xffd0d8cd, 0xff566359)));
        sync.setBackground(buttonBackground(color(0xfffafaf7, 0xff212a23), color(0xff162b21, 0xffc5e4c7)));
        sync.setOnClickListener(view -> query(sync.isChecked() ? PanelProtocol.START : PanelProtocol.PAUSE));
        page.addView(sync, block(24));

        reconnect = new Button(this);
        reconnect.setText("重新连接");
        reconnect.setTextSize(16);
        reconnect.setAllCaps(false);
        reconnect.setMinHeight(dp(52));
        reconnect.setPadding(dp(16), dp(10), dp(16), dp(10));
        reconnect.setTextColor(new ColorStateList(new int[][] { { android.R.attr.state_enabled }, {} },
            new int[] { color(0xfff4f9f2, 0xff16341f), muted }));
        reconnect.setOnClickListener(view -> query(PanelProtocol.RECONNECT));
        page.addView(reconnect, block(12));
        setContentView(scroll);
        render();
    }

    @Override protected void onResume() {
        super.onResume();
        visible = true;
        main.post(refresh);
    }

    @Override protected void onPause() {
        visible = false;
        main.removeCallbacks(refresh);
        super.onPause();
    }

    @Override protected void onDestroy() {
        io.shutdown();
        super.onDestroy();
    }

    private void query(int command) {
        if (!visible) return;
        if (busy) {
            if (command != PanelProtocol.STATUS) {
                queuedCommand = command;
                updateActions(false);
            }
            return;
        }
        main.removeCallbacks(refresh);
        busy = true;
        if (command != PanelProtocol.STATUS) {
            reconnect.setText(command == PanelProtocol.RECONNECT ? "正在重连…" : "重新连接");
            updateActions(false);
        }
        if (command == PanelProtocol.START) startSync();
        if (command == PanelProtocol.PAUSE) stopService(new Intent(this, SyncService.class));
        io.execute(() -> {
            int result = PanelClient.request(getApplicationContext(), command == PanelProtocol.START ? PanelProtocol.STATUS : command);
            main.post(() -> {
                if (isDestroyed()) return;
                busy = false;
                state = result;
                int next = queuedCommand;
                queuedCommand = PanelProtocol.STATUS;
                render();
                if (visible && next != PanelProtocol.STATUS && state >= PanelProtocol.PAUSED) query(next);
                else if (visible) {
                    if (state >= PanelProtocol.NO_HOTSPOT && !SyncService.isRunning()) startSync();
                    main.postDelayed(refresh, 1800);
                }
            });
        });
    }

    private void startSync() {
        startForegroundService(new Intent(this, SyncService.class));
    }

    private void render() {
        String title;
        String description;
        int indicator = 0xffb6c6ba;
        switch (state) {
            case PanelProtocol.CONNECTED:
                title = "已连接电脑";
                description = "可同步剪贴板、浏览照片和文件。";
                indicator = 0xffade2ac;
                break;
            case PanelProtocol.WAITING:
                title = "等待电脑连接";
                description = "让电脑连接此热点，再打开电脑上的「手机互通」。";
                indicator = 0xfff0cc8b;
                break;
            case PanelProtocol.NO_HOTSPOT:
                title = "等待手机热点";
                description = "开启手机热点后，让电脑连接该热点。";
                indicator = 0xfff0cc8b;
                break;
            case PanelProtocol.PAUSED:
                title = "同步已暂停";
                description = "打开下方开关，电脑就能重新连接。";
                break;
            case PanelClient.UNAVAILABLE:
                title = "组件未运行";
                description = "接上 USB，在电脑端重新执行手机热点设置。";
                break;
            case PanelClient.UNCONFIGURED:
                title = "等待首次设置";
                description = "保持热点开启，接上 USB，在电脑端完成手机热点设置。";
                break;
            default:
                title = "正在检查连接";
                description = "正在读取手机端状态。";
                break;
        }
        if (!title.contentEquals(status.getText())) status.setText(title);
        if (!description.contentEquals(detail.getText())) detail.setText(description);
        dot.setBackground(shape(indicator, 4));
        sync.setChecked(state >= PanelProtocol.NO_HOTSPOT);
        reconnect.setText("重新连接");
        updateActions(true);
    }

    private void updateActions(boolean available) {
        sync.setEnabled(available && state >= PanelProtocol.PAUSED);
        boolean canReconnect = available && state >= PanelProtocol.NO_HOTSPOT;
        if (reconnect.isEnabled() != canReconnect || !(reconnect.getBackground() instanceof RippleDrawable)) {
            reconnect.setEnabled(canReconnect);
            reconnect.setBackground(buttonBackground(canReconnect ? color(0xff266b3b, 0xffaee0ac) :
                color(0xffe5e8df, 0xff303c33), color(0xfff4f9f2, 0xff1c3924)));
        }
    }

    private int dp(int value) { return Math.round(value * getResources().getDisplayMetrics().density); }
    private int color(int light, int night) { return dark ? night : light; }

    private LinearLayout column() {
        LinearLayout layout = new LinearLayout(this);
        layout.setOrientation(LinearLayout.VERTICAL);
        return layout;
    }

    private LinearLayout.LayoutParams block(int margin) {
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(-1, -2);
        params.topMargin = dp(margin);
        return params;
    }

    private TextView label(String value, int size, int textColor, boolean strong) {
        TextView view = new TextView(this);
        view.setText(value);
        view.setTextSize(size);
        view.setTextColor(textColor);
        if (strong) view.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        return view;
    }

    private GradientDrawable shape(int fill, int radius) {
        GradientDrawable drawable = new GradientDrawable();
        drawable.setColor(fill);
        drawable.setCornerRadius(dp(radius));
        return drawable;
    }

    private RippleDrawable buttonBackground(int fill, int ripple) {
        return new RippleDrawable(ColorStateList.valueOf((ripple & 0xffffff) | 0x29000000), shape(fill, 14), null);
    }

    private static ColorStateList checkedTint(int on, int off) {
        return new ColorStateList(new int[][] { { android.R.attr.state_checked }, {} }, new int[] { on, off });
    }
}
