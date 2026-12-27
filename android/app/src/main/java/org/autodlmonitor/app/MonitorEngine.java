package org.autodlmonitor.app;

import static org.autodlmonitor.app.MarketClient.payload;
import static org.autodlmonitor.app.MarketData.*;

import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.os.Handler;
import android.os.Looper;
import android.os.PowerManager;
import android.os.SystemClock;

import org.json.JSONArray;
import org.json.JSONObject;

import java.util.ArrayList;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Set;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.function.Consumer;

final class MonitorEngine {
    static MonitorEngine get(Context context) {
        return ((AutoDlApplication) context.getApplicationContext()).monitorEngine();
    }

    private final Context context;
    private final SharedPreferences settings;
    private final MonitorNotifications notifications;
    private final SessionVault vault;
    private final Handler handler = new Handler(Looper.getMainLooper());
    private final ExecutorService executor = Executors.newSingleThreadExecutor();
    private final MarketClient client = new MarketClient();
    private final MonitorState marketState = new MonitorState();
    private final AvailabilityAlerts alertTracker = new AvailabilityAlerts();
    private final Set<Runnable> observers = new LinkedHashSet<>();
    private final Runnable scheduledPoll = this::pollNow;

    private Catalog catalog;
    private long catalogTime;
    private Future<?> pollTask;
    private MonitorService service;
    private MonitorFilter filter;
    private boolean running;
    private boolean busy;
    private boolean remember;
    private boolean sessionSaved;
    private boolean authorizationVerified;
    private boolean loginExpired;
    private boolean alertsEnabled;
    private boolean lastAlertsAvailable;
    private int generation;
    private int interval;
    private long nextPoll = Long.MAX_VALUE;
    private String statusText = "等待开始";
    private String problem = "";
    private String sessionMessage = "";

    MonitorEngine(Context context) {
        this.context = context;
        settings = context.getSharedPreferences("monitor_settings", Context.MODE_PRIVATE);
        remember = settings.getBoolean("remember", true);
        alertsEnabled = settings.getBoolean("alerts_enabled", true);
        filter = MonitorFilter.fromJson(settings.getString("filters", "{}"));
        interval = Math.max(15, Math.min(600, settings.getInt("interval", 30)));
        vault = new SessionVault(context);
        notifications = new MonitorNotifications(context);
        lastAlertsAvailable = notifications.alertsAvailable();

        String restored = remember ? vault.load() : null;
        if (!remember) vault.clear();
        if (AppSession.get() == null) AppSession.set(restored);
        sessionSaved = restored != null && restored.equals(AppSession.get());
        if (sessionSaved) statusText = "已恢复登录，等待开始";
        if (AppSession.get() == null) AutoDlWebActivity.clearBrowserSession();
    }

    void observe(Runnable observer) { observers.add(observer); }
    void removeObserver(Runnable observer) { observers.remove(observer); }
    boolean loggedIn() { return AppSession.get() != null; }
    boolean running() { return running; }
    boolean busy() { return busy; }
    boolean alertsEnabled() { return alertsEnabled; }
    MonitorNotifications notifications() { return notifications; }

    RentalPreset rentalPreset() {
        RentalPreset saved = RentalPreset.parse(settings.getString("rental_preset", null));
        return saved == null ? RentalPreset.DEFAULT : saved;
    }

    boolean saveRentalPreset(String value) {
        RentalPreset preset = RentalPreset.parse(value);
        if (preset == null || !settings.edit().putString("rental_preset", preset.json().toString()).commit()) return false;
        publish();
        return true;
    }

    void loadRentalImages(Consumer<JSONArray> result) {
        String authorization = AppSession.get();
        if (authorization == null) return;
        executor.submit(() -> {
            JSONArray images = null;
            try { images = client.getRentalImages(authorization); }
            catch (MarketClient.MarketException ignored) {}
            catch (InterruptedException ex) { Thread.currentThread().interrupt(); return; }
            final JSONArray catalog = images;
            handler.post(() -> result.accept(catalog));
        });
    }

    boolean setInterval(int seconds) {
        if (seconds < 15 || seconds > 600) {
            problem = "刷新间隔请填写 15–600 秒";
            publish();
            return false;
        }
        if (interval != seconds) {
            interval = seconds;
            settings.edit().putInt("interval", interval).apply();
        }
        return true;
    }

    void setFilter(MonitorFilter next) {
        if (!filter.sameAlertCriteria(next)) {
            alertTracker.reset();
            notifications.clearAlert();
        }
        filter = next;
        settings.edit().putString("filters", filter.json().toString()).apply();
    }

    void changeAlerts(boolean enabled) {
        if (alertsEnabled != enabled) {
            alertsEnabled = enabled;
            settings.edit().putBoolean("alerts_enabled", enabled).apply();
            alertTracker.reset();
            notifications.clearAlert();
        }
        refreshNotificationState();
    }

