// SPDX-License-Identifier: AGPL-3.0-only
// CouchSubs'tan uyarlanmıştır (AGPL-3.0, github.com/yorulmazsinan/couchsubs, tv-android/).
package com.gametranslator.tv;

import android.Manifest;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.Service;
import android.content.ActivityNotFoundException;
import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.content.pm.ServiceInfo;
import android.graphics.PixelFormat;
import android.graphics.drawable.GradientDrawable;
import android.media.tv.TvContract;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.provider.Settings;
import android.util.Log;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.WindowManager;
import android.widget.TextView;

/**
 * Katman modu: HDMI'yı TV kendi giriş ekranında gösterir, altyazı onun üstündeki şeffaf bir pencerede durur.
 * Bazı TV'lerde (TCL ve diğer bazı Android TV / Google TV'ler) uygulamanın içindeki TvView'de görüntü siyah kalıyor;
 * TV HDMI'yı kendisi çizdiğinde bu sorun olmaz. "Diğer uygulamaların üzerinde göster" izni gerekir (bilgisayar ya da telefon
 * TV uygulamasını ADB ile kurarken verir; TV'nin ayarlarından da açılabilir).
 *
 * Pencere odak ve dokunma almaz: kumanda TV'de ve oyunda normal çalışır, GameTranslator'ın kumanda tuşları bu modda yoktur.
 * Altyazıyı uygulama içindeki modla aynı sayfa çizer (TvPage), olaylar yine bilgisayardan SSE ile gelir.
 * Kapatmak için GameTranslator yeniden açılır.
 */
public class OverlayService extends Service implements TvPage.Host {
    private static final String TAG = "GameTranslatorOverlay";
    private static final String EXTRA_PARAMS = "params";
    /** Katman açılınca üstte kısa süre gösterilecek açıklama (ör. TV girişi kumandadan seçilmeli). */
    private static final String EXTRA_NOTICE = "notice";
    /** Açıklama kutusu bu kadar ekranda kalır; uzun metinlerde biraz daha (okuma süresi). */
    private static final long NOTICE_MIN_MS = 8_000;
    private static final long NOTICE_MAX_MS = 20_000;
    private static final String CHANNEL = "overlay";
    private static final int NOTIFICATION_ID = 1;
    /** Sayfa açılışta önce kayıtlı girişi, hemen ardından bulduğu konsolu ister; TV iki kez giriş değiştirmesin. */
    private static final long INPUT_SETTLE_MS = 500;

    /** Servis çalışıyor mu; MainActivity yeniden açıldığında katmanı kapatmak için bakar. */
    static volatile boolean running;

    private final Handler ui = new Handler(Looper.getMainLooper());
    private WindowManager windows;
    private TvPage page;
    /** TV'nin en son geçirildiği giriş (0: henüz geçilmedi). */
    private int tunedPort;
    private int pendingPort;
    private final Runnable switchInput = () -> switchInput(pendingPort);
    /** Üstteki açıklama kutusu (ayrı küçük katman penceresi); yoksa null. */
    private TextView noticeView;
    private final Runnable hideNotice = this::hideNotice;

    /**
     * Servisi başlatır; başlatılamadıysa false döner ve çağıran uygulama içinde kalır. Android 12+ arka plandan ön plan
     * servisi başlatmayı kısıtlar (ForegroundServiceStartNotAllowedException), bazı TV'ler SecurityException atar;
     * eskiden bu istisna uygulamayı kapatırdı.
     */
    static boolean start(Context context, String params) {
        return start(context, params, null);
    }

    /**
     * notice: katman açılınca üstte gösterilecek açıklama, yoksa null. Toast kullanılmaz: uygulama ekranı hemen kapandığı
     * için Android 13+ TV'lerde arka plandaki uygulamanın toast'u bastırılıyordu ve kullanıcı ne olduğunu göremiyordu.
     */
    static boolean start(Context context, String params, String notice) {
        Intent intent = new Intent(context, OverlayService.class).putExtra(EXTRA_PARAMS, params == null ? "" : params);
        if (notice != null) intent.putExtra(EXTRA_NOTICE, notice);
        try {
            ComponentName started = Build.VERSION.SDK_INT >= Build.VERSION_CODES.O
                    ? context.startForegroundService(intent)
                    : context.startService(intent);
            // Servis bildirimde yoksa null döner.
            return started != null;
        } catch (RuntimeException e) {
            Log.w(TAG, "overlay service could not start", e);
            return false;
        }
    }

