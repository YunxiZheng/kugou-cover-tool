package com.kugou.cover;

import android.app.Activity;
import android.content.ContentValues;
import android.content.pm.PackageManager;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Color;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.os.Handler;
import android.os.Looper;
import android.provider.MediaStore;
import android.text.InputType;
import android.view.Gravity;
import android.view.View;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.util.ArrayList;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

public class MainActivity extends Activity {

    private static final String MOBILE_UA =
            "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 " +
            "(KHTML, like Gecko) Version/17.0 Mobile/15E148 Safari/604.1";

    private EditText input;
    private CheckBox chkBig, chkSmall;
    private Button btnGo, btnSave;
    private ProgressBar progress;
    private TextView status, logView;
    private ImageView preview;

    private final Handler ui = new Handler(Looper.getMainLooper());
    private final List<Cover> covers = new ArrayList<Cover>();
    private final StringBuilder logBuf = new StringBuilder();
    private boolean busy = false;

    private static class Cover {
        String name;
        String song;
        String artist;
        Bitmap bitmapBig;
        Bitmap bitmapSmall;
        byte[] bytesBig;
        byte[] bytesSmall;
        String error;
    }

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        buildUi();
    }

    private int dp(int v) {
        return (int) (v * getResources().getDisplayMetrics().density + 0.5f);
    }

    /** 线程安全地写日志：后台线程只能改缓冲区，控件更新一律 post 到主线程 */
    private void logLine(final String s) {
        final String snapshot;
        synchronized (logBuf) {
            logBuf.append(s).append('\n');
            if (logBuf.length() > 20000) logBuf.delete(0, logBuf.length() - 20000);
            snapshot = logBuf.toString();
        }
        ui.post(new Runnable() {
            public void run() {
                if (logView != null) logView.setText(snapshot);
            }
        });
    }

    private void buildUi() {
        ScrollView scroll = new ScrollView(this);
        scroll.setBackgroundColor(Color.parseColor("#F6F7FB"));

        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        int pad = dp(18);
        root.setPadding(pad, dp(20), pad, dp(28));
        scroll.addView(root);

        TextView title = new TextView(this);
        title.setText("酷狗封面提取");
        title.setTextSize(22);
        title.setTextColor(Color.parseColor("#1D2330"));
        title.setTypeface(null, android.graphics.Typeface.BOLD);
        root.addView(title);

        TextView sub = new TextView(this);
        sub.setText("粘贴酷狗歌曲分享链接，选尺寸，点提取");
        sub.setTextSize(13);
        sub.setTextColor(Color.parseColor("#6B7488"));
        sub.setPadding(0, dp(4), 0, dp(14));
        root.addView(sub);

        input = new EditText(this);
        input.setHint("https://m.kugou.com/share/song.html?chain=...");
        input.setHintTextColor(Color.parseColor("#A9B0C0"));
        input.setTextSize(14);
        input.setTextColor(Color.parseColor("#1D2330"));
        input.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_MULTI_LINE);
        input.setMinLines(2);
        input.setMaxLines(4);
        input.setBackgroundColor(Color.WHITE);
        input.setPadding(dp(12), dp(10), dp(12), dp(10));
        root.addView(input, new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT));

        LinearLayout opts = new LinearLayout(this);
        opts.setOrientation(LinearLayout.HORIZONTAL);
        opts.setPadding(0, dp(12), 0, dp(12));
        chkBig = new CheckBox(this);
        chkBig.setText("4096 高清");
        chkBig.setChecked(true);
        chkBig.setTextSize(14);
        chkSmall = new CheckBox(this);
        chkSmall.setText("1000 标准");
        chkSmall.setChecked(true);
        chkSmall.setTextSize(14);
        chkSmall.setPadding(dp(18), 0, 0, 0);
        opts.addView(chkBig);
        opts.addView(chkSmall);
        root.addView(opts);

        btnGo = new Button(this);
        btnGo.setText("提取封面");
        btnGo.setTextSize(16);
        btnGo.setTextColor(Color.WHITE);
        btnGo.setBackgroundColor(Color.parseColor("#3B6CF6"));
        root.addView(btnGo, new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, dp(50)));

        progress = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        progress.setIndeterminate(true);
        progress.setVisibility(View.GONE);
        LinearLayout.LayoutParams plp = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, dp(4));
        plp.topMargin = dp(10);
        root.addView(progress, plp);

        status = new TextView(this);
        status.setText("等待输入链接");
        status.setTextSize(13);
        status.setTextColor(Color.parseColor("#5A6478"));
        status.setPadding(0, dp(12), 0, dp(6));
        root.addView(status);

        preview = new ImageView(this);
        preview.setScaleType(ImageView.ScaleType.FIT_CENTER);
        preview.setBackgroundColor(Color.WHITE);
        LinearLayout.LayoutParams ilp = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, dp(220));
        ilp.topMargin = dp(8);
        root.addView(preview, ilp);

        btnSave = new Button(this);
        btnSave.setText("保存到相册");
        btnSave.setTextSize(16);
        btnSave.setTextColor(Color.WHITE);
        btnSave.setBackgroundColor(Color.parseColor("#14804A"));
        btnSave.setEnabled(false);
        LinearLayout.LayoutParams slp = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, dp(50));
        slp.topMargin = dp(12);
        root.addView(btnSave, slp);

        TextView logTitle = new TextView(this);
        logTitle.setText("运行日志（出错时请把这部分发给我）");
        logTitle.setTextSize(12);
        logTitle.setTextColor(Color.parseColor("#98A0B3"));
        logTitle.setPadding(0, dp(16), 0, dp(6));
        root.addView(logTitle);

        logView = new TextView(this);
        logView.setTextSize(10);
        logView.setTextColor(Color.parseColor("#5A6478"));
        logView.setBackgroundColor(Color.parseColor("#FFFFFF"));
        logView.setPadding(dp(10), dp(10), dp(10), dp(10));
        logView.setTextIsSelectable(true);
        logView.setText("(还没有日志)");
        root.addView(logView, new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT));

        TextView foot = new TextView(this);
        foot.setText("图片取自酷狗 CDN 原始文件 · 无需登录");
        foot.setTextSize(11);
        foot.setTextColor(Color.parseColor("#98A0B3"));
        foot.setGravity(Gravity.CENTER);
        foot.setPadding(0, dp(16), 0, 0);
        root.addView(foot);

        setContentView(scroll);

        btnGo.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { startExtract(); }
        });
        btnSave.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { saveAll(); }
        });
    }

    // ---------------- 提取 ----------------

    private static String extractChain(String text) {
        if (text == null) return null;
        Matcher m = Pattern.compile("chain=([A-Za-z0-9]+)").matcher(text);
        if (m.find()) return m.group(1);
        String t = text.trim();
        if (Pattern.matches("^[A-Za-z0-9]{8,24}$", t)) return t;
        return null;
    }

    private void startExtract() {
        if (busy) return;
        String raw = input.getText().toString();
        LinkedHashSet<String> chains = new LinkedHashSet<String>();
        for (String line : raw.split("[\\r\\n]+")) {
            String c = extractChain(line);
            if (c != null) chains.add(c);
        }
        if (chains.isEmpty()) {
            toast("没有识别到链接，请粘贴酷狗分享链接");
            return;
        }
        if (!chkBig.isChecked() && !chkSmall.isChecked()) {
            toast("请至少选一种尺寸");
            return;
        }

        final List<String> list = new ArrayList<String>(chains);
        final boolean wantBig = chkBig.isChecked();
        final boolean wantSmall = chkSmall.isChecked();

        busy = true;
        btnGo.setEnabled(false);
        btnSave.setEnabled(false);
        btnGo.setText("提取中…");
        progress.setVisibility(View.VISIBLE);
        status.setTextColor(Color.parseColor("#5A6478"));
        status.setText("共 " + list.size() + " 首，开始提取…");
        covers.clear();
        preview.setImageBitmap(null);
        synchronized (logBuf) { logBuf.setLength(0); }
        logLine("Android " + Build.VERSION.RELEASE + " (API " + Build.VERSION.SDK_INT + ")");
        logLine("解析到 " + list.size() + " 条链接");

        new Thread(new Runnable() {
            public void run() {
                for (int i = 0; i < list.size(); i++) {
                    final String chain = list.get(i);
                    final int idx = i;
                    ui.post(new Runnable() {
                        public void run() {
                            status.setText("正在提取 " + (idx + 1) + "/" + list.size() + "：" + chain);
                            logLine("── [" + (idx + 1) + "/" + list.size() + "] chain=" + chain);
                        }
                    });
                    final Cover c = fetchOne(chain, wantBig, wantSmall);
                    covers.add(c);
                    ui.post(new Runnable() {
                        public void run() {
                            logLine(c.error == null ? "   成功：" + c.name : "   失败：" + c.error);
                            if (c.error != null) {
                                status.setTextColor(Color.parseColor("#C0392B"));
                                status.setText("失败：" + c.error);
                            } else {
                                status.setTextColor(Color.parseColor("#14804A"));
                                status.setText("完成 " + (idx + 1) + "/" + list.size() + "：" + c.name);
                                if (c.bitmapSmall != null) preview.setImageBitmap(c.bitmapSmall);
                                else if (c.bitmapBig != null) preview.setImageBitmap(c.bitmapBig);
                            }
                        }
                    });
                }
                ui.post(new Runnable() {
                    public void run() {
                        busy = false;
                        btnGo.setEnabled(true);
                        btnGo.setText("提取封面");
                        progress.setVisibility(View.GONE);
                        int ok = 0;
                        for (Cover c : covers) if (c.error == null) ok++;
                        if (ok > 0) {
                            btnSave.setEnabled(true);
                            status.setTextColor(Color.parseColor("#14804A"));
                            status.setText("完成：成功 " + ok + " 首" +
                                    (ok < covers.size() ? "，失败 " + (covers.size() - ok) + " 首（原因见下方日志）" : "") +
                                    "，点下面按钮保存到相册");
                        } else {
                            status.setTextColor(Color.parseColor("#C0392B"));
                            status.setText("全部失败，失败原因见下方日志");
                        }
                    }
                });
            }
        }).start();
    }

    private Cover fetchOne(String chain, boolean wantBig, boolean wantSmall) {
        Cover c = new Cover();
        try {
            String shareUrl = "https://m.kugou.com/share/song.html?chain=" + chain;
            String page = httpText(shareUrl, c);
            if (page == null) {
                c.error = "页面为空";
                return c;
            }
            if (page.contains("<title>Error</title>")) {
                c.error = "酷狗返回 Error 页：链接已失效，请在 App 里重新分享";
                return c;
            }
            String flat = page.replace("\\/", "/");
            c.song = unescape(pick(flat, "\"songname\"\\s*:\\s*\"([^\"]+)\""));
            if (c.song == null) c.song = unescape(pick(flat, "\"songName\"\\s*:\\s*\"([^\"]+)\""));
            if (c.song == null) c.song = unescape(pick(flat, "newui-songname\"[^>]*>([^<]+)<"));
            if (c.song == null) c.song = unescape(pick(flat, "<title>([^<\\-]{1,80})-酷狗音乐</title>"));
            c.artist = unescape(pick(flat, "\"author_name\"\\s*:\\s*\"([^\"]+)\""));
            if (c.artist == null) c.artist = unescape(pick(flat, "\"singername\"\\s*:\\s*\"([^\"]+)\""));
            String cover = pick(flat, "\"album_img\"\\s*:\\s*\"([^\"]+)\"");
            if (c.song == null || c.artist == null || cover == null) {
                c.error = "页面里没解析到歌曲信息（songname=" + c.song + ", author=" + c.artist + ", cover=" + cover + "）";
                return c;
            }
            c.name = safe(c.artist + " - " + c.song);

            if (wantBig) {
                int[] tried = {4096, 3000, 2000};
                for (int size : tried) {
                    try {
                        c.bytesBig = httpBytes(cover.replace("{size}", String.valueOf(size)), c);
                        c.bitmapBig = BitmapFactory.decodeByteArray(c.bytesBig, 0, c.bytesBig.length);
                        if (c.bitmapBig != null) break;
                    } catch (Exception ignore) { }
                }
            }
            if (wantSmall) {
                try {
                    c.bytesSmall = httpBytes(cover.replace("{size}", "1000"), c);
                    c.bitmapSmall = BitmapFactory.decodeByteArray(c.bytesSmall, 0, c.bytesSmall.length);
                } catch (Exception ignore) { }
            }
            if (c.bytesBig == null && c.bytesSmall == null) {
                c.error = "封面图片下载失败（两种尺寸都没取到）";
            }
            return c;
        } catch (Exception e) {
            c.error = e.getClass().getSimpleName() + ": " + (e.getMessage() == null ? "" : e.getMessage());
            return c;
        }
    }

    private static String pick(String text, String regex) {
        if (text == null) return null;
        Matcher m = Pattern.compile(regex).matcher(text);
        return m.find() ? m.group(1) : null;
    }

    private static String unescape(String s) {
        if (s == null) return null;
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < s.length(); i++) {
            char ch = s.charAt(i);
            if (ch == '\\' && i + 1 < s.length()) {
                char next = s.charAt(i + 1);
                if (next == 'u' && i + 5 < s.length()) {
                    try {
                        sb.append((char) Integer.parseInt(s.substring(i + 2, i + 6), 16));
                        i += 5;
                        continue;
                    } catch (NumberFormatException ignore) { }
                }
                if (next == '/') { sb.append('/'); i++; continue; }
                if (next == '"') { sb.append('"'); i++; continue; }
                if (next == '\\') { sb.append('\\'); i++; continue; }
            }
            sb.append(ch);
        }
        return sb.toString();
    }

    private static String safe(String s) {
        return s.replace("*", "＊").replaceAll("[\\\\/:*?\"<>|]", "_").trim();
    }

    private String httpText(String urlStr, Cover c) throws Exception {
        HttpURLConnection conn = null;
        try {
            conn = (HttpURLConnection) new URL(urlStr).openConnection();
            conn.setRequestProperty("User-Agent", MOBILE_UA);
            conn.setRequestProperty("Accept", "text/html,application/xhtml+xml,*/*");
            conn.setRequestProperty("Accept-Encoding", "identity");
            conn.setConnectTimeout(15000);
            conn.setReadTimeout(20000);
            conn.setInstanceFollowRedirects(true);
            int code = conn.getResponseCode();
            int len = conn.getContentLength();
            InputStream in = code >= 400 ? conn.getErrorStream() : conn.getInputStream();
            byte[] data = readAll(in);
            in.close();
            String text = new String(data, "UTF-8");
            String title = pick(text, "<title>([^<]{0,60})</title>");
            logLine("   GET 状态 " + code + "，长度 " + data.length + "，标题 " + title);
            return text;
        } catch (Exception e) {
            logLine("   GET 异常 " + e.getClass().getSimpleName() + ": " + e.getMessage());
            throw e;
        } finally {
            if (conn != null) conn.disconnect();
        }
    }

    private static byte[] readAll(InputStream in) throws Exception {
        if (in == null) return new byte[0];
        ByteArrayOutputStream bos = new ByteArrayOutputStream();
        byte[] buf = new byte[8192];
        int n;
        while ((n = in.read(buf)) > 0) bos.write(buf, 0, n);
        return bos.toByteArray();
    }

    private byte[] httpBytes(String urlStr, Cover c) throws Exception {
        Exception last = null;
        String[] variants = urlStr.startsWith("http://")
                ? new String[]{urlStr.replaceFirst("^http://", "https://"), urlStr}
                : new String[]{urlStr};
        for (String u : variants) {
            for (int attempt = 0; attempt < 3; attempt++) {
                HttpURLConnection conn = null;
                try {
                    conn = (HttpURLConnection) new URL(u).openConnection();
                    conn.setRequestProperty("User-Agent", "Mozilla/5.0");
                    conn.setRequestProperty("Accept-Encoding", "identity");
                    conn.setConnectTimeout(15000);
                    conn.setReadTimeout(25000);
                    int code = conn.getResponseCode();
                    if (code != 200) throw new Exception("HTTP " + code);
                    byte[] data = readAll(conn.getInputStream());
                    if (data.length > 2048 && (data[0] & 0xFF) == 0xFF && (data[1] & 0xFF) == 0xD8) {
                        logLine("   IMG " + u.substring(u.lastIndexOf('/') - 5) + "  " + data.length + " bytes");
                        return data;
                    }
                    throw new Exception("返回不是 JPEG（" + data.length + " 字节）");
                } catch (Exception e) {
                    last = e;
                    try { Thread.sleep(700L * (attempt + 1)); } catch (InterruptedException ignore) { }
                } finally {
                    if (conn != null) conn.disconnect();
                }
            }
        }
        logLine("   IMG 失败 " + (last == null ? "" : last.getClass().getSimpleName() + ": " + last.getMessage()));
        throw last == null ? new Exception("下载失败") : last;
    }

    // ---------------- 保存 ----------------

    private void saveAll() {
        int saved = 0, failed = 0;
        for (Cover c : covers) {
            if (c.error != null) continue;
            try {
                if (c.bytesBig != null) { saveImage(c.name + " 4096.jpg", c.bytesBig); saved++; }
                if (c.bytesSmall != null) { saveImage(c.name + " 1000.jpg", c.bytesSmall); saved++; }
            } catch (Exception e) {
                failed++;
                logLine("保存失败：" + e.getClass().getSimpleName() + ": " + e.getMessage());
            }
        }
        if (saved == 0) {
            toast("保存失败，请检查存储权限");
            return;
        }
        toast(Build.VERSION.SDK_INT >= 29
                ? "已保存 " + saved + " 张到相册 Pictures/酷狗封面"
                : "已保存 " + saved + " 张到相册");
        if (failed > 0) toast("有 " + failed + " 张保存失败");
    }

    private void saveImage(String fileName, byte[] data) throws Exception {
        if (Build.VERSION.SDK_INT >= 29) {
            ContentValues values = new ContentValues();
            values.put(MediaStore.Images.Media.DISPLAY_NAME, fileName);
            values.put(MediaStore.Images.Media.MIME_TYPE, "image/jpeg");
            values.put(MediaStore.Images.Media.RELATIVE_PATH, Environment.DIRECTORY_PICTURES + "/酷狗封面");
            Uri uri = getContentResolver().insert(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, values);
            if (uri == null) throw new Exception("无法创建媒体条目");
            OutputStream os = getContentResolver().openOutputStream(uri);
            os.write(data);
            os.flush();
            os.close();
        } else {
            if (Build.VERSION.SDK_INT >= 23 &&
                    checkSelfPermission(android.Manifest.permission.WRITE_EXTERNAL_STORAGE)
                            != PackageManager.PERMISSION_GRANTED) {
                requestPermissions(new String[]{android.Manifest.permission.WRITE_EXTERNAL_STORAGE}, 1);
                throw new Exception("需要存储权限，请授权后重试");
            }
            File dir = new File(Environment.getExternalStoragePublicDirectory(
                    Environment.DIRECTORY_PICTURES), "酷狗封面");
            if (!dir.exists()) dir.mkdirs();
            File f = new File(dir, fileName);
            FileOutputStream fos = new FileOutputStream(f);
            fos.write(data);
            fos.flush();
            fos.close();
            android.media.MediaScannerConnection.scanFile(this,
                    new String[]{f.getAbsolutePath()}, new String[]{"image/jpeg"}, null);
        }
    }

    private void toast(String msg) {
        Toast.makeText(this, msg, Toast.LENGTH_SHORT).show();
    }
}
