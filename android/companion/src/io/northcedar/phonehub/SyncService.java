package io.northcedar.phonehub;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Intent;
import android.os.IBinder;
import java.io.IOException;
import java.security.GeneralSecurityException;
import javax.net.ssl.SSLSocket;

public final class SyncService extends Service {
    private static final String CHANNEL = "hotspot_sync";
    private static volatile boolean running;
    private boolean closing;
    private SSLSocket lease;

    static boolean isRunning() { return running; }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        if (running) return START_NOT_STICKY;
        startForeground(1, notification());
        running = true;
        new Thread(this::useLease, "PhoneHub sync owner").start();
        return START_NOT_STICKY;
    }

    private Notification notification() {
        NotificationManager notifications = getSystemService(NotificationManager.class);
        notifications.createNotificationChannel(new NotificationChannel(CHANNEL, "热点同步", NotificationManager.IMPORTANCE_LOW));
        PendingIntent open = PendingIntent.getActivity(this, 0, new Intent(this, MainActivity.class)
            .addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP), PendingIntent.FLAG_IMMUTABLE);
        return new Notification.Builder(this, CHANNEL)
            .setSmallIcon(android.R.drawable.stat_notify_sync)
            .setContentTitle("手机互通已启用")
            .setContentText("通过手机热点连接电脑")
            .setContentIntent(open)
            .setOngoing(true)
            .build();
    }

    private void useLease() {
        try (SSLSocket connection = PanelClient.openLease(this)) {
            synchronized (this) {
                if (closing) return;
                lease = connection;
            }
            connection.getInputStream().read();
        } catch (IOException | GeneralSecurityException ignored) {
            // A missing controller leaves the panel in its recovery state.
        } finally {
            synchronized (this) {
                if (!closing) stopSelf();
            }
        }
    }

    @Override public void onDestroy() {
        SSLSocket current;
        synchronized (this) {
            closing = true;
            current = lease;
            lease = null;
        }
        if (current != null) {
            try { current.close(); } catch (IOException ignored) {}
        }
        running = false;
        super.onDestroy();
    }

    @Override public IBinder onBind(Intent intent) { return null; }
}