    static boolean canDrawOverlays(Context context) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) {
            return Settings.canDrawOverlays(context);
        }
        return context.checkCallingOrSelfPermission(Manifest.permission.SYSTEM_ALERT_WINDOW)
                == PackageManager.PERMISSION_GRANTED;
    }

    static void stop(Context context) {
        context.stopService(new Intent(context, OverlayService.class));
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        if (!goForeground()) {
            // TV ön plan servisine izin vermedi: katman açılamaz, uygulama içi moda dönülür ve nedeni söylenir.
            stopSelf();
            if (page == null) openApp(DisplayMode.FAILED_FOREGROUND);
            return START_NOT_STICKY;
        }
        String params = intent == null ? null : intent.getStringExtra(EXTRA_PARAMS);
        if (page == null) {
            if (!canDrawOverlays(this)) {
                // İzin geri alınmış: uygulama içi moda dönülür, iznin nasıl verileceği gösterilir.
                stopSelf();
                openApp(DisplayMode.FAILED_PERMISSION);
                return START_NOT_STICKY;
            }
            if (!showWindow(params == null ? "" : params)) {
                // İzin var ama TV katman penceresini açtırmadı (BadTokenException ya da benzeri).
                stopSelf();
                openApp(DisplayMode.FAILED_WINDOW);
                return START_NOT_STICKY;
            }
            running = true;
        } else if (params != null && !params.isEmpty()) {
            // GameTranslator yeni adresle yeniden başlatıldı; TV başka bir uygulamaya geçmiş olabilir, giriş yeniden açılır.
            tunedPort = 0;
            page.relaunch(params);
        }
        String notice = intent == null ? null : intent.getStringExtra(EXTRA_NOTICE);
        if (notice != null && !notice.isEmpty()) notice(notice);
        return START_NOT_STICKY;
    }

    private boolean showWindow(String params) {
        windows = (WindowManager) getSystemService(WINDOW_SERVICE);
        page = new TvPage(this, this, params, true);
        int type = Build.VERSION.SDK_INT >= Build.VERSION_CODES.O
                ? WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY
                : WindowManager.LayoutParams.TYPE_PHONE;
        WindowManager.LayoutParams layout = new WindowManager.LayoutParams(
                WindowManager.LayoutParams.MATCH_PARENT,
                WindowManager.LayoutParams.MATCH_PARENT,
                type,
                windowFlags(),
                PixelFormat.TRANSLUCENT);
        // Katman da TV'den "en az görüntü işleme" ister (Android 11+); TV destekliyorsa oyun moduna geçer.
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            try {
                layout.preferMinimalPostProcessing = true;
            } catch (RuntimeException ignored) {
            }
        }
        try {
            windows.addView(page.webView, layout);
        } catch (RuntimeException e) {
            Log.w(TAG, "overlay window could not be added", e);
            page.destroy();
            page = null;
            return false;
        }
        page.load();
        return true;
    }

    /**
     * Katman penceresi odak almaz: kumanda tuşları TV'ye ve oyuna gider. Android 12+ dokunmayı geçiren (FLAG_NOT_TOUCHABLE)
     * başka uygulama penceresini en çok %80 opak çizer; altyazı ve "İngilizce altyazının üstünü ört" zemini saydamlaşıp
     * İngilizce yazı altından görünüyordu. TV'de dokunmatik ekran yok, bu yüzden orada bayrak konmaz.
     */
    private static int windowFlags() {
        int flags = WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE
                | WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN
                | WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS;
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.S) flags |= WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE;
        return flags;
    }

    /** Üstte ortada kısa bir açıklama kutusu gösterir (katman penceresinin üstünde, ayrı küçük pencere). */
    private void notice(String text) {
        if (windows == null) return;
        hideNotice();
        float scale = Math.max(getResources().getDisplayMetrics().widthPixels,
                getResources().getDisplayMetrics().heightPixels) / 1920f;
        TextView view = new TextView(this);
        view.setText(text);
        view.setTextColor(0xFFF3EEE4);
        view.setTextSize(TypedValue.COMPLEX_UNIT_PX, 30 * scale);
        int pad = Math.round(28 * scale);
        view.setPadding(pad, pad, pad, pad);
        GradientDrawable background = new GradientDrawable();
        background.setColor(0xE61C1E23);
        background.setCornerRadius(16 * scale);
        view.setBackground(background);
        int type = Build.VERSION.SDK_INT >= Build.VERSION_CODES.O
                ? WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY
                : WindowManager.LayoutParams.TYPE_PHONE;
        WindowManager.LayoutParams layout = new WindowManager.LayoutParams(
                Math.round(1400 * scale), WindowManager.LayoutParams.WRAP_CONTENT, type, windowFlags(),
                PixelFormat.TRANSLUCENT);
        layout.gravity = Gravity.TOP | Gravity.CENTER_HORIZONTAL;
        layout.y = Math.round(60 * scale);
        try {
            windows.addView(view, layout);
        } catch (RuntimeException e) {
            Log.w(TAG, "overlay notice could not be added", e);
            return;
        }
        noticeView = view;
        long visible = Math.max(NOTICE_MIN_MS, Math.min(NOTICE_MAX_MS, text.length() * 60L));
        ui.postDelayed(hideNotice, visible);
    }

    private void hideNotice() {
        ui.removeCallbacks(hideNotice);
        if (noticeView == null) return;
        try { windows.removeView(noticeView); } catch (RuntimeException ignored) { /* pencere zaten yok */ }
        noticeView = null;
    }

    /** TV'yi kendi HDMI giriş ekranına geçirir; altyazı penceresi üstte kalır. */
    @Override
    public void showHdmi(int port) {
        if (page == null) return;
        if (port == tunedPort) {
            page.status("ready");
            return;
        }
        pendingPort = port;
        ui.removeCallbacks(switchInput);
        ui.postDelayed(switchInput, INPUT_SETTLE_MS);
    }

    private void switchInput(int port) {
        if (page == null) return;
        String id = HdmiInputs.idForPort(this, port);
        if (id == null) {
            // TV girişlerini uygulamalara açmıyor (#275): girişe biz geçemiyoruz, kullanıcı kumandadan geçer; altyazı
            // yine görüntünün üstünde çıkar. Eskiden yalnız "kaynak desteklenmiyor" yazıyordu.
            tunedPort = port;
            page.status("sourceError");
            if (noticeView == null) notice(getString(R.string.overlay_choose_input, port));
            return;
        }
        Intent view = new Intent(Intent.ACTION_VIEW, TvContract.buildChannelUriForPassthroughInput(id))
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
        try {
            startActivity(view);
            tunedPort = port;
            page.status("ready");
        } catch (ActivityNotFoundException | SecurityException e) {
            // TV bu yolla girişe geçemiyor: kullanıcı girişi kumandadan seçer, altyazı yine üstte görünür.
            tunedPort = port;
            page.status("sourceError");
            if (noticeView == null) notice(getString(R.string.overlay_choose_input, port));
        }
    }

    @Override
    public void exit() { stopSelf(); }

    /** Bilgisayarda "Uygulama içinde" seçildi: katman kapanır, GameTranslator öne gelir. */
    @Override
    public void displayModeChanged(String mode) {
        if (!DisplayMode.IN_APP.equals(mode)) return;
        stopSelf();
        openApp(null);
    }

    /** GameTranslator'ı öne getirir; failure doluysa katman açılamamıştır: ekran nedenini söyler, yeniden katmana geçmez. */
    private void openApp(String failure) {
        Intent open = new Intent(this, MainActivity.class)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                .putExtra(MainActivity.EXTRA_FROM_OVERLAY, true);
        if (failure != null) open.putExtra(MainActivity.EXTRA_OVERLAY_FAILED, failure);
        try {
            startActivity(open);
        } catch (RuntimeException ignored) {
            // Arka plandan açılamadı; kullanıcı GameTranslator'ı kendisi açar.
        }
    }

    /** Ön plan servisine geçer (Android 14'te tür zorunlu: specialUse). TV izin vermezse false döner, uygulama kapanmaz. */
    private boolean goForeground() {
        NotificationManager notifications = (NotificationManager) getSystemService(NOTIFICATION_SERVICE);
        Notification.Builder builder;
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            notifications.createNotificationChannel(
                    new NotificationChannel(CHANNEL, "GameTranslator", NotificationManager.IMPORTANCE_LOW));
            builder = new Notification.Builder(this, CHANNEL);
        } else {
            builder = new Notification.Builder(this);
        }
        Notification notification = builder
                .setSmallIcon(R.mipmap.icon)
                .setContentTitle("GameTranslator")
                .setContentText(getString(R.string.overlay_running))
                .setOngoing(true)
                .build();
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
                startForeground(NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE);
            } else {
                startForeground(NOTIFICATION_ID, notification);
            }
            return true;
        } catch (RuntimeException e) {
            Log.w(TAG, "overlay service could not go foreground", e);
            return false;
        }
    }

    @Override
    public void onDestroy() {
        running = false;
        hideNotice();
        ui.removeCallbacksAndMessages(null);
        if (page != null) {
            try { windows.removeView(page.webView); } catch (RuntimeException ignored) { /* pencere zaten yok */ }
            page.destroy();
            page = null;
        }
        super.onDestroy();
    }

    @Override
    public IBinder onBind(Intent intent) { return null; }
}
