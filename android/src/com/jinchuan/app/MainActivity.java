package com.jinchuan.app;

import android.Manifest;
import android.app.*;
import android.content.*;
import android.content.pm.PackageManager;
import android.database.Cursor;
import android.graphics.*;
import android.graphics.drawable.GradientDrawable;
import android.hardware.Camera;
import android.net.Uri;
import android.os.*;
import android.provider.MediaStore;
import android.provider.OpenableColumns;
import android.view.*;
import android.widget.*;
import org.json.*;
import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.security.*;
import java.security.cert.X509Certificate;
import java.util.*;
import java.util.concurrent.*;
import javax.net.ssl.*;
import com.google.zxing.*;
import com.google.zxing.common.HybridBinarizer;

public class MainActivity extends Activity implements SurfaceHolder.Callback {
    // Apple iOS 18 system palette
    static final int BG = Color.rgb(245, 245, 247);
    static final int SURFACE = Color.WHITE;
    static final int SOFT = Color.rgb(242, 242, 247);
    static final int HAIRLINE = Color.rgb(229, 229, 234);
    static final int BLUE = Color.rgb(0, 122, 255);
    static final int BLUE_SOFT = Color.rgb(235, 244, 255);
    static final int BUBBLE_PEER = Color.rgb(233, 233, 235);
    static final int INK = Color.rgb(29, 29, 31);
    static final int MUTED = Color.rgb(134, 134, 139);
    static final int GREEN = Color.rgb(52, 199, 89);
    static final int GREEN_SOFT = Color.rgb(232, 248, 237);
    static final int RED = Color.rgb(255, 59, 48);
    static final int RED_SOFT = Color.rgb(255, 238, 237);
    static final int AMBER = Color.rgb(255, 149, 0);
    static final int DISCOVERY_PORT = 47863;
    static final String PREFS = "jinchuan_trust_v2";

    final ExecutorService apiPool = Executors.newSingleThreadExecutor();
    final ExecutorService transferPool = Executors.newSingleThreadExecutor();
    final ExecutorService previewPool = Executors.newFixedThreadPool(2);
    final Handler ui = new Handler(Looper.getMainLooper());

    LinearLayout root, timeline, progressBarBox;
    ScrollView scroll;
    EditText editor;
    TextView status, progressText;
    View statusDotView;
    ProgressBar transferProgress;
    Button send, attach, cancelTransferBtn;

    String base = "", pin = "", cookie = "", lastKey = "", pendingText = "", pendingId = "";
    String computerName = "电脑";
    String fileToSave, fileNameToSave, textToSave;
    volatile byte[] e2eeKey = null;
    volatile boolean paired = false, polling = false, stopped = false, sendingMsg = false;
    volatile boolean transferring = false, cancelTransfer = false;
    volatile boolean reconnecting = false;
    volatile boolean inSplash = false;

    Camera camera;
    SurfaceView preview;
    volatile boolean decoding = false;
    volatile boolean scanning = false;
    long lastFrame;

    final LinkedHashMap<String, View> visibleMessages = new LinkedHashMap<>();
    final HashSet<String> previewRequested = new HashSet<>();
    final ArrayList<JSONObject> latestItems = new ArrayList<>();
    final ArrayList<Uri> pendingShareUris = new ArrayList<>();
    String pendingShareText = null;
    int visibleCount = 100;
    Button historyButton;

    final Runnable poller = new Runnable() {
        public void run() {
            if (paired && !polling && !stopped) {
                polling = true;
                apiPool.execute(() -> {
                    try {
                        JSONObject state = json("/api/state", null, 10000);
                        runOnUiThread(() -> render(state));
                    } catch (Exception ex) {
                        runOnUiThread(() -> {
                            if (status != null) {
                                status.setText("连接中断 · 正在尝试重连…");
                                status.setTextColor(RED);
                            }
                            if (statusDotView != null) statusDotView.setBackground(circle(RED));
                            if (ex instanceof IOException && ex.getMessage() != null && ex.getMessage().contains("重新扫码")) {
                                trySilentReconnect();
                            }
                        });
                    } finally {
                        polling = false;
                    }
                });
            }
            ui.postDelayed(this, 1500);
        }
    };

