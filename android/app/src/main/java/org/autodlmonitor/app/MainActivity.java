package org.autodlmonitor.app;

import static org.autodlmonitor.app.MarketClient.payload;
import static org.autodlmonitor.app.MarketData.*;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.graphics.Color;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.text.InputType;
import android.view.View;
import android.webkit.JavascriptInterface;
import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.EditText;
import android.widget.FrameLayout;

import org.json.JSONObject;

import java.io.ByteArrayInputStream;
import java.io.InputStream;
import java.util.Collections;

public final class MainActivity extends Activity {
    private static final String DASHBOARD_HOST = "autodl-monitor.invalid";
    private static final String DASHBOARD_URL = "https://" + DASHBOARD_HOST + "/index.html";
    private static final int LOGIN_REQUEST = 100;
    private static final int NOTIFICATION_REQUEST = 101;
    private static final int ACTION_NONE = 0;
    private static final int ACTION_START = 1;
    private static final int ACTION_REFRESH = 2;

    private final Handler ui = new Handler(Looper.getMainLooper());
    private final Runnable observer = this::publish;
    private MonitorEngine engine;
    private WebView dashboard;
    private boolean dashboardReady;
    private boolean foreground;
    private boolean destroyed;
    private boolean askedNotificationPermission;
    private boolean pendingPermissionStart;
    private boolean pendingResumeStart;
    private int pendingLoginAction;
    private int rentalSettingsRequest;

    private final Runnable ticker = new Runnable() {
        @Override public void run() {
            if (!foreground || destroyed) return;
            if (dashboardReady) dashboard.evaluateJavascript("window.monitor&&window.monitor.clock("
                    + engine.secondsUntilNext() + ")", null);
            ui.postDelayed(this, 1000);
        }
    };

