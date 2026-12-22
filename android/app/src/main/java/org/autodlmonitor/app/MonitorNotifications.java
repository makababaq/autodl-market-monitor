package org.autodlmonitor.app;

import android.Manifest;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.graphics.Color;
import android.graphics.drawable.Icon;
import android.media.AudioAttributes;
import android.media.RingtoneManager;
import android.os.Build;

import java.math.BigDecimal;
import java.util.ArrayList;
import java.util.List;

final class MonitorNotifications {
    static final int SERVICE_ID = 7101;
    private static final int ALERT_ID = 7102;
    private static final String STATUS_CHANNEL = "market_monitor";
    private static final String ALERT_CHANNEL = "market_availability";
    private final Context context;
    private final NotificationManager manager;

    MonitorNotifications(Context context) {
        this.context = context.getApplicationContext();
        manager = context.getSystemService(NotificationManager.class);
        NotificationChannel status = new NotificationChannel(STATUS_CHANNEL, "后台监控状态", NotificationManager.IMPORTANCE_LOW);
        status.setDescription("AutoDL 算力监控运行状态，可从通知栏暂停。");
        status.setShowBadge(false);
        manager.createNotificationChannel(status);

        NotificationChannel alert = new NotificationChannel(ALERT_CHANNEL, "可租算力提醒", NotificationManager.IMPORTANCE_HIGH);
        alert.setDescription("出现符合型号、地区和价格条件的算力时提醒。");
        alert.enableVibration(true);
        alert.setLockscreenVisibility(Notification.VISIBILITY_PUBLIC);
        alert.setSound(RingtoneManager.getDefaultUri(RingtoneManager.TYPE_NOTIFICATION),
                new AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_NOTIFICATION).build());
        manager.createNotificationChannel(alert);
    }

    boolean alertsAvailable() {
        if (Build.VERSION.SDK_INT >= 33 && context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
                != PackageManager.PERMISSION_GRANTED) return false;
        NotificationChannel channel = manager.getNotificationChannel(ALERT_CHANNEL);
        return manager.areNotificationsEnabled() && channel != null && channel.getImportance() != NotificationManager.IMPORTANCE_NONE;
    }

    private PendingIntent dashboard() {
        Intent intent = new Intent(context, MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP | Intent.FLAG_ACTIVITY_SINGLE_TOP);
        return PendingIntent.getActivity(context, 7101, intent, PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
    }

    Notification status(String text) {
        Intent pause = new Intent(context, MonitorService.class).setAction(MonitorService.PAUSE);
        PendingIntent pauseIntent = PendingIntent.getService(context, 7103, pause,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        Notification.Builder builder = new Notification.Builder(context, STATUS_CHANNEL)
                .setSmallIcon(R.drawable.ic_notification)
                .setColor(Color.rgb(4, 116, 91))
                .setContentTitle("AutoDL 后台监控中")
                .setContentText(text)
                .setContentIntent(dashboard())
                .setOngoing(true)
                .setOnlyAlertOnce(true)
                .setShowWhen(false)
                .setCategory(Notification.CATEGORY_SERVICE)
                .addAction(new Notification.Action.Builder(Icon.createWithResource(context, R.drawable.ic_notification),
                        "暂停监控", pauseIntent).build());
        if (Build.VERSION.SDK_INT >= 31) builder.setForegroundServiceBehavior(Notification.FOREGROUND_SERVICE_IMMEDIATE);
        return builder.build();
    }

    void updateStatus(String text) {
        if (Build.VERSION.SDK_INT >= 33 && context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
                != PackageManager.PERMISSION_GRANTED) return;
        manager.notify(SERVICE_ID, status(text));
    }

    void available(List<AvailabilityAlerts.Match> matches) {
        if (matches.isEmpty() || !alertsAvailable()) return;
        List<AvailabilityAlerts.Match> sorted = new ArrayList<>(matches);
        sorted.sort((a, b) -> {
            long priceA = a.hourlyMilli == null ? Long.MAX_VALUE : a.hourlyMilli;
            long priceB = b.hourlyMilli == null ? Long.MAX_VALUE : b.hourlyMilli;
            int priceOrder = Long.compare(priceA, priceB);
            return priceOrder != 0 ? priceOrder : Long.compare(b.idle, a.idle);
        });
        String title = sorted.size() == 1 ? "发现可租算力" : "发现 " + sorted.size() + " 项可租算力";
        Notification.InboxStyle style = new Notification.InboxStyle().setBigContentTitle(title);
        for (int i = 0; i < Math.min(5, sorted.size()); i++) style.addLine(line(sorted.get(i)));
        if (sorted.size() > 5) style.setSummaryText("打开应用查看全部余量");
        post(new Notification.Builder(context, ALERT_CHANNEL).setSmallIcon(R.drawable.ic_notification)
                .setColor(Color.rgb(4, 116, 91)).setContentTitle(title).setContentText(line(sorted.get(0)))
                .setStyle(style).setContentIntent(dashboard()).setAutoCancel(true).setShowWhen(true)
                .setVisibility(Notification.VISIBILITY_PUBLIC).setCategory(Notification.CATEGORY_EVENT).build());
    }

    void stopped(String title, String message) {
        if (!alertsAvailable()) return;
        post(new Notification.Builder(context, ALERT_CHANNEL).setSmallIcon(R.drawable.ic_notification)
                .setContentTitle(title).setContentText(message).setStyle(new Notification.BigTextStyle().bigText(message))
                .setContentIntent(dashboard()).setAutoCancel(true).setCategory(Notification.CATEGORY_STATUS).build());
    }

    void clearAlert() { manager.cancel(ALERT_ID); }

    private void post(Notification notification) {
        if (Build.VERSION.SDK_INT >= 33 && context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
                != PackageManager.PERMISSION_GRANTED) return;
        try { manager.notify(ALERT_ID, notification); }
        catch (SecurityException ignored) { /* The user may turn notifications off during a query. */ }
    }

    private static String line(AvailabilityAlerts.Match match) {
        String unit = MarketData.isCpu(match.model) ? "单元" : "张";
        String price = match.hourlyMilli == null ? "报价待确认"
                : "¥" + BigDecimal.valueOf(match.hourlyMilli, 3).stripTrailingZeros().toPlainString() + "/时";
        return match.model + " · " + match.region + " · " + match.idle + unit + " · " + price;
    }
}