    public void onCreate(Bundle state) {
        super.onCreate(state);
        if (state != null) {
            fileToSave = state.getString("saveFile");
            fileNameToSave = state.getString("saveName");
            textToSave = state.getString("saveText");
        }
        getWindow().setStatusBarColor(SURFACE);
        getWindow().setNavigationBarColor(SURFACE);
        getWindow().getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR);
        cleanUploadCache();
        e2eeKey = loadE2eeKey();
        captureShareIntent(getIntent());
        if (hasTrust()) {
            String savedName = prefs().getString("computerName", "已记住的电脑");
            showSplash("正在连接 " + savedName + "…");
            autoReconnect(false);
        } else {
            showSplash("手机与电脑 · 安全加密互传");
            ui.postDelayed(() -> { if (inSplash && !paired) showConnect(false); }, 650);
        }
        ui.post(poller);
    }

    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        captureShareIntent(intent);
        if (paired) {
            flushPendingShares();
        } else if (hasTrust() && !reconnecting) {
            autoReconnect(false);
        }
    }

    void captureShareIntent(Intent intent) {
        if (intent == null) return;
        String action = intent.getAction();
        if (Intent.ACTION_SEND.equals(action)) {
            Uri stream = intent.getParcelableExtra(Intent.EXTRA_STREAM);
            String text = intent.getStringExtra(Intent.EXTRA_TEXT);
            if (stream != null) pendingShareUris.add(stream);
            else if (text != null && !text.trim().isEmpty()) pendingShareText = text;
        } else if (Intent.ACTION_SEND_MULTIPLE.equals(action)) {
            ArrayList<Uri> streams = intent.getParcelableArrayListExtra(Intent.EXTRA_STREAM);
            if (streams != null) {
                for (Uri u : streams) if (u != null) pendingShareUris.add(u);
            }
        }
    }

    boolean hasPendingShare() {
        return pendingShareText != null || !pendingShareUris.isEmpty();
    }

    void flushPendingShares() {
        if (!paired) return;
        if (pendingShareText != null) {
            final String text = pendingShareText;
            pendingShareText = null;
            apiPool.execute(() -> {
                try {
                    String id = UUID.randomUUID().toString().replace("-", "");
                    json("/api/messages", new JSONObject().put("id", id).put("text", text), 15000);
                    runOnUiThread(() -> toast("已发送分享的文字"));
                } catch (Exception ex) {
                    runOnUiThread(() -> toast("分享文字失败：" + safeError(ex)));
                }
            });
        }
        if (!pendingShareUris.isEmpty()) {
            final ArrayList<Uri> batch = new ArrayList<>(pendingShareUris);
            pendingShareUris.clear();
            uploadBatch(batch);
        }
    }

    public void onResume() { super.onResume(); stopped = false; }

    public void onSaveInstanceState(Bundle state) {
        super.onSaveInstanceState(state);
        state.putString("saveFile", fileToSave);
        state.putString("saveName", fileNameToSave);
        state.putString("saveText", textToSave);
    }

    public void onPause() { super.onPause(); stopped = true; releaseCamera(); }

    public void onDestroy() {
        super.onDestroy();
        ui.removeCallbacksAndMessages(null);
        apiPool.shutdownNow();
        transferPool.shutdownNow();
        previewPool.shutdownNow();
    }

    // === HARDWARE-BACKED PERSISTENT TRUST STORAGE ===
    static final String KS_ALIAS = "jinchuan_master_key_v1";

    void cleanUploadCache() {
        try {
            File[] files = getCacheDir().listFiles();
            if (files != null) {
                for (File f : files) {
                    if (f.isFile() && f.getName().startsWith("upload-") && f.getName().endsWith(".part")) f.delete();
                }
            }
        } catch (Exception ignored) {}
    }

    javax.crypto.SecretKey getOrCreateKeystoreKey() throws Exception {
        KeyStore ks = KeyStore.getInstance("AndroidKeyStore");
        ks.load(null);
        if (!ks.containsAlias(KS_ALIAS)) {
            javax.crypto.KeyGenerator kg = javax.crypto.KeyGenerator.getInstance(
                android.security.keystore.KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore");
            kg.init(new android.security.keystore.KeyGenParameterSpec.Builder(
                KS_ALIAS,
                android.security.keystore.KeyProperties.PURPOSE_ENCRYPT | android.security.keystore.KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(android.security.keystore.KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(android.security.keystore.KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build());
            return kg.generateKey();
        }
        return ((KeyStore.SecretKeyEntry) ks.getEntry(KS_ALIAS, null)).getSecretKey();
    }

    String protectSecret(String plain) {
        if (plain == null || plain.isEmpty()) return "";
        try {
            javax.crypto.Cipher c = javax.crypto.Cipher.getInstance("AES/GCM/NoPadding");
            c.init(javax.crypto.Cipher.ENCRYPT_MODE, getOrCreateKeystoreKey());
            byte[] iv = c.getIV();
            byte[] ct = c.doFinal(plain.getBytes(StandardCharsets.UTF_8));
            java.util.Base64.Encoder enc = java.util.Base64.getEncoder();
            return "ks:" + enc.encodeToString(iv) + ":" + enc.encodeToString(ct);
        } catch (Exception ignored) {
            return plain;
        }
    }

    String unprotectSecret(String stored) {
        if (stored == null || stored.isEmpty()) return "";
        if (!stored.startsWith("ks:")) return stored;
        try {
            String[] parts = stored.split(":", 3);
            if (parts.length != 3) return "";
            java.util.Base64.Decoder dec = java.util.Base64.getDecoder();
            byte[] iv = dec.decode(parts[1]);
            byte[] ct = dec.decode(parts[2]);
            javax.crypto.Cipher c = javax.crypto.Cipher.getInstance("AES/GCM/NoPadding");
            c.init(javax.crypto.Cipher.DECRYPT_MODE, getOrCreateKeystoreKey(), new javax.crypto.spec.GCMParameterSpec(128, iv));
            return new String(c.doFinal(ct), StandardCharsets.UTF_8);
        } catch (Exception ignored) {
            return "";
        }
    }

    SharedPreferences prefs() { return getSharedPreferences(PREFS, MODE_PRIVATE); }

    String loadDeviceSecret() { return unprotectSecret(prefs().getString("deviceSecret", "")); }

    byte[] loadE2eeKey() {
        String b64 = unprotectSecret(prefs().getString("e2eeKey", ""));
        if (b64.isEmpty()) return null;
        try {
            byte[] key = java.util.Base64.getDecoder().decode(b64);
            return key.length == 32 ? key : null;
        } catch (Exception ignored) { return null; }
    }

    boolean hasTrust() {
        SharedPreferences p = prefs();
        return !p.getString("deviceId", "").isEmpty() && (!loadDeviceSecret().isEmpty() || loadE2eeKey() != null);
    }

    void saveTrust(String deviceId, String deviceSecret, byte[] key, String url, String certPin, String pcName) {
        SharedPreferences.Editor e = prefs().edit();
        e.putString("deviceId", deviceId);
        e.putString("deviceSecret", protectSecret(deviceSecret));
        if (key != null && key.length == 32) {
            e.putString("e2eeKey", protectSecret(java.util.Base64.getEncoder().encodeToString(key)));
            e2eeKey = key;
        }
        if (certPin != null && !certPin.isEmpty()) {
            e.putString("pin", certPin);
            e.putString("lastLanUrl", url);
        } else {
            e.putString("lastCloudUrl", url);
        }
        if (pcName != null && !pcName.isEmpty()) e.putString("computerName", pcName);
        e.apply();
    }

    void updateLastLanUrl(String url, String pcName) {
        SharedPreferences.Editor e = prefs().edit();
        if (url != null && !url.isEmpty()) e.putString("lastLanUrl", url);
        if (pcName != null && !pcName.isEmpty()) e.putString("computerName", pcName);
        e.apply();
    }

    void clearTrust() {
        e2eeKey = null;
        prefs().edit().clear().apply();
    }

    // === APPLE-STYLE UI HELPERS ===
    int dp(int value) { return (int) (getResources().getDisplayMetrics().density * value + 0.5f); }

    TextView label(String text, float sizeSp, int color) {
        TextView v = new TextView(this);
        v.setText(text);
        v.setTextSize(sizeSp);
        v.setTextColor(color);
        return v;
    }

    GradientDrawable rounded(int color, int radiusDp, int strokeColor, int strokeDp) {
        GradientDrawable bg = new GradientDrawable();
        bg.setColor(color);
        bg.setCornerRadius(dp(radiusDp));
        if (strokeDp > 0) bg.setStroke(dp(strokeDp), strokeColor);
        return bg;
    }

    GradientDrawable rounded(int color, int radiusDp) {
        return rounded(color, radiusDp, 0, 0);
    }

    GradientDrawable circle(int color) {
        GradientDrawable d = new GradientDrawable();
        d.setShape(GradientDrawable.OVAL);
        d.setColor(color);
        return d;
    }

    Button pillButton(String title, int bgColor, int fgColor, int heightDp) {
        Button b = new Button(this);
        b.setText(title);
        b.setAllCaps(false);
        b.setTextColor(fgColor);
        b.setBackground(rounded(bgColor, heightDp / 2));
        b.setTextSize(14);
        b.setMinHeight(dp(heightDp));
        b.setMinimumHeight(dp(heightDp));
        b.setMinWidth(0);
        b.setMinimumWidth(0);
        b.setPadding(dp(16), 0, dp(16), 0);
        b.setStateListAnimator(null);
        b.setFocusable(false);
        return b;
    }

    LinearLayout card(int padH, int padV) {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        c.setPadding(dp(padH), dp(padV), dp(padH), dp(padV));
        c.setBackground(rounded(SURFACE, 18, HAIRLINE, 1));
        return c;
    }

    void buildRoot() {
        root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(BG);
        root.setFitsSystemWindows(true);
        setContentView(root);
    }

    // === APPLE-STYLE LAUNCH SPLASH SCREEN ===
    void showSplash(String subtitle) {
        inSplash = true;
        buildRoot();
        root.setBackgroundColor(SURFACE);
        root.setGravity(Gravity.CENTER);
        root.setPadding(dp(32), dp(32), dp(32), dp(36));

        LinearLayout center = new LinearLayout(this);
        center.setOrientation(LinearLayout.VERTICAL);
        center.setGravity(Gravity.CENTER_HORIZONTAL);

        TextView badge = label("⇅", 30, Color.WHITE);
        badge.setGravity(Gravity.CENTER);
        badge.setBackground(rounded(BLUE, 20));
        center.addView(badge, new LinearLayout.LayoutParams(dp(76), dp(76)));

        TextView title = label("近传", 26, INK);
        title.setTypeface(null, Typeface.BOLD);
        LinearLayout.LayoutParams tp = new LinearLayout.LayoutParams(-2, -2);
        tp.topMargin = dp(18);
        center.addView(title, tp);

        status = label(subtitle, 13.5f, MUTED);
        status.setGravity(Gravity.CENTER);
        LinearLayout.LayoutParams sp = new LinearLayout.LayoutParams(-2, -2);
        sp.topMargin = dp(6);
        center.addView(status, sp);

        ProgressBar bar = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        bar.setIndeterminate(true);
        bar.getIndeterminateDrawable().setColorFilter(BLUE, PorterDuff.Mode.SRC_IN);
        LinearLayout.LayoutParams bp = new LinearLayout.LayoutParams(dp(180), dp(6));
        bp.topMargin = dp(24);
        center.addView(bar, bp);

        TextView ver = label("v2.0 · 端到端安全传输", 11.5f, Color.rgb(174, 174, 178));
        LinearLayout.LayoutParams vp = new LinearLayout.LayoutParams(-2, -2);
        vp.topMargin = dp(28);
        center.addView(ver, vp);

        root.addView(center);
    }

    // === CONNECT SCREEN (APPLE AIRDROP SHEET STYLE) ===
    void showConnect(boolean tryingAuto) {
        inSplash = false;
        paired = false;
        lastKey = "";
        cookie = "";
        buildRoot();

        // Top nav header
        LinearLayout nav = new LinearLayout(this);
        nav.setOrientation(LinearLayout.HORIZONTAL);
        nav.setGravity(Gravity.CENTER_VERTICAL);
        nav.setBackgroundColor(SURFACE);
        nav.setPadding(dp(18), dp(14), dp(18), dp(14));
        TextView badge = label("⇅", 16, Color.WHITE);
        badge.setGravity(Gravity.CENTER);
        badge.setBackground(rounded(BLUE, 10));
        nav.addView(badge, new LinearLayout.LayoutParams(dp(34), dp(34)));
        TextView title = label("近传", 20, INK);
        title.setTypeface(null, Typeface.BOLD);
        LinearLayout.LayoutParams tp = new LinearLayout.LayoutParams(-2, -2);
        tp.leftMargin = dp(10);
        nav.addView(title, tp);
        TextView sub = label("安全互传", 13, MUTED);
        LinearLayout.LayoutParams sp = new LinearLayout.LayoutParams(-2, -2);
        sp.leftMargin = dp(8);
        nav.addView(sub, sp);
        root.addView(nav);

        View divider = new View(this);
        divider.setBackgroundColor(HAIRLINE);
        root.addView(divider, new LinearLayout.LayoutParams(-1, dp(1)));

        ScrollView sc = new ScrollView(this);
        LinearLayout body = new LinearLayout(this);
        body.setOrientation(LinearLayout.VERTICAL);
        body.setPadding(dp(16), dp(16), dp(16), dp(24));
        sc.addView(body);
        root.addView(sc, new LinearLayout.LayoutParams(-1, 0, 1));

        if (hasPendingShare()) {
            TextView shareBanner = label("已收到待分享内容，连接电脑后自动发送", 13, BLUE);
            shareBanner.setPadding(dp(14), dp(10), dp(14), dp(10));
            shareBanner.setBackground(rounded(BLUE_SOFT, 12));
            LinearLayout.LayoutParams sbp = new LinearLayout.LayoutParams(-1, -2);
            sbp.bottomMargin = dp(12);
            body.addView(shareBanner, sbp);
        }

        // Remembered computer card (one-tap reconnect)
        if (hasTrust()) {
            String savedName = prefs().getString("computerName", "我的电脑");
            LinearLayout trustCard = card(18, 16);
            LinearLayout.LayoutParams tcp = new LinearLayout.LayoutParams(-1, -2);
            tcp.bottomMargin = dp(14);
            TextView tcTitle = label("已记住电脑 · " + savedName, 16, INK);
            tcTitle.setTypeface(null, Typeface.BOLD);
            trustCard.addView(tcTitle);

            status = label(tryingAuto ? "正在同一 Wi-Fi 自动寻找并重连…" : "同一 Wi-Fi 下可一键自动重连，无需再次扫码", 13, tryingAuto ? BLUE : MUTED);
            status.setPadding(0, dp(6), 0, dp(14));
            trustCard.addView(status);

            Button reconnectBtn = pillButton("一键重连电脑", BLUE, Color.WHITE, 46);
            reconnectBtn.setOnClickListener(v -> autoReconnect(true));
            trustCard.addView(reconnectBtn, new LinearLayout.LayoutParams(-1, dp(46)));

            Button forgetBtn = pillButton("移除记住的电脑", RED_SOFT, RED, 38);
            LinearLayout.LayoutParams fbp = new LinearLayout.LayoutParams(-1, dp(38));
            fbp.topMargin = dp(8);
            forgetBtn.setOnClickListener(v -> {
                clearTrust();
                toast("已清除记住的电脑");
                showConnect(false);
            });
            trustCard.addView(forgetBtn, fbp);
            body.addView(trustCard, tcp);
        }

        // Scan QR card
        LinearLayout scanCard = card(18, 18);
        LinearLayout.LayoutParams scp = new LinearLayout.LayoutParams(-1, -2);
        scp.bottomMargin = dp(14);
        TextView scTitle = label(hasTrust() ? "连接其他电脑或外网隧道" : "开始与电脑连接", 17, INK);
        scTitle.setTypeface(null, Typeface.BOLD);
        scanCard.addView(scTitle);

        TextView scDesc = label("在电脑打开近传，扫描右侧二维码即可安全加密连接（支持同 Wi-Fi 或外网隧道）。", 13.5f, MUTED);
        scDesc.setPadding(0, dp(6), 0, dp(14));
        scDesc.setLineSpacing(dp(2), 1);
        scanCard.addView(scDesc);

        Button scan = pillButton("扫描电脑二维码", hasTrust() ? BLUE_SOFT : BLUE, hasTrust() ? BLUE : Color.WHITE, 48);
        scan.setOnClickListener(v -> {
            if (checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED)
                requestPermissions(new String[]{Manifest.permission.CAMERA}, 10);
            else startCamera();
        });
        scanCard.addView(scan, new LinearLayout.LayoutParams(-1, dp(48)));

        if (!hasTrust()) {
            status = label("扫码后核对 6 位连接码，首次确认后自动记住设备。", 12.5f, MUTED);
            status.setPadding(0, dp(10), 0, 0);
            scanCard.addView(status);
        }
        body.addView(scanCard, scp);

        // Manual paste card
        LinearLayout manualCard = card(18, 16);
        TextView mTitle = label("手动粘贴配对信息", 15, INK);
        mTitle.setTypeface(null, Typeface.BOLD);
        manualCard.addView(mTitle);

        EditText manual = new EditText(this);
        manual.setHint("粘贴电脑复制的 jinchuan://pair?... 链接");
        manual.setTextSize(13.5f);
        manual.setTextColor(INK);
        manual.setHintTextColor(MUTED);
        manual.setMaxLines(3);
        manual.setPadding(dp(12), dp(10), dp(12), dp(10));
        manual.setBackground(rounded(BG, 12, HAIRLINE, 1));
        LinearLayout.LayoutParams mp = new LinearLayout.LayoutParams(-1, -2);
        mp.topMargin = dp(10);
        mp.bottomMargin = dp(10);
        manualCard.addView(manual, mp);

        Button connect = pillButton("粘贴并连接", SOFT, INK, 42);
        connect.setOnClickListener(v -> acceptQr(manual.getText().toString().trim()));
        manualCard.addView(connect, new LinearLayout.LayoutParams(-1, dp(42)));
        body.addView(manualCard);
    }

    // === AUTO-RECONNECT & STEALTH LAN DISCOVERY ===
    void autoReconnect(boolean userInitiated) {
        if (reconnecting || !hasTrust()) return;
        reconnecting = true;
        final SharedPreferences p = prefs();
        final String devId = p.getString("deviceId", "");
        final String devSecret = loadDeviceSecret();
        final byte[] savedKey = loadE2eeKey();
        if (savedKey != null) e2eeKey = savedKey;
        final String savedPin = p.getString("pin", "");
        final String lastLan = p.getString("lastLanUrl", "");
        final String lastCloud = p.getString("lastCloudUrl", "");
        if (status != null) {
            status.setText("正在连接已记住的电脑…");
            status.setTextColor(BLUE);
        }
        apiPool.execute(() -> {
            try {
                // 1) Try last known LAN address directly
                if (!lastLan.isEmpty() && !savedPin.isEmpty()) {
                    if (tryReconnectEndpoint(lastLan, savedPin, devId, devSecret, 2500)) {
                        runOnUiThread(this::showChat);
                        return;
                    }
                }
                // 2) Stealth UDP LAN discovery (handles DHCP IP or port changes automatically)
                if (savedPin.length() == 64) {
                    runOnUiThread(() -> { if (status != null) status.setText("正在局域网寻找电脑最新地址…"); });
                    String discovered = discoverLanComputer(savedPin);
                    if (discovered != null && tryReconnectEndpoint(discovered, savedPin, devId, devSecret, 3500)) {
                        updateLastLanUrl(discovered, computerName);
                        runOnUiThread(this::showChat);
                        return;
                    }
                }
                // 3) Fallback to last cloud tunnel URL if present
                if (!lastCloud.isEmpty()) {
                    if (tryReconnectEndpoint(lastCloud, "", devId, devSecret, 4000)) {
                        runOnUiThread(this::showChat);
                        return;
                    }
                }
                runOnUiThread(() -> {
                    if (inSplash) {
                        showConnect(false);
                    }
                    if (status != null) {
                        status.setText(userInitiated ? "暂未找到电脑，请确认电脑已打开近传，或扫码连接。" : "电脑当前不在线或不在同一 Wi-Fi，可点下方重试或扫码。");
                        status.setTextColor(MUTED);
                    }
                });
            } catch (SecurityException revoked) {
                clearTrust();
                runOnUiThread(() -> {
                    toast("电脑已撤销此设备的自动重连授权，请重新扫码");
                    showConnect(false);
                });
            } finally {
                reconnecting = false;
            }
        });
    }

    void trySilentReconnect() {
        if (reconnecting || !hasTrust()) return;
        reconnecting = true;
        final SharedPreferences p = prefs();
        final String devId = p.getString("deviceId", "");
        final String devSecret = loadDeviceSecret();
        byte[] savedKey = loadE2eeKey();
        if (savedKey != null) e2eeKey = savedKey;
        apiPool.execute(() -> {
            try {
                if (tryReconnectEndpoint(base, pin, devId, devSecret, 3500)) {
                    runOnUiThread(() -> {
                        if (status != null) { status.setText(computerName + " 在线 · 端到端加密"); status.setTextColor(GREEN); }
                        if (statusDotView != null) statusDotView.setBackground(circle(GREEN));
                    });
                }
            } catch (SecurityException revoked) {
                clearTrust();
                runOnUiThread(() -> {
                    toast("配对已被电脑断开，请重新扫码");
                    showConnect(false);
                });
            } finally {
                reconnecting = false;
            }
        });
    }

    JSONObject buildReconnectBody(String devId, String devSecret, byte[] key) throws Exception {
        if (key != null && key.length == 32) {
            long ts = System.currentTimeMillis() / 1000L;
            String nonce = UUID.randomUUID().toString().replace("-", "");
            String proof = E2eeCrypto.computeReconnectProof(key, devId, ts, nonce);
            return new JSONObject().put("deviceId", devId).put("ts", ts).put("nonce", nonce).put("proof", proof);
        }
        return new JSONObject().put("deviceId", devId).put("deviceSecret", devSecret);
    }

    boolean tryReconnectEndpoint(String endpointUrl, String certPin, String devId, String devSecret, int connectTimeoutMs) {
        String cleanBase = endpointUrl.replaceAll("/+$", "");
        String prevBase = base, prevPin = pin;
        base = cleanBase;
        pin = certPin == null ? "" : certPin.toUpperCase(Locale.ROOT);
        try {
            JSONObject body = buildReconnectBody(devId, devSecret, e2eeKey);
            JSONObject resp = json("/api/reconnect", body, connectTimeoutMs);
            if (resp.has("role")) {
                String pc = resp.optString("computerName", "");
                if (!pc.isEmpty()) computerName = pc;
                return true;
            }
        } catch (IOException ex) {
            if (ex.getMessage() != null && (ex.getMessage().contains("失效") || ex.getMessage().contains("撤销") || ex.getMessage().contains("401"))) {
                throw new SecurityException("revoked");
            }
        } catch (Exception ignored) {
        }
        base = prevBase;
        pin = prevPin;
        return false;
    }

    String discoverLanComputer(String fullPinHex) {
        DatagramSocket sock = null;
        try {
            sock = new DatagramSocket();
            sock.setBroadcast(true);
            sock.setSoTimeout(450);
            String nonce = UUID.randomUUID().toString().replace("-", "").substring(0, 16);
            String prefix = fullPinHex.substring(0, 16).toUpperCase(Locale.ROOT);
            byte[] payload = new JSONObject()
                .put("app", "jinchuan-discover")
                .put("v", 2)
                .put("fpPrefix", prefix)
                .put("nonce", nonce)
                .toString().getBytes(StandardCharsets.UTF_8);

            ArrayList<InetAddress> targets = new ArrayList<>();
            targets.add(InetAddress.getByName("255.255.255.255"));
            try {
                Enumeration<NetworkInterface> ifaces = NetworkInterface.getNetworkInterfaces();
                while (ifaces != null && ifaces.hasMoreElements()) {
                    NetworkInterface nif = ifaces.nextElement();
                    if (!nif.isUp() || nif.isLoopback()) continue;
                    for (InterfaceAddress ia : nif.getInterfaceAddresses()) {
                        InetAddress bcast = ia.getBroadcast();
                        if (bcast != null && !targets.contains(bcast)) targets.add(bcast);
                    }
                }
            } catch (Exception ignored) {}

            byte[] buf = new byte[1024];
            for (int attempt = 0; attempt < 2; attempt++) {
                for (InetAddress target : targets) {
                    try { sock.send(new DatagramPacket(payload, payload.length, target, DISCOVERY_PORT)); }
                    catch (Exception ignored) {}
                }
                long deadline = System.currentTimeMillis() + 700;
                while (System.currentTimeMillis() < deadline) {
                    try {
                        DatagramPacket pkt = new DatagramPacket(buf, buf.length);
                        sock.receive(pkt);
                        String raw = new String(pkt.getData(), 0, pkt.getLength(), StandardCharsets.UTF_8);
                        JSONObject reply = new JSONObject(raw);
                        if (!"jinchuan-here".equals(reply.optString("app"))) continue;
                        if (!nonce.equals(reply.optString("nonce"))) continue;
                        String urlStr = reply.optString("url", "");
                        URI u = new URI(urlStr);
                        if ("https".equals(u.getScheme()) && u.getHost() != null
                            && u.getHost().matches("[0-9.]+")
                            && InetAddress.getByName(u.getHost()).isSiteLocalAddress()
                            && u.getPort() > 0 && u.getPort() <= 65535) {
                            String hostName = reply.optString("host", "");
                            if (!hostName.isEmpty()) computerName = hostName;
                            return urlStr;
                        }
                    } catch (SocketTimeoutException e) {
                        break;
                    } catch (Exception ignored) {}
                }
            }
        } catch (Exception ignored) {
        } finally {
            if (sock != null) sock.close();
        }
        return null;
    }

    // === CAMERA QR SCANNER ===
    public void onRequestPermissionsResult(int request, String[] permissions, int[] results) {
        super.onRequestPermissionsResult(request, permissions, results);
        if (request == 10 && results.length > 0 && results[0] == PackageManager.PERMISSION_GRANTED) startCamera();
        else toast("未开启相机权限，可粘贴配对信息连接。");
    }

    void startCamera() {
        buildRoot();
        LinearLayout top = new LinearLayout(this);
        top.setOrientation(LinearLayout.HORIZONTAL);
        top.setGravity(Gravity.CENTER_VERTICAL);
        top.setBackgroundColor(SURFACE);
        top.setPadding(dp(16), dp(12), dp(16), dp(12));
        Button back = pillButton("返回", SOFT, INK, 36);
        back.setOnClickListener(v -> { releaseCamera(); showConnect(false); });
        top.addView(back);
        TextView title = label("扫描电脑上的近传二维码", 16, INK);
        title.setTypeface(null, Typeface.BOLD);
        LinearLayout.LayoutParams tp = new LinearLayout.LayoutParams(-2, -2);
        tp.leftMargin = dp(12);
        top.addView(title, tp);
        root.addView(top);

        FrameLayout stage = new FrameLayout(this);
        preview = new SurfaceView(this);
        preview.setOnClickListener(v -> {
            if (camera != null) { try { camera.autoFocus(null); } catch (Exception ignored) {} }
        });
        stage.addView(preview, new FrameLayout.LayoutParams(-1, -1));

        TextView hint = label("将二维码置于画面中央，点击画面可重新对焦", 13, Color.WHITE);
        hint.setPadding(dp(14), dp(8), dp(14), dp(8));
        hint.setBackground(rounded(Color.argb(150, 0, 0, 0), 16));
        FrameLayout.LayoutParams hp = new FrameLayout.LayoutParams(-2, -2, Gravity.BOTTOM | Gravity.CENTER_HORIZONTAL);
        hp.bottomMargin = dp(28);
        stage.addView(hint, hp);

        preview.getHolder().addCallback(this);
        root.addView(stage, new LinearLayout.LayoutParams(-1, 0, 1));
    }

    public void surfaceCreated(SurfaceHolder holder) {
        try {
            camera = Camera.open();
            Camera.Parameters p = camera.getParameters();
            List<String> modes = p.getSupportedFocusModes();
            if (modes != null) {
                if (modes.contains(Camera.Parameters.FOCUS_MODE_CONTINUOUS_PICTURE))
                    p.setFocusMode(Camera.Parameters.FOCUS_MODE_CONTINUOUS_PICTURE);
                else if (modes.contains(Camera.Parameters.FOCUS_MODE_AUTO))
                    p.setFocusMode(Camera.Parameters.FOCUS_MODE_AUTO);
            }
            // Pick a balanced ~1280x720 preview size for fast, sharp QR decoding
            List<Camera.Size> sizes = p.getSupportedPreviewSizes();
            if (sizes != null && !sizes.isEmpty()) {
                Camera.Size best = sizes.get(0);
                int bestDiff = Integer.MAX_VALUE;
                for (Camera.Size s : sizes) {
                    int diff = Math.abs(s.width - 1280) + Math.abs(s.height - 720);
                    if (diff < bestDiff) { bestDiff = diff; best = s; }
                }
                p.setPreviewSize(best.width, best.height);
            }
            camera.setParameters(p);
            Camera.CameraInfo info = new Camera.CameraInfo();
            Camera.getCameraInfo(0, info);
            int rot = getWindowManager().getDefaultDisplay().getRotation();
            int degrees = rot == Surface.ROTATION_90 ? 90 : (rot == Surface.ROTATION_180 ? 180 : (rot == Surface.ROTATION_270 ? 270 : 0));
            camera.setDisplayOrientation((info.orientation - degrees + 360) % 360);
            camera.setPreviewDisplay(holder);
            scanning = true;
            camera.setPreviewCallback((data, cam) -> {
                if (!scanning || decoding || System.currentTimeMillis() - lastFrame < 300) return;
                decoding = true;
                lastFrame = System.currentTimeMillis();
                Camera.Size size = cam.getParameters().getPreviewSize();
                byte[] copy = data.clone();
                previewPool.execute(() -> {
                    try {
                        PlanarYUVLuminanceSource source = new PlanarYUVLuminanceSource(copy, size.width, size.height, 0, 0, size.width, size.height, false);
                        Map<DecodeHintType, Object> hints = new EnumMap<>(DecodeHintType.class);
                        hints.put(DecodeHintType.POSSIBLE_FORMATS, Collections.singletonList(BarcodeFormat.QR_CODE));
                        hints.put(DecodeHintType.TRY_HARDER, Boolean.TRUE);
                        Result result = new MultiFormatReader().decode(new BinaryBitmap(new HybridBinarizer(source)), hints);
                        scanning = false;
                        runOnUiThread(() -> { releaseCamera(); showConnect(false); acceptQr(result.getText()); });
                    } catch (Exception ignored) {
                    } finally { decoding = false; }
                });
            });
            camera.startPreview();
        } catch (Exception ex) {
            releaseCamera();
            showConnect(false);
            toast("相机启动失败，可粘贴配对信息。");
        }
    }

    public void surfaceChanged(SurfaceHolder h, int format, int w, int height) {}
    public void surfaceDestroyed(SurfaceHolder h) { releaseCamera(); }

    void releaseCamera() {
        scanning = false;
        if (camera != null) {
            try { camera.setPreviewCallback(null); camera.stopPreview(); camera.release(); }
            catch (Exception ignored) {}
            camera = null;
        }
    }

    static boolean isPrivateOrMeshIp(InetAddress addr) {
        if (addr == null) return false;
        if (addr.isSiteLocalAddress()) return true;
        byte[] b = addr.getAddress();
        // RFC 6598 CGNAT / Tailscale / mesh VPN: 100.64.0.0/10
        return b != null && b.length == 4 && (b[0] & 0xFF) == 100 && ((b[1] & 0xC0) == 64);
    }

    // === PAIRING & TLS PINNING ===
    void acceptQr(String value) {
        try {
            Uri uri = Uri.parse(value);
            if (!"jinchuan".equals(uri.getScheme()) || !"pair".equals(uri.getHost())) throw new Exception();
            String target = uri.getQueryParameter("address"), fp = uri.getQueryParameter("fingerprint"),
                token = uri.getQueryParameter("token"), relay = uri.getQueryParameter("tls");
            URI address = new URI(target);
            boolean cloud = "cloudflare".equals(relay);
            if (!"https".equals(address.getScheme()) || address.getHost() == null || address.getUserInfo() != null
                || token == null || address.getQuery() != null || address.getFragment() != null
                || !(address.getPath().isEmpty() || address.getPath().equals("/"))) throw new Exception();
            if (cloud) {
                String h = address.getHost().toLowerCase(Locale.ROOT);
                // Allow *.trycloudflare.com and user's own fixed Cloudflare Named Tunnel domain (must be a real domain, never a raw IP)
                if (!h.contains(".") || h.matches("[0-9.]+") || !h.matches("[a-z0-9.-]+")
                    || address.getPort() != -1 || (fp != null && !fp.isEmpty())) throw new Exception();
            } else {
                if (!address.getHost().matches("[0-9.]+") || fp == null || !fp.matches("[0-9A-Fa-f]{64}")) throw new Exception();
                if (!isPrivateOrMeshIp(InetAddress.getByName(address.getHost())) || address.getPort() < 1
                    || address.getPort() > 65535) throw new Exception();
            }
            final String cleanTarget = target.replaceAll("/+$", "");
            final String cleanPin = cloud ? "" : fp.toUpperCase(Locale.ROOT);
            base = cleanTarget;
            pin = cleanPin;
            if (status != null) { status.setText("正在验证电脑身份…"); status.setTextColor(BLUE); }
            apiPool.execute(() -> {
                try {
                    // If this phone already has a valid E2EE key for this PC, try zero-leak instant reconnect first
                    if (hasTrust()) {
                        SharedPreferences p = prefs();
                        byte[] savedKey = loadE2eeKey();
                        if (savedKey != null) {
                            try {
                                String devId = p.getString("deviceId", "");
                                JSONObject fast = json("/api/reconnect", buildReconnectBody(devId, loadDeviceSecret(), savedKey), 5000);
                                if (fast.has("role")) {
                                    String pc = fast.optString("computerName", "");
                                    if (!pc.isEmpty()) computerName = pc;
                                    e2eeKey = savedKey;
                                    saveTrust(devId, loadDeviceSecret(), savedKey, cleanTarget, cleanPin, computerName);
                                    runOnUiThread(this::showChat);
                                    return;
                                }
                            } catch (Exception ignored) {
                                // Fall through to full ECDH pair + SAS approval flow
                            }
                        }
                    }

                    // Ephemeral ECDH P-256 key agreement + cryptographic SAS verification
                    KeyPair kp = E2eeCrypto.generateKeyPair();
                    byte[] myPubDer = kp.getPublic().getEncoded();
                    String myPubB64 = java.util.Base64.getEncoder().encodeToString(myPubDer);
                    String model = Build.MODEL == null ? "安卓手机" : Build.MODEL.trim();
                    JSONObject pending = json("/api/pair", new JSONObject()
                        .put("token", token)
                        .put("deviceName", model)
                        .put("clientPubKey", myPubB64), 12000);
                    String id = pending.getString("pending"), proof = pending.getString("proof");
                    String serverPubB64 = pending.optString("serverPubKey", "");
                    if (serverPubB64.isEmpty()) throw new IOException("电脑端版本过旧，请升级至近传 v2.2 以启用端到端加密");
                    byte[] serverPubDer = java.util.Base64.getDecoder().decode(serverPubB64);
                    final byte[] negotiatedKey = E2eeCrypto.deriveSessionKey(kp.getPrivate(), serverPubDer, token);
                    // Independently derive 6-digit SAS code locally from both public keys (MITM-proof!)
                    final String sasCode = E2eeCrypto.computeSasCode(serverPubDer, myPubDer, id);
                    runOnUiThread(() -> {
                        if (status != null) {
                            status.setText("端到端核对码  " + sasCode + "\n请核对电脑号码一致后，点击「允许连接」");
                            status.setTextColor(BLUE);
                        }
                    });
                    for (int n = 0; n < 120; n++) {
                        Thread.sleep(1000);
                        JSONObject response = json("/api/pair-status", new JSONObject().put("id", id).put("proof", proof), 12000);
                        if (response.has("role")) {
                            String devId = response.optString("deviceId", "");
                            String devSecret = response.optString("deviceSecret", "");
                            String pc = response.optString("computerName", "");
                            if (!pc.isEmpty()) computerName = pc;
                            e2eeKey = negotiatedKey;
                            if (!devId.isEmpty() && !devSecret.isEmpty()) {
                                saveTrust(devId, devSecret, negotiatedKey, cleanTarget, cleanPin, computerName);
                            }
                            runOnUiThread(this::showChat);
                            return;
                        }
                    }
                    throw new IOException("连接超时，请重新扫码。");
                } catch (Exception ex) {
                    runOnUiThread(() -> {
                        if (status != null) { status.setText("连接失败：" + safeError(ex)); status.setTextColor(RED); }
                    });
                }
            });
        } catch (Exception ex) {
            toast("请扫描近传桌面版的配对二维码。");
        }
    }

    HttpsURLConnection connection(String path, String method, int connectTimeoutMs, int readTimeoutMs) throws Exception {
        URL url = new URL(base + path);
        HttpsURLConnection conn = (HttpsURLConnection) url.openConnection(Proxy.NO_PROXY);
        final String expected = pin;
        if (!expected.isEmpty()) {
            X509TrustManager trust = new X509TrustManager() {
                public X509Certificate[] getAcceptedIssuers() { return new X509Certificate[0]; }
                public void checkClientTrusted(X509Certificate[] chain, String auth) throws java.security.cert.CertificateException {
                    throw new java.security.cert.CertificateException("client unsupported");
                }
                public void checkServerTrusted(X509Certificate[] chain, String auth) throws java.security.cert.CertificateException {
                    try {
                        if (chain.length == 0) throw new Exception();
                        chain[0].checkValidity();
                        byte[] digest = MessageDigest.getInstance("SHA-256").digest(chain[0].getEncoded());
                        StringBuilder result = new StringBuilder();
                        for (byte b : digest) result.append(String.format(Locale.ROOT, "%02X", b & 255));
                        if (!MessageDigest.isEqual(result.toString().getBytes("UTF-8"), expected.getBytes("UTF-8")))
                            throw new Exception();
                    } catch (Exception ex) {
                        throw new java.security.cert.CertificateException("电脑身份不匹配，请重新核对配对信息。");
                    }
                }
            };
            SSLContext context = SSLContext.getInstance("TLS");
            context.init(null, new TrustManager[]{trust}, new SecureRandom());
            conn.setSSLSocketFactory(context.getSocketFactory());
            conn.setHostnameVerifier((host, session) -> host.equals(url.getHost()));
        }
        conn.setInstanceFollowRedirects(false);
        conn.setRequestMethod(method);
        conn.setConnectTimeout(connectTimeoutMs);
        conn.setReadTimeout(readTimeoutMs);
        if (!cookie.isEmpty()) conn.setRequestProperty("Cookie", cookie);
        if (e2eeKey != null && e2eeKey.length == 32) conn.setRequestProperty("X-JC-E2EE", "1");
        return conn;
    }

    JSONObject json(String path, JSONObject body, int connectTimeoutMs) throws Exception {
        HttpsURLConnection conn = connection(path, body == null ? "GET" : "POST", connectTimeoutMs, 30000);
        try {
            JSONObject wireBody = body;
            byte[] key = e2eeKey;
            if (body != null && key != null && "/api/messages".equals(path)) {
                String[] enc = E2eeCrypto.encryptJson(key, body.toString(), "msg");
                wireBody = new JSONObject().put("e2ee", 1).put("nonce", enc[0]).put("data", enc[1]);
            }
            if (wireBody != null) {
                byte[] bytes = wireBody.toString().getBytes(StandardCharsets.UTF_8);
                conn.setDoOutput(true);
                conn.setFixedLengthStreamingMode(bytes.length);
                conn.setRequestProperty("Content-Type", "application/json");
                try (OutputStream out = conn.getOutputStream()) { out.write(bytes); }
            }
            int code = conn.getResponseCode();
            InputStream stream = code < 400 ? conn.getInputStream() : conn.getErrorStream();
            String result = readText(stream);
            if (code == 401) { paired = false; throw new IOException("配对已撤销或电脑已重启，请重新扫码。"); }
            JSONObject parsed = new JSONObject(result);
            if (code >= 400) throw new IOException(parsed.optString("error", "请求失败"));
            String setCookie = conn.getHeaderField("Set-Cookie");
            if (setCookie != null) cookie = setCookie.split(";")[0];
            if (parsed.optInt("e2ee", 0) == 1) {
                if (key == null) throw new IOException("缺少端到端解密密钥，请重新扫码");
                String aad = "/api/state".equals(path) ? "state" : "upload";
                String plain = E2eeCrypto.decryptJson(key, parsed.getString("nonce"), parsed.getString("data"), aad);
                return new JSONObject(plain);
            }
            return parsed;
        } finally { conn.disconnect(); }
    }

    String readText(InputStream stream) throws Exception {
        if (stream == null) return "{}";
        try (InputStream in = stream; ByteArrayOutputStream out = new ByteArrayOutputStream()) {
            byte[] buffer = new byte[8192];
            int n;
            while ((n = in.read(buffer)) != -1) {
                if (out.size() + n > 16777216) throw new IOException("对话记录过大");
                out.write(buffer, 0, n);
            }
            return out.toString("UTF-8");
        }
    }

    // === CHAT SCREEN (APPLE iMESSAGE STYLE) ===
    void showChat() {
        inSplash = false;
        paired = true;
        lastKey = "";
        visibleMessages.clear();
        previewRequested.clear();
        latestItems.clear();
        visibleCount = 100;
        buildRoot();

        // Top Navigation Bar
        LinearLayout nav = new LinearLayout(this);
        nav.setOrientation(LinearLayout.HORIZONTAL);
        nav.setGravity(Gravity.CENTER_VERTICAL);
        nav.setBackgroundColor(SURFACE);
        nav.setPadding(dp(16), dp(12), dp(14), dp(12));

        LinearLayout titleCol = new LinearLayout(this);
        titleCol.setOrientation(LinearLayout.VERTICAL);
        TextView appTitle = label("近传", 18, INK);
        appTitle.setTypeface(null, Typeface.BOLD);
        titleCol.addView(appTitle);

        LinearLayout statusRow = new LinearLayout(this);
        statusRow.setOrientation(LinearLayout.HORIZONTAL);
        statusRow.setGravity(Gravity.CENTER_VERTICAL);
        statusDotView = new View(this);
        statusDotView.setBackground(circle(GREEN));
        LinearLayout.LayoutParams dpDot = new LinearLayout.LayoutParams(dp(8), dp(8));
        dpDot.rightMargin = dp(6);
        statusRow.addView(statusDotView, dpDot);
        status = label(computerName + " · 加密连接", 12, MUTED);
        statusRow.addView(status);
        titleCol.addView(statusRow);
        nav.addView(titleCol, new LinearLayout.LayoutParams(0, -2, 1));

        Button settingsBtn = pillButton("连接设置", BLUE_SOFT, BLUE, 34);
        settingsBtn.setTextSize(12.5f);
        settingsBtn.setOnClickListener(v -> {
            if (!transferring) showConnect(false);
            else toast("请等待或取消当前文件传输");
        });
        nav.addView(settingsBtn);
        root.addView(nav);

        View topLine = new View(this);
        topLine.setBackgroundColor(HAIRLINE);
        root.addView(topLine, new LinearLayout.LayoutParams(-1, dp(1)));

        // Message Timeline
        scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        scroll.setBackgroundColor(SURFACE);
        scroll.setVerticalScrollBarEnabled(false);
        timeline = new LinearLayout(this);
        timeline.setOrientation(LinearLayout.VERTICAL);
        timeline.setPadding(dp(14), dp(14), dp(14), dp(14));
        historyButton = pillButton("加载更早的消息", BLUE_SOFT, BLUE, 34);
        historyButton.setTextSize(12.5f);
        historyButton.setVisibility(View.GONE);
        LinearLayout.LayoutParams hlp = new LinearLayout.LayoutParams(-2, dp(34));
        hlp.gravity = Gravity.CENTER_HORIZONTAL;
        hlp.bottomMargin = dp(12);
        timeline.addView(historyButton, hlp);
        historyButton.setOnClickListener(v -> { visibleCount += 100; renderItems(); });
        scroll.addView(timeline);
        root.addView(scroll, new LinearLayout.LayoutParams(-1, 0, 1));

        // Transfer Progress Strip (hidden until active)
        progressBarBox = new LinearLayout(this);
        progressBarBox.setOrientation(LinearLayout.VERTICAL);
        progressBarBox.setBackgroundColor(BG);
        progressBarBox.setPadding(dp(14), dp(8), dp(14), dp(8));
        progressBarBox.setVisibility(View.GONE);
        LinearLayout prTop = new LinearLayout(this);
        prTop.setOrientation(LinearLayout.HORIZONTAL);
        prTop.setGravity(Gravity.CENTER_VERTICAL);
        progressText = label("", 12, INK);
        prTop.addView(progressText, new LinearLayout.LayoutParams(0, -2, 1));
        cancelTransferBtn = pillButton("取消", RED_SOFT, RED, 28);
        cancelTransferBtn.setTextSize(12);
        cancelTransferBtn.setPadding(dp(10), 0, dp(10), 0);
        cancelTransferBtn.setOnClickListener(v -> cancelTransfer = true);
        prTop.addView(cancelTransferBtn);
        progressBarBox.addView(prTop);
        transferProgress = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        transferProgress.setMax(100);
        LinearLayout.LayoutParams pbp = new LinearLayout.LayoutParams(-1, dp(6));
        pbp.topMargin = dp(6);
        progressBarBox.addView(transferProgress, pbp);
        root.addView(progressBarBox);

        // Bottom Composer Bar
        View botLine = new View(this);
        botLine.setBackgroundColor(HAIRLINE);
        root.addView(botLine, new LinearLayout.LayoutParams(-1, dp(1)));

        LinearLayout composer = new LinearLayout(this);
        composer.setOrientation(LinearLayout.HORIZONTAL);
        composer.setGravity(Gravity.BOTTOM);
        composer.setBackgroundColor(SURFACE);
        composer.setPadding(dp(10), dp(8), dp(10), dp(10));

        attach = pillButton("＋", SOFT, BLUE, 40);
        attach.setTextSize(20);
        attach.setPadding(0, 0, 0, 0);
        LinearLayout.LayoutParams ap = new LinearLayout.LayoutParams(dp(40), dp(40));
        ap.rightMargin = dp(8);
        composer.addView(attach, ap);

        editor = new EditText(this);
        editor.setHint("输入消息…");
        editor.setTextSize(15.5f);
        editor.setMinLines(1);
        editor.setMaxLines(4);
        editor.setTextColor(INK);
        editor.setHintTextColor(MUTED);
        editor.setInputType(android.text.InputType.TYPE_CLASS_TEXT | android.text.InputType.TYPE_TEXT_FLAG_MULTI_LINE | android.text.InputType.TYPE_TEXT_FLAG_CAP_SENTENCES);
        editor.setImeOptions(android.view.inputmethod.EditorInfo.IME_FLAG_NO_EXTRACT_UI);
        editor.setFilters(new android.text.InputFilter[]{new android.text.InputFilter.LengthFilter(10000)});
        editor.setPadding(dp(14), dp(9), dp(14), dp(9));
        editor.setBackground(rounded(BG, 20, HAIRLINE, 1));
        composer.addView(editor, new LinearLayout.LayoutParams(0, -2, 1));

        send = pillButton("发送", BLUE, Color.WHITE, 40);
        send.setTextSize(14);
        LinearLayout.LayoutParams sp = new LinearLayout.LayoutParams(-2, dp(40));
        sp.leftMargin = dp(8);
        composer.addView(send, sp);
        root.addView(composer);

        attach.setOnClickListener(v -> {
            Intent intent = new Intent(Intent.ACTION_OPEN_DOCUMENT)
                .setType("*/*")
                .addCategory(Intent.CATEGORY_OPENABLE)
                .putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true);
            startActivityForResult(intent, 20);
        });
        send.setOnClickListener(v -> sendMessage());

        // Trigger any pending share items received from system Share sheet
        flushPendingShares();
    }

    void render(JSONObject state) {
        if (!paired || timeline == null) return;
        String pc = state.optString("computerName", "");
        if (!pc.isEmpty()) computerName = pc;
        boolean online = state.optBoolean("peerOnline");
        String secTag = (e2eeKey != null) ? " · 端到端加密" : " · 加密";
        String text = online ? (computerName + " 在线" + secTag) : ("等待 " + computerName + " 响应");
        if (!status.getText().toString().equals(text)) {
            status.setText(text);
            status.setTextColor(online ? Color.rgb(24, 134, 62) : MUTED);
            if (statusDotView != null) statusDotView.setBackground(circle(online ? GREEN : MUTED));
        }
        try {
            ArrayList<JSONObject> items = new ArrayList<>();
            for (String key : new String[]{"files", "messages"}) {
                JSONArray arr = state.getJSONArray(key);
                for (int i = 0; i < arr.length(); i++) items.add(arr.getJSONObject(i));
            }
            items.sort((a, b) -> Long.compare(a.optLong("created"), b.optLong("created")));
            StringBuilder keys = new StringBuilder();
            for (JSONObject item : items) keys.append(item.optString("id"));
            if (keys.toString().equals(lastKey)) return;
            lastKey = keys.toString();
            latestItems.clear();
            latestItems.addAll(items);
            renderItems();
        } catch (Exception ex) { toast("消息显示失败"); }
    }

    void renderItems() {
        int oldY = scroll.getScrollY();
        boolean bottom = timeline.getHeight() - oldY - scroll.getHeight() < dp(90);
        int first = Math.max(0, latestItems.size() - visibleCount);
        HashSet<String> keep = new HashSet<>();
        for (int i = first; i < latestItems.size(); i++) keep.add(latestItems.get(i).optString("id"));
        Iterator<Map.Entry<String, View>> iterator = visibleMessages.entrySet().iterator();
        while (iterator.hasNext()) {
            Map.Entry<String, View> entry = iterator.next();
            if (!keep.contains(entry.getKey())) { timeline.removeView(entry.getValue()); iterator.remove(); }
        }
        historyButton.setVisibility(first > 0 ? View.VISIBLE : View.GONE);
        for (int i = first; i < latestItems.size(); i++) {
            JSONObject item = latestItems.get(i);
            String id = item.optString("id");
            View row = visibleMessages.get(id);
            if (row == null) { row = buildMessage(item); visibleMessages.put(id, row); timeline.addView(row); }
            int position = i - first + 1;
            if (timeline.indexOfChild(row) != position) { timeline.removeView(row); timeline.addView(row, position); }
        }
        scroll.post(() -> scroll.scrollTo(0, bottom ? timeline.getHeight() : oldY));
    }

    static String formatSize(long bytes) {
        if (bytes <= 0) return "";
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024L * 1024L) return String.format(Locale.ROOT, "%.1f KB", bytes / 1024.0);
        if (bytes < 1024L * 1024L * 1024L) return String.format(Locale.ROOT, "%.2f MB", bytes / (1024.0 * 1024.0));
        return String.format(Locale.ROOT, "%.2f GB", bytes / (1024.0 * 1024.0 * 1024.0));
    }

    static boolean isPreviewableImage(String name) {
        String lower = name == null ? "" : name.toLowerCase(Locale.ROOT);
        return lower.endsWith(".png") || lower.endsWith(".jpg") || lower.endsWith(".jpeg")
            || lower.endsWith(".gif") || lower.endsWith(".webp") || lower.endsWith(".bmp");
    }

    View buildMessage(JSONObject item) {
        boolean mine = "phone".equals(item.optString("source"));
        boolean isFile = !item.has("text");
        LinearLayout outer = new LinearLayout(this);
        outer.setOrientation(LinearLayout.VERTICAL);
        LinearLayout.LayoutParams olp = new LinearLayout.LayoutParams(-2, -2);
        olp.bottomMargin = dp(14);
        olp.gravity = mine ? Gravity.END : Gravity.START;
        if (mine) olp.leftMargin = dp(36); else olp.rightMargin = dp(36);
        outer.setLayoutParams(olp);

        String timeText = (mine ? "我" : computerName) + " · " + new java.text.SimpleDateFormat("MM-dd HH:mm", Locale.CHINA).format(new Date(item.optLong("created")));
        TextView caption = label(timeText, 11, MUTED);
        caption.setPadding(dp(4), 0, dp(4), dp(3));
        LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(-2, -2);
        clp.gravity = mine ? Gravity.END : Gravity.START;
        outer.addView(caption, clp);

        int maxBubbleW = getResources().getDisplayMetrics().widthPixels - dp(84);

        if (!isFile) {
            // Crisp iMessage text bubble
            String text = item.optString("text");
            TextView content = label(text, 15.5f, mine ? Color.WHITE : INK);
            content.setTextIsSelectable(true);
            content.setMaxWidth(maxBubbleW);
            content.setLineSpacing(dp(3), 1);
            content.setPadding(dp(14), dp(10), dp(14), dp(10));
            content.setBackground(rounded(mine ? BLUE : BUBBLE_PEER, 18));
            LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(-2, -2);
            blp.gravity = mine ? Gravity.END : Gravity.START;
            outer.addView(content, blp);

            LinearLayout actions = new LinearLayout(this);
            actions.setOrientation(LinearLayout.HORIZONTAL);
            LinearLayout.LayoutParams alp = new LinearLayout.LayoutParams(-2, -2);
            alp.topMargin = dp(5);
            alp.gravity = mine ? Gravity.END : Gravity.START;
            Button copy = chip("复制文字", SOFT, INK);
            copy.setOnClickListener(v -> {
                try {
                    ClipData clip = ClipData.newPlainText("近传文字", text);
                    if (Build.VERSION.SDK_INT >= 33) {
                        PersistableBundle extra = new PersistableBundle();
                        extra.putBoolean(ClipDescription.EXTRA_IS_SENSITIVE, true);
                        clip.getDescription().setExtras(extra);
                    }
                    ((ClipboardManager) getSystemService(CLIPBOARD_SERVICE)).setPrimaryClip(clip);
                    toast("文字已复制");
                } catch (Exception ex) { toast("复制失败"); }
            });
            actions.addView(copy);
            Button save = chip("保存文字", SOFT, INK);
            save.setOnClickListener(v -> {
                if (transferring) { toast("请等待当前传输完成"); return; }
                textToSave = text;
                Intent intent = new Intent(Intent.ACTION_CREATE_DOCUMENT).setType("text/plain")
                    .addCategory(Intent.CATEGORY_OPENABLE)
                    .putExtra(Intent.EXTRA_TITLE, "近传文字-" + item.optLong("created") + ".txt");
                startActivityForResult(intent, 22);
            });
            actions.addView(save);
            outer.addView(actions, alp);
        } else {
            // Clean Apple file / image card
            final String fid = item.optString("id");
            final String fname = item.optString("name");
            final long fsize = item.optLong("size", 0);
            final String mime = fileMime(fname);
            final boolean isImg = mime.startsWith("image/") || isPreviewableImage(fname);

            LinearLayout fileBox = new LinearLayout(this);
            fileBox.setOrientation(LinearLayout.VERTICAL);
            fileBox.setPadding(dp(12), dp(12), dp(12), dp(10));
            fileBox.setBackground(rounded(mine ? BLUE_SOFT : BG, 16, mine ? Color.rgb(207, 226, 255) : HAIRLINE, 1));
            LinearLayout.LayoutParams fbp = new LinearLayout.LayoutParams(-2, -2);
            fbp.gravity = mine ? Gravity.END : Gravity.START;

            final ImageView thumbView = new ImageView(this);
            thumbView.setScaleType(ImageView.ScaleType.CENTER_CROP);
            thumbView.setVisibility(View.GONE);
            thumbView.setOutlineProvider(new ViewOutlineProvider() {
                public void getOutline(View view, Outline outline) {
                    outline.setRoundRect(0, 0, view.getWidth(), view.getHeight(), dp(12));
                }
            });
            thumbView.setClipToOutline(true);
            LinearLayout.LayoutParams tvp = new LinearLayout.LayoutParams(Math.min(maxBubbleW - dp(24), dp(220)), dp(165));
            tvp.bottomMargin = dp(8);
            fileBox.addView(thumbView, tvp);

            TextView nameView = label(fname, 14.5f, INK);
            nameView.setTypeface(null, Typeface.BOLD);
            nameView.setMaxWidth(maxBubbleW - dp(24));
            fileBox.addView(nameView);

            String sizeLabel = fsize > 0 ? formatSize(fsize) : "共享文件";
            TextView meta = label(sizeLabel, 12, MUTED);
            meta.setPadding(0, dp(3), 0, 0);
            fileBox.addView(meta);
            outer.addView(fileBox, fbp);

            // Auto-load image preview if <= 8 MB, or offer manual load button for huge photos
            if (isPreviewableImage(fname)) {
                if (fsize <= 8L * 1024L * 1024L) {
                    loadImageThumbnail(fid, fname, thumbView);
                } else {
                    Button loadBtn = chip("加载大图预览", SOFT, BLUE);
                    loadBtn.setOnClickListener(v -> {
                        loadBtn.setVisibility(View.GONE);
                        loadImageThumbnail(fid, fname, thumbView);
                    });
                    fileBox.addView(loadBtn);
                }
            }

            LinearLayout actions = new LinearLayout(this);
            actions.setOrientation(LinearLayout.HORIZONTAL);
            LinearLayout.LayoutParams alp = new LinearLayout.LayoutParams(-2, -2);
            alp.topMargin = dp(5);
            alp.gravity = mine ? Gravity.END : Gravity.START;

            if (isImg && Build.VERSION.SDK_INT >= 29) {
                Button galleryBtn = chip("存到相册", BLUE_SOFT, BLUE);
                galleryBtn.setOnClickListener(v -> saveImageToGallery(fid, fname, mime));
                actions.addView(galleryBtn);
            }
            Button saveBtn = chip(isImg ? "另存为" : "下载文件", isImg && Build.VERSION.SDK_INT >= 29 ? SOFT : BLUE_SOFT, isImg && Build.VERSION.SDK_INT >= 29 ? INK : BLUE);
            saveBtn.setOnClickListener(v -> {
                if (transferring) { toast("请等待当前传输完成"); return; }
                fileToSave = fid;
                fileNameToSave = fname;
                Intent intent = new Intent(Intent.ACTION_CREATE_DOCUMENT).setType(mime)
                    .addCategory(Intent.CATEGORY_OPENABLE).putExtra(Intent.EXTRA_TITLE, fname);
                startActivityForResult(intent, 21);
            });
            actions.addView(saveBtn);
            outer.addView(actions, alp);
        }
        return outer;
    }

    Button chip(String title, int bgColor, int fgColor) {
        Button b = pillButton(title, bgColor, fgColor, 30);
        b.setTextSize(12);
        b.setPadding(dp(11), 0, dp(11), 0);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(-2, dp(30));
        lp.rightMargin = dp(6);
        b.setLayoutParams(lp);
        return b;
    }

    void loadImageThumbnail(String fileId, String name, ImageView target) {
        if (!previewRequested.add(fileId)) return;
        previewPool.execute(() -> {
            HttpsURLConnection conn = null;
            try {
                conn = connection("/api/files/" + fileId + "?preview=1", "GET", 10000, 30000);
                if (conn.getResponseCode() != 200) return;
                byte[] bytes;
                boolean isEnc = "1".equals(conn.getHeaderField("X-JC-E2EE"));
                if (isEnc) {
                    byte[] key = e2eeKey;
                    if (key == null) return;
                    try (InputStream in = conn.getInputStream(); ByteArrayOutputStream out = new ByteArrayOutputStream()) {
                        E2eeCrypto.decryptFileStream(key, in, out, p -> {
                            if (p > 20 * 1024 * 1024) throw new IOException("预览图过大");
                        });
                        bytes = out.toByteArray();
                    }
                } else {
                    try (InputStream in = conn.getInputStream(); ByteArrayOutputStream out = new ByteArrayOutputStream()) {
                        byte[] buf = new byte[16384];
                        int n;
                        while ((n = in.read(buf)) != -1) {
                            if (out.size() + n > 20 * 1024 * 1024) return;
                            out.write(buf, 0, n);
                        }
                        bytes = out.toByteArray();
                    }
                }
                BitmapFactory.Options bounds = new BitmapFactory.Options();
                bounds.inJustDecodeBounds = true;
                BitmapFactory.decodeByteArray(bytes, 0, bytes.length, bounds);
                int sample = 1;
                while ((bounds.outWidth / sample) > 900 || (bounds.outHeight / sample) > 900) sample *= 2;
                BitmapFactory.Options opts = new BitmapFactory.Options();
                opts.inSampleSize = sample;
                Bitmap decoded = BitmapFactory.decodeByteArray(bytes, 0, bytes.length, opts);
                if (decoded == null) return;
                final Bitmap bmp = applyExifOrientation(bytes, decoded);
                runOnUiThread(() -> {
                    target.setImageBitmap(bmp);
                    target.setVisibility(View.VISIBLE);
                    target.setOnClickListener(v -> showImageDialog(name, bmp));
                });
            } catch (Exception ignored) {
                previewRequested.remove(fileId);
            } finally { if (conn != null) conn.disconnect(); }
        });
    }

    Bitmap applyExifOrientation(byte[] bytes, Bitmap src) {
        try {
            android.media.ExifInterface exif = new android.media.ExifInterface(new ByteArrayInputStream(bytes));
            int orientation = exif.getAttributeInt(android.media.ExifInterface.TAG_ORIENTATION, android.media.ExifInterface.ORIENTATION_NORMAL);
            Matrix matrix = new Matrix();
            if (orientation == android.media.ExifInterface.ORIENTATION_ROTATE_90) matrix.postRotate(90);
            else if (orientation == android.media.ExifInterface.ORIENTATION_ROTATE_180) matrix.postRotate(180);
            else if (orientation == android.media.ExifInterface.ORIENTATION_ROTATE_270) matrix.postRotate(270);
            else if (orientation == android.media.ExifInterface.ORIENTATION_FLIP_HORIZONTAL) matrix.preScale(-1, 1);
            else if (orientation == android.media.ExifInterface.ORIENTATION_FLIP_VERTICAL) matrix.preScale(1, -1);
            else return src;
            Bitmap rotated = Bitmap.createBitmap(src, 0, 0, src.getWidth(), src.getHeight(), matrix, true);
            if (rotated != src) src.recycle();
            return rotated;
        } catch (Exception ignored) {
            return src;
        }
    }

    void showImageDialog(String title, Bitmap bmp) {
        Dialog dlg = new Dialog(this, android.R.style.Theme_Black_NoTitleBar_Fullscreen);
        FrameLayout box = new FrameLayout(this);
        box.setBackgroundColor(Color.BLACK);
        ImageView iv = new ImageView(this);
        iv.setImageBitmap(bmp);
        iv.setScaleType(ImageView.ScaleType.FIT_CENTER);
        iv.setOnClickListener(v -> dlg.dismiss());
        box.addView(iv, new FrameLayout.LayoutParams(-1, -1));
        TextView cap = label(title + "（轻触关闭）", 13, Color.WHITE);
        cap.setPadding(dp(14), dp(8), dp(14), dp(8));
        cap.setBackground(rounded(Color.argb(140, 0, 0, 0), 14));
        FrameLayout.LayoutParams cp = new FrameLayout.LayoutParams(-2, -2, Gravity.BOTTOM | Gravity.CENTER_HORIZONTAL);
        cp.bottomMargin = dp(32);
        box.addView(cap, cp);
        dlg.setContentView(box);
        dlg.show();
    }

    String fileMime(String name) {
        int dot = name.lastIndexOf('.');
        String extension = dot < 0 ? "" : name.substring(dot + 1).toLowerCase(Locale.ROOT);
        String mime = android.webkit.MimeTypeMap.getSingleton().getMimeTypeFromExtension(extension);
        return mime == null ? "application/octet-stream" : mime;
    }

    // === MESSAGING & FILE TRANSFERS (CONCURRENT + PROGRESS + CANCEL) ===
    void sendMessage() {
        final String text = editor.getText().toString();
        if (text.trim().isEmpty() || sendingMsg) return;
        if (text.length() > 10000) { toast("消息最多 10000 字"); return; }
        if (!text.equals(pendingText)) { pendingText = text; pendingId = UUID.randomUUID().toString().replace("-", ""); }
        sendingMsg = true;
        send.setEnabled(false);
        apiPool.execute(() -> {
            try {
                json("/api/messages", new JSONObject().put("id", pendingId).put("text", text), 15000);
                runOnUiThread(() -> {
                    if (editor.getText().toString().equals(text)) editor.setText("");
                    pendingText = "";
                });
            } catch (Exception ex) {
                runOnUiThread(() -> toast("发送失败：" + safeError(ex)));
            } finally {
                sendingMsg = false;
                runOnUiThread(() -> { if (send != null) send.setEnabled(true); });
            }
        });
    }

    public void onActivityResult(int request, int result, Intent data) {
        super.onActivityResult(request, result, data);
        if (result != RESULT_OK || data == null) return;
        if (request == 20) {
            ArrayList<Uri> uris = new ArrayList<>();
            if (data.getClipData() != null) {
                ClipData cd = data.getClipData();
                for (int i = 0; i < cd.getItemCount(); i++) uris.add(cd.getItemAt(i).getUri());
            } else if (data.getData() != null) {
                uris.add(data.getData());
            }
            if (!uris.isEmpty()) uploadBatch(uris);
        } else if (request == 21 && data.getData() != null) {
            downloadToUri(data.getData(), fileToSave, fileNameToSave);
        } else if (request == 22 && data.getData() != null) {
            saveText(data.getData(), textToSave);
        }
    }

    void showProgress(String labelText, int pct) {
        runOnUiThread(() -> {
            if (progressBarBox == null) return;
            progressBarBox.setVisibility(View.VISIBLE);
            progressText.setText(labelText);
            transferProgress.setProgress(Math.max(0, Math.min(100, pct)));
        });
    }

    void hideProgress() {
        runOnUiThread(() -> {
            if (progressBarBox != null) progressBarBox.setVisibility(View.GONE);
        });
    }

    void saveText(Uri destination, String text) {
        transferPool.execute(() -> {
            try {
                if (text == null) throw new IOException("文字已失效，请重新选择消息");
                try (OutputStream out = getContentResolver().openOutputStream(destination, "wt")) {
                    if (out == null) throw new IOException("无法写入所选位置");
                    out.write(new byte[]{(byte) 0xef, (byte) 0xbb, (byte) 0xbf});
                    out.write(text.getBytes(StandardCharsets.UTF_8));
                }
                runOnUiThread(() -> toast("文字已保存"));
            } catch (Exception ex) {
                try { android.provider.DocumentsContract.deleteDocument(getContentResolver(), destination); } catch (Exception ignored) {}
                runOnUiThread(() -> toast(safeError(ex)));
            }
        });
    }

    void uploadBatch(final List<Uri> uris) {
        if (transferring) { toast("请等待当前传输完成"); return; }
        transferring = true;
        cancelTransfer = false;
        transferPool.execute(() -> {
            int sentCount = 0;
            try {
                for (int idx = 0; idx < uris.size(); idx++) {
                    if (cancelTransfer) throw new IOException("已取消发送");
                    uploadOne(uris.get(idx), idx + 1, uris.size());
                    sentCount++;
                }
                final int count = sentCount;
                runOnUiThread(() -> toast(count > 1 ? ("已发送 " + count + " 个文件") : "文件已发送"));
            } catch (Exception ex) {
                runOnUiThread(() -> toast(safeError(ex)));
            } finally {
                transferring = false;
                cancelTransfer = false;
                hideProgress();
            }
        });
    }

    void uploadOne(Uri uri, int index, int totalCount) throws Exception {
        File temp = null;
        HttpsURLConnection conn = null;
        try {
            String name = "文件";
            long size = -1;
            try (Cursor c = getContentResolver().query(uri, null, null, null, null)) {
                if (c != null && c.moveToFirst()) {
                    int n = c.getColumnIndex(OpenableColumns.DISPLAY_NAME), s = c.getColumnIndex(OpenableColumns.SIZE);
                    if (n >= 0 && !c.isNull(n)) name = c.getString(n);
                    if (s >= 0 && !c.isNull(s)) size = c.getLong(s);
                }
            }
            InputStream source;
            if (size < 0) {
                temp = File.createTempFile("upload-", ".part", getCacheDir());
                try (InputStream in = getContentResolver().openInputStream(uri); OutputStream out = new FileOutputStream(temp)) {
                    copyWithProgress(in, out, -1, "↑ 准备中 " + name);
                }
                size = temp.length();
                source = new FileInputStream(temp);
            } else {
                source = getContentResolver().openInputStream(uri);
            }
            String prefix = totalCount > 1 ? ("↑ (" + index + "/" + totalCount + ") ") : "↑ 发送 ";
            showProgress(prefix + name + " · 0%", 0);
            final long finalSize = size;
            final String progressLabelPrefix = prefix + name;
            byte[] key = e2eeKey;
            if (key != null && key.length == 32) {
                byte[] metaUtf8 = new JSONObject().put("name", name).put("size", finalSize).toString().getBytes(StandardCharsets.UTF_8);
                long wireLen = E2eeCrypto.calcEncryptedStreamLength(metaUtf8.length, finalSize);
                conn = connection("/api/upload?e2ee=1", "POST", 15000, 300000);
                conn.setDoOutput(true);
                conn.setRequestProperty("Content-Type", "application/octet-stream");
                conn.setFixedLengthStreamingMode(wireLen);
                final long started = SystemClock.elapsedRealtime();
                final long[] lastUi = new long[]{0};
                try (InputStream in = source; OutputStream out = conn.getOutputStream()) {
                    E2eeCrypto.encryptFileStream(key, metaUtf8, in, finalSize, out, done -> {
                        if (cancelTransfer) throw new IOException("已取消传输");
                        updateTransferProgress(done, finalSize, started, lastUi, progressLabelPrefix);
                    });
                }
            } else {
                conn = connection("/api/upload?name=" + URLEncoder.encode(name, "UTF-8"), "POST", 15000, 300000);
                conn.setDoOutput(true);
                conn.setRequestProperty("Content-Type", "application/octet-stream");
                conn.setFixedLengthStreamingMode(finalSize);
                try (InputStream in = source; OutputStream out = conn.getOutputStream()) {
                    copyWithProgress(in, out, finalSize, progressLabelPrefix);
                }
            }
            if (conn.getResponseCode() != 201) throw new IOException("发送失败，请重试");
        } finally {
            if (conn != null) conn.disconnect();
            if (temp != null) temp.delete();
        }
    }

    void updateTransferProgress(long done, long totalSize, long started, long[] lastUi, String prefix) {
        long now = SystemClock.elapsedRealtime();
        if (now - lastUi[0] >= 200 || (totalSize > 0 && done >= totalSize)) {
            lastUi[0] = now;
            long elapsedMs = Math.max(100, now - started);
            long speed = done * 1000L / elapsedMs;
            int pct = totalSize > 0 ? (int) Math.min(100, done * 100L / totalSize) : 0;
            String msg = totalSize > 0
                ? (prefix + " · " + pct + "% · " + formatSize(speed) + "/s")
                : (prefix + " · " + formatSize(done));
            showProgress(msg, pct);
        }
    }

    void readStreamToOutput(HttpsURLConnection conn, OutputStream out, String prefix) throws Exception {
        boolean isEnc = "1".equals(conn.getHeaderField("X-JC-E2EE"));
        if (isEnc) {
            byte[] key = e2eeKey;
            if (key == null) throw new IOException("缺少端到端解密密钥，请重新扫码");
            final long started = SystemClock.elapsedRealtime();
            final long[] lastUi = new long[]{0};
            final long[] written = new long[]{0};
            try (InputStream in = conn.getInputStream()) {
                String metaJson = E2eeCrypto.decryptFileStream(key, in, out, done -> {
                    if (cancelTransfer) throw new IOException("已取消传输");
                    written[0] = done;
                    updateTransferProgress(done, -1, started, lastUi, prefix);
                });
                JSONObject meta = new JSONObject(metaJson);
                long expectedPlain = meta.optLong("size", -1);
                if (expectedPlain >= 0 && written[0] != expectedPlain) {
                    throw new IOException("加密文件传输不完整，请重试");
                }
            }
        } else {
            long expected = conn.getContentLengthLong();
            long actual;
            try (InputStream in = conn.getInputStream()) {
                actual = copyWithProgress(in, out, expected, prefix);
            }
            if (expected >= 0 && actual != expected) throw new IOException("文件传输中断，请重新保存");
        }
    }

    void saveImageToGallery(String fileId, String name, String mime) {
        if (transferring) { toast("请等待当前传输完成"); return; }
        transferring = true;
        cancelTransfer = false;
        transferPool.execute(() -> {
            HttpsURLConnection conn = null;
            Uri itemUri = null;
            try {
                showProgress("↓ 保存图片 " + name, 0);
                conn = connection("/api/files/" + fileId, "GET", 15000, 300000);
                if (conn.getResponseCode() != 200) throw new IOException("文件已失效或连接已撤销");
                ContentValues values = new ContentValues();
                values.put(MediaStore.MediaColumns.DISPLAY_NAME, name);
                values.put(MediaStore.MediaColumns.MIME_TYPE, mime.startsWith("image/") ? mime : "image/png");
                values.put(MediaStore.MediaColumns.RELATIVE_PATH, Environment.DIRECTORY_PICTURES + "/近传");
                values.put(MediaStore.MediaColumns.IS_PENDING, 1);
                itemUri = getContentResolver().insert(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, values);
                if (itemUri == null) throw new IOException("无法写入系统相册");
                try (OutputStream out = getContentResolver().openOutputStream(itemUri)) {
                    if (out == null) throw new IOException("无法写入系统相册");
                    readStreamToOutput(conn, out, "↓ 存到相册 " + name);
                }
                values.clear();
                values.put(MediaStore.MediaColumns.IS_PENDING, 0);
                getContentResolver().update(itemUri, values, null, null);
                runOnUiThread(() -> toast("已保存到系统相册（Pictures/近传）"));
            } catch (Exception ex) {
                if (itemUri != null) try { getContentResolver().delete(itemUri, null, null); } catch (Exception ignored) {}
                runOnUiThread(() -> toast(safeError(ex)));
            } finally {
                if (conn != null) conn.disconnect();
                transferring = false;
                cancelTransfer = false;
                hideProgress();
            }
        });
    }

    void downloadToUri(Uri destination, String id, String name) {
        if (transferring) { toast("请等待当前传输完成"); return; }
        transferring = true;
        cancelTransfer = false;
        transferPool.execute(() -> {
            HttpsURLConnection conn = null;
            try {
                String labelName = name == null ? "文件" : name;
                showProgress("↓ 下载 " + labelName + " · 0%", 0);
                conn = connection("/api/files/" + id, "GET", 15000, 300000);
                if (conn.getResponseCode() != 200) throw new IOException("文件已失效或连接已撤销");
                try (OutputStream out = getContentResolver().openOutputStream(destination, "wt")) {
                    if (out == null) throw new IOException("无法写入所选位置");
                    readStreamToOutput(conn, out, "↓ 下载 " + labelName);
                }
                runOnUiThread(() -> toast("文件已保存"));
            } catch (Exception ex) {
                try { android.provider.DocumentsContract.deleteDocument(getContentResolver(), destination); } catch (Exception ignored) {}
                runOnUiThread(() -> toast(safeError(ex)));
            } finally {
                if (conn != null) conn.disconnect();
                transferring = false;
                cancelTransfer = false;
                hideProgress();
            }
        });
    }

    long copyWithProgress(InputStream in, OutputStream out, long totalSize, String prefix) throws IOException {
        if (in == null || out == null) throw new IOException("无法读写所选文件");
        byte[] buffer = new byte[262144];
        long total = 0;
        long started = SystemClock.elapsedRealtime();
        long lastUi = 0;
        int n;
        while ((n = in.read(buffer)) != -1) {
            if (cancelTransfer) throw new IOException("已取消传输");
            out.write(buffer, 0, n);
            total += n;
            long now = SystemClock.elapsedRealtime();
            if (now - lastUi >= 200) {
                lastUi = now;
                long elapsedMs = Math.max(100, now - started);
                long speed = total * 1000L / elapsedMs;
                int pct = totalSize > 0 ? (int) Math.min(100, total * 100L / totalSize) : 0;
                String msg = totalSize > 0
                    ? (prefix + " · " + pct + "% · " + formatSize(speed) + "/s")
                    : (prefix + " · " + formatSize(total));
                showProgress(msg, pct);
            }
        }
        return total;
    }

    String safeError(Exception ex) {
        return ex instanceof SSLException
            ? (pin.isEmpty() ? "公网隧道证书校验失败，已阻止连接。" : "电脑证书校验失败，已阻止连接。")
            : (ex.getMessage() == null ? "连接失败" : ex.getMessage());
    }

    void toast(String text) { Toast.makeText(this, text, Toast.LENGTH_LONG).show(); }
}
