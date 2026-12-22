package org.autodlmonitor.app;

import android.app.Service;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.os.Build;
import android.os.IBinder;
import android.os.PowerManager;

public final class MonitorService extends Service {
    static final String START = "org.autodlmonitor.action.START";
    static final String PAUSE = "org.autodlmonitor.action.PAUSE";
    private static final long WAKE_LOCK_LEASE = 30 * 60 * 1000L;
    private MonitorEngine engine;
    private PowerManager.WakeLock wakeLock;
    private boolean foreground;
    private String lastStatus;

    @Override public void onCreate() {
        super.onCreate();
        engine = MonitorEngine.get(this);
    }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent != null && PAUSE.equals(intent.getAction())) {
            engine.pauseMonitoring();
            finishMonitoring();
            return START_NOT_STICKY;
        }

        try {
            lastStatus = engine.serviceStatus();
            if (!foreground) {
                if (Build.VERSION.SDK_INT >= 34) {
                    startForeground(MonitorNotifications.SERVICE_ID, engine.notifications().status(lastStatus),
                            ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE);
                } else if (Build.VERSION.SDK_INT >= 29) {
                    startForeground(MonitorNotifications.SERVICE_ID, engine.notifications().status(lastStatus),
                            ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC);
                } else {
                    startForeground(MonitorNotifications.SERVICE_ID, engine.notifications().status(lastStatus));
                }
                foreground = true;
            }
            acquireWakeLock();
            if (engine.attachService(this, intent == null)) return START_STICKY;
        } catch (RuntimeException ex) {
            engine.serviceFailed("无法启动后台监控，请打开应用后重试。");
        }
        finishMonitoring();
        return START_NOT_STICKY;
    }

    private void acquireWakeLock() {
        if (wakeLock == null) {
            PowerManager power = getSystemService(PowerManager.class);
            wakeLock = power.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "AutoDLMonitor:market");
            wakeLock.setReferenceCounted(false);
        }
        wakeLock.acquire(WAKE_LOCK_LEASE);
    }

    void updateStatus() {
        if (!foreground) return;
        // Each poll renews the lease; a stalled service cannot hold the CPU indefinitely.
        acquireWakeLock();
        String text = engine.serviceStatus();
        if (text.equals(lastStatus)) return;
        lastStatus = text;
        try { engine.notifications().updateStatus(text); }
        catch (SecurityException ignored) {}
    }

    void finishMonitoring() {
        releaseWakeLock();
        if (foreground) {
            foreground = false;
            stopForeground(STOP_FOREGROUND_REMOVE);
        }
        stopSelf();
    }

    private void releaseWakeLock() {
        if (wakeLock != null && wakeLock.isHeld()) wakeLock.release();
    }

    @Override public void onTimeout(int startId, int fgsType) {
        engine.serviceFailed("系统已结束后台监控，请打开应用后重新开始。");
        finishMonitoring();
    }

    @Override public void onDestroy() {
        releaseWakeLock();
        engine.detachService(this);
        super.onDestroy();
    }

    @Override public IBinder onBind(Intent intent) { return null; }
}