    @Override protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        engine = MonitorEngine.get(this);
        if (savedInstanceState != null) {
            pendingLoginAction = savedInstanceState.getInt("pendingLoginAction");
            askedNotificationPermission = savedInstanceState.getBoolean("askedNotifications");
            pendingPermissionStart = savedInstanceState.getBoolean("pendingPermissionStart");
            pendingResumeStart = savedInstanceState.getBoolean("pendingResumeStart");
        }
        WebView.setWebContentsDebuggingEnabled(false);
        buildDashboard();
    }

    private void buildDashboard() {
        FrameLayout root = new FrameLayout(this);
        root.setBackgroundColor(Color.rgb(22, 36, 54));
        dashboard = new WebView(this);
        dashboard.setBackgroundColor(Color.rgb(243, 246, 249));
        WebSettings settings = dashboard.getSettings();
        settings.setJavaScriptEnabled(true);
        settings.setAllowContentAccess(false);
        settings.setAllowFileAccess(false);
        settings.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW);
        settings.setUseWideViewPort(true);
        settings.setLoadWithOverviewMode(true);
        dashboard.addJavascriptInterface(new DashboardBridge(), "MonitorNative");
        dashboard.setWebViewClient(new WebViewClient() {
            @Override public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                return !isDashboardResource(request.getUrl());
            }

            @Override public WebResourceResponse shouldInterceptRequest(WebView view, WebResourceRequest request) {
                Uri address = request.getUrl();
                if (!"GET".equals(request.getMethod()) || !isDashboardResource(address)) {
                    return new WebResourceResponse("text/plain", "UTF-8", 403, "Blocked",
                            Collections.emptyMap(), new ByteArrayInputStream(new byte[0]));
                }
                String name = address.getPath().substring(1);
                String mime = name.endsWith(".css") ? "text/css" : name.endsWith(".js")
                        ? "application/javascript" : "text/html";
                try {
                    InputStream input = getAssets().open("rental-settings.html".equals(name) ? name : "dashboard/" + name);
                    return new WebResourceResponse(mime, "UTF-8", input);
                } catch (Exception ex) {
                    return new WebResourceResponse("text/plain", "UTF-8", 404, "Not Found",
                            Collections.emptyMap(), new ByteArrayInputStream(new byte[0]));
                }
            }

            @Override public void onPageFinished(WebView view, String url) {
                if (isDashboardResource(Uri.parse(url))) {
                    dashboardReady = true;
                    publish();
                }
            }
        });
        root.addView(dashboard, new FrameLayout.LayoutParams(-1, -1));
        setContentView(root);
        UiInsets.apply(root);
        dashboard.loadUrl(DASHBOARD_URL);
    }

    private static boolean isDashboardResource(Uri uri) {
        if (!"https".equals(uri.getScheme()) || !DASHBOARD_HOST.equals(uri.getHost())
                || uri.getUserInfo() != null || (uri.getPort() != -1 && uri.getPort() != 443)) return false;
        String path = uri.getPath();
        return "/index.html".equals(path) || "/styles.css".equals(path) || "/app.js".equals(path)
                || "/rental-settings.html".equals(path);
    }

    public final class DashboardBridge {
        @JavascriptInterface public void ready() {
            ui.post(() -> { dashboardReady = true; publish(); });
        }
        @JavascriptInterface public void start(int seconds) {
            ui.post(() -> startMonitoring(seconds));
        }
        @JavascriptInterface public void pause() {
            ui.post(() -> engine.pauseMonitoring());
        }
        @JavascriptInterface public void refresh(int seconds) {
            ui.post(() -> refreshOnce(seconds));
        }
        @JavascriptInterface public void login() {
            ui.post(() -> launchLogin(ACTION_NONE));
        }
        @JavascriptInterface public void logout() {
            ui.post(() -> engine.logoutAccount());
        }
        @JavascriptInterface public void remember(boolean enabled) {
            ui.post(() -> engine.changeRemember(enabled));
        }
        @JavascriptInterface public void manualAuthorization() {
            ui.post(MainActivity.this::manualAuthorization);
        }
        @JavascriptInterface public void updateFilter(String model, String keywords, String region, String maximum,
                                                       boolean valid, boolean onlyAvailable, boolean lowPrice) {
            ui.post(() -> engine.setFilter(new MonitorFilter(model, keywords, region, maximum, valid, onlyAvailable, lowPrice)));
        }
        @JavascriptInterface public void notifications(boolean enabled) {
            ui.post(() -> changeNotifications(enabled));
        }
        @JavascriptInterface public void backgroundSettings() {
            ui.post(MainActivity.this::showBackgroundSettings);
        }
        @JavascriptInterface public void loadRentalSettings() {
            ui.post(MainActivity.this::loadRentalSettings);
        }
        @JavascriptInterface public void saveRentalSettings(String value) {
            ui.post(() -> sendRentalSettings(payload("type", engine.saveRentalPreset(value) ? "saved" : "error")));
        }
        @JavascriptInterface public void rent(String machineId, long maximumMilli) {
            ui.post(() -> openRental(machineId, maximumMilli));
        }
        @JavascriptInterface public void openMarket() {
            ui.post(() -> {
                try { startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse(OfficialUrls.MARKET))); }
                catch (Exception ex) { engine.showProblem("浏览器暂不可用"); }
            });
        }
    }

    private void startMonitoring(int seconds) {
        if (engine.busy() || !engine.setInterval(seconds)) return;
        if (!engine.loggedIn()) {
            launchLogin(ACTION_START);
            return;
        }
        startWithNotificationPermission();
    }

    private boolean needsNotificationPermission() {
        return Build.VERSION.SDK_INT >= 33 && engine.alertsEnabled()
                && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED;
    }

    private void startWithNotificationPermission() {
        if (!foreground) {
            pendingResumeStart = true;
            return;
        }
        if (needsNotificationPermission() && !askedNotificationPermission) {
            pendingPermissionStart = true;
            askedNotificationPermission = true;
            requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS}, NOTIFICATION_REQUEST);
        } else engine.startMonitoring();
    }

    private void changeNotifications(boolean enabled) {
        engine.changeAlerts(enabled);
        if (enabled && needsNotificationPermission() && !askedNotificationPermission) {
            askedNotificationPermission = true;
            requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS}, NOTIFICATION_REQUEST);
        }
    }

    @Override public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] grantResults) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode != NOTIFICATION_REQUEST) return;
        boolean start = pendingPermissionStart;
        pendingPermissionStart = false;
        engine.refreshNotificationState();
        if (start) startWithNotificationPermission();
    }

    private void showBackgroundSettings() {
        new AlertDialog.Builder(this)
                .setTitle("后台与提醒设置")
                .setMessage("请允许系统通知及锁屏显示。为使锁屏后仍可及时查询，建议在系统电池优化或小米平板的应用电池设置中，将 AutoDL 算力监控设为不受后台省电限制。")
                .setPositiveButton("通知设置", (dialog, which) -> openNotificationSettings())
                .setNeutralButton("电池设置", (dialog, which) -> openBatterySettings())
                .setNegativeButton("关闭", null).show();
    }

    private void openNotificationSettings() {
        try {
            startActivity(new Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, getPackageName()));
        } catch (Exception ex) { openAppSettings(); }
    }

    private void openBatterySettings() {
        try { startActivity(new Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)); }
        catch (Exception ex) { openAppSettings(); }
    }

    private void openAppSettings() {
        try { startActivity(new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:" + getPackageName()))); }
        catch (Exception ex) { engine.showProblem("请在平板的系统设置中允许通知和后台运行。"); }
    }

    private void refreshOnce(int seconds) {
        if (engine.busy() || !engine.setInterval(seconds)) return;
        if (!engine.loggedIn()) {
            launchLogin(ACTION_REFRESH);
            return;
        }
        engine.refreshOnce();
    }

    private void launchLogin(int action) {
        if (engine.busy()) return;
        if (engine.running()) engine.pauseMonitoring();
        pendingLoginAction = action;
        Intent intent = new Intent(this, AutoDlWebActivity.class);
        intent.putExtra(AutoDlWebActivity.MODE, "login");
        startActivityForResult(intent, LOGIN_REQUEST);
    }

    @Override protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode != LOGIN_REQUEST) return;
        int requested = pendingLoginAction;
        pendingLoginAction = ACTION_NONE;
        if (resultCode == RESULT_OK && AppSession.get() != null) {
            engine.adoptLogin(true);
            if (requested == ACTION_START) startWithNotificationPermission();
            else if (requested == ACTION_REFRESH) engine.refreshOnce();
        }
    }

    private void manualAuthorization() {
        if (engine.busy()) return;
        if (engine.running()) engine.pauseMonitoring();
        EditText input = new EditText(this);
        input.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD);
        input.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO);
        input.setSingleLine(true);
        input.setHint("Authorization");
        int padding = Math.round(20 * getResources().getDisplayMetrics().density);
        FrameLayout container = new FrameLayout(this);
        container.setPadding(padding, 0, padding, 0);
        container.addView(input, new FrameLayout.LayoutParams(-1, -2));
        AlertDialog dialog = new AlertDialog.Builder(this).setTitle("手动授权")
                .setMessage("可粘贴在 AutoDL 网页的已登录 API 请求中获取的 authorization 值。")
                .setView(container).setNegativeButton("取消", null).setPositiveButton("使用授权", null).create();
        dialog.setOnShowListener(ignored -> dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(view -> {
            String token = MarketClient.normalizeAuthorization(input.getText().toString());
            if (token == null) {
                input.setError("请填写有效的授权值");
                return;
            }
            AppSession.set(token);
            engine.adoptLogin(false);
            dialog.dismiss();
        }));
        dialog.show();
    }

    private void loadRentalSettings() {
        int request = ++rentalSettingsRequest;
        boolean loading = engine.loggedIn();
        sendRentalSettings(payload("type", "init", "preset", engine.rentalPreset().json(),
                "defaults", RentalPreset.DEFAULT.json(), "loading", loading));
        if (loading) engine.loadRentalImages(images -> {
            if (request == rentalSettingsRequest) sendRentalSettings(payload("type", "catalog", "images", images));
        });
    }

    private void sendRentalSettings(JSONObject message) {
        if (destroyed || !dashboardReady) return;
        dashboard.evaluateJavascript("window.monitor&&window.monitor.rentalSettings(JSON.parse("
                + JSONObject.quote(message.toString()) + "))", null);
    }

    private void openRental(String id, long maximumMilli) {
        Offer offer = engine.findOffer(id, maximumMilli);
        if (offer == null) {
            engine.showProblem("该主机的登录状态、报价或余量已变化，请刷新后重新选择。");
            return;
        }
        Intent intent = new Intent(this, AutoDlWebActivity.class);
        intent.putExtra(AutoDlWebActivity.MODE, AutoDlWebActivity.RENTAL);
        intent.putExtra(AutoDlWebActivity.TARGET, offer.rentalUrl());
        startActivity(intent);
    }

    private void publish() {
        if (!dashboardReady || destroyed) return;
        JSONObject snapshot = engine.snapshot();
        dashboard.evaluateJavascript("window.monitor&&window.monitor.render(JSON.parse("
                + JSONObject.quote(snapshot.toString()) + "))", null);
    }

    @Override protected void onStart() {
        super.onStart();
        engine.observe(observer);
        publish();
    }

    @Override protected void onResume() {
        super.onResume();
        foreground = true;
        engine.refreshNotificationState();
        if (pendingResumeStart) {
            pendingResumeStart = false;
            startWithNotificationPermission();
        }
        ui.removeCallbacks(ticker);
        ui.post(ticker);
    }

    @Override protected void onPause() {
        foreground = false;
        ui.removeCallbacks(ticker);
        super.onPause();
    }

    @Override protected void onStop() {
        engine.removeObserver(observer);
        super.onStop();
    }

    @Override protected void onSaveInstanceState(Bundle outState) {
        outState.putInt("pendingLoginAction", pendingLoginAction);
        outState.putBoolean("askedNotifications", askedNotificationPermission);
        outState.putBoolean("pendingPermissionStart", pendingPermissionStart);
        outState.putBoolean("pendingResumeStart", pendingResumeStart);
        super.onSaveInstanceState(outState);
    }

    @Override protected void onDestroy() {
        destroyed = true;
        engine.removeObserver(observer);
        ui.removeCallbacksAndMessages(null);
        if (dashboard != null) {
            dashboard.removeJavascriptInterface("MonitorNative");
            dashboard.destroy();
        }
        super.onDestroy();
    }
}