    private boolean maySendAlerts() {
        boolean allowed = notifications.alertsAvailable();
        if (lastAlertsAvailable != allowed) {
            lastAlertsAvailable = allowed;
            alertTracker.reset();
        }
        return alertsEnabled && allowed;
    }

    void refreshNotificationState() {
        maySendAlerts();
        if (running && !busy && nextPoll != Long.MAX_VALUE && SystemClock.elapsedRealtime() >= nextPoll) pollNow();
        else publish();
    }

    void startMonitoring() {
        if (busy || running || !loggedIn()) return;
        running = true;
        alertTracker.reset();
        notifications.clearAlert();
        statusText = "正在启动后台监控…";
        problem = "";
        // Record the user-started session before the service can be restarted by Android.
        settings.edit().putBoolean("active", true).commit();
        try {
            context.startForegroundService(new Intent(context, MonitorService.class).setAction(MonitorService.START));
        } catch (RuntimeException ex) {
            serviceFailed("无法启动后台监控，请在应用打开时重试。");
            return;
        }
        publish();
    }

    boolean attachService(MonitorService next, boolean restarting) {
        if (restarting && !running && settings.getBoolean("active", false)) {
            if (!loggedIn()) {
                serviceFailed("本机登录已失效，请重新登录后开始监控。");
                return false;
            }
            running = true;
            statusText = "已恢复后台监控";
            alertTracker.reset();
        }
        if (!running) return false;
        boolean newService = service != next;
        service = next;
        if (newService && !busy) pollNow();
        else publish();
        return true;
    }

    void detachService(MonitorService removed) {
        if (service != removed) return;
        service = null;
        if (running) serviceFailed("后台监控已结束，请重新开始。");
    }

    void serviceFailed(String message) {
        stopPolling();
        statusText = "后台监控已停止";
        problem = message;
        if (maySendAlerts()) notifications.stopped("AutoDL 监控已停止", message);
        publish();
    }

    String serviceStatus() {
        String value = problem.isEmpty() ? statusText : problem;
        return value + " · 间隔 " + interval + " 秒";
    }

    void refreshOnce() {
        if (busy || !loggedIn()) return;
        pollNow();
    }

    void pauseMonitoring() {
        stopPolling();
        problem = "";
        statusText = "已暂停";
        publish();
    }

    private void stopPolling() {
        running = false;
        busy = false;
        nextPoll = Long.MAX_VALUE;
        generation++;
        handler.removeCallbacks(scheduledPoll);
        if (pollTask != null) pollTask.cancel(true);
        pollTask = null;
        marketState.invalidate();
        alertTracker.reset();
        notifications.clearAlert();
        // A paused monitor must stay paused even if Android recreates the service.
        settings.edit().putBoolean("active", false).commit();
        MonitorService old = service;
        service = null;
        if (old != null) old.finishMonitoring();
    }

    void adoptLogin(boolean verified) {
        vault.clear();
        sessionSaved = false;
        authorizationVerified = verified;
        loginExpired = false;
        marketState.clear();
        alertTracker.reset();
        sessionMessage = "";
        problem = "";
        statusText = verified ? "已登录，等待开始" : "授权待验证";
        saveCurrentLogin();
        publish();
    }

    void changeRemember(boolean enabled) {
        remember = enabled;
        settings.edit().putBoolean("remember", enabled).apply();
        if (!remember) {
            vault.clear();
            sessionSaved = false;
            sessionMessage = "";
        } else saveCurrentLogin();
        publish();
    }

    private void saveCurrentLogin() {
        if (!remember || !authorizationVerified || !loggedIn() || sessionSaved) return;
        sessionSaved = vault.save(AppSession.get());
        sessionMessage = sessionSaved ? "" : "当前登录可用，本机暂时无法保存登录状态。";
    }

    void logoutAccount() {
        stopPolling();
        AppSession.clear();
        vault.clear();
        AutoDlWebActivity.clearBrowserSession();
        marketState.clear();
        sessionSaved = false;
        authorizationVerified = false;
        loginExpired = false;
        sessionMessage = "";
        problem = "";
        statusText = "已退出本机登录";
        publish();
    }

    Offer findOffer(String id, long maximumMilli) {
        return loggedIn() ? marketState.findCurrentOffer(id, Math.max(0, maximumMilli)) : null;
    }

    void showProblem(String message) {
        problem = message;
        publish();
    }

    private void pollNow() {
        handler.removeCallbacks(scheduledPoll);
        String authorization = AppSession.get();
        if (busy || authorization == null) return;
        final int request = ++generation;
        final Catalog cached = catalog != null && SystemClock.elapsedRealtime() - catalogTime < 15 * 60 * 1000L
                ? catalog : null;
        if (marketState.lastSuccess() > 0 && System.currentTimeMillis() - marketState.lastSuccess()
                > (interval + 120L) * 1000L) marketState.invalidate();
        busy = true;
        nextPoll = Long.MAX_VALUE;
        statusText = "正在查询库存和报价…";
        problem = "";
        publish();
        pollTask = executor.submit(() -> {
            try {
                Catalog loaded = cached == null ? client.getCatalog() : cached;
                List<RegionPoll> results = client.poll(loaded, authorization);
                handler.post(() -> complete(request, loaded, cached == null, results));
            } catch (InterruptedException ex) {
                Thread.currentThread().interrupt();
            } catch (MarketClient.MarketException ex) {
                handler.post(() -> failed(request, ex));
            } catch (Exception ex) {
                handler.post(() -> failed(request, new MarketClient.MarketException(
                        MarketClient.Failure.RESPONSE, "查询遇到异常，稍后自动重试")));
            }
        });
    }

    private void scheduleNext(int seconds) {
        handler.removeCallbacks(scheduledPoll);
        if (running) {
            nextPoll = SystemClock.elapsedRealtime() + seconds * 1000L;
            handler.postDelayed(scheduledPoll, seconds * 1000L);
        } else nextPoll = Long.MAX_VALUE;
    }

    private void complete(int request, Catalog loaded, boolean refreshedCatalog, List<RegionPoll> results) {
        if (request != generation) return;
        busy = false;
        pollTask = null;
        catalog = loaded;
        if (refreshedCatalog) catalogTime = SystemClock.elapsedRealtime();
        marketState.apply(results);
        int count = marketState.countCurrent();
        statusText = "已更新 " + count + "/" + catalog.regions.size() + " 个地区";
        if (count > 0) {
            authorizationVerified = true;
            saveCurrentLogin();
        }
        if (running && maySendAlerts()) notifications.available(alertTracker.update(results, filter));
        scheduleNext(Math.max(interval, count == 0 ? 60 : 0));
        publish();
    }

    private void failed(int request, MarketClient.MarketException error) {
        if (request != generation) return;
        busy = false;
        pollTask = null;
        marketState.invalidate();
        problem = error.getMessage();
        statusText = "本次查询失败";
        if (error.failure == MarketClient.Failure.AUTHORIZATION) {
            boolean wasRunning = running;
            stopPolling();
            AppSession.clear();
            vault.clear();
            AutoDlWebActivity.clearBrowserSession();
            loginExpired = true;
            sessionSaved = false;
            authorizationVerified = false;
            statusText = "需要重新登录";
            if (wasRunning && maySendAlerts()) notifications.stopped("AutoDL 登录已过期", "请打开应用重新登录后继续监控。");
        }
        scheduleNext(Math.max(interval, Math.max(60, error.retrySeconds)));
        publish();
    }

    long secondsUntilNext() {
        return !running || busy || nextPoll == Long.MAX_VALUE ? -1
                : Math.max(0, (nextPoll - SystemClock.elapsedRealtime() + 999) / 1000L);
    }

    JSONObject snapshot() {
        boolean loggedIn = loggedIn();
        String account = loggedIn ? (authorizationVerified ? (sessionSaved ? "已登录 · 已记住" : "已登录")
                : (sessionSaved ? "已恢复登录 · 待验证" : "授权待验证")) : (loginExpired ? "登录已过期" : "未登录");
        String hint = !sessionMessage.isEmpty() ? sessionMessage : !remember ? "登录状态仅在本次运行有效。"
                : sessionSaved ? "登录状态已加密保存在本机。" : "通过 AutoDL 官方页面登录。";
        PowerManager power = context.getSystemService(PowerManager.class);
        boolean batteryExempt = power != null && power.isIgnoringBatteryOptimizations(context.getPackageName());
        JSONObject snapshot = marketState.json(catalog);
        try {
            snapshot.put("account", payload("loggedIn", loggedIn, "text", account, "hint", hint,
                    "remember", remember, "expired", loginExpired));
            snapshot.put("monitor", payload("running", running, "busy", busy, "status", statusText,
                    "problem", problem, "interval", interval, "next", secondsUntilNext(), "background", service != null));
            snapshot.put("filters", filter.json());
            snapshot.put("rentalSummary", rentalPreset().description());
            snapshot.put("notifications", payload("enabled", alertsEnabled, "available", notifications.alertsAvailable(),
                    "batteryExempt", batteryExempt));
        } catch (Exception ignored) {}
        return snapshot;
    }

    private void publish() {
        for (Runnable observer : new ArrayList<>(observers)) observer.run();
        if (service != null) service.updateStatus();
    }
}
