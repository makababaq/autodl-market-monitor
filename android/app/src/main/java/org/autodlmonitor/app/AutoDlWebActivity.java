package org.autodlmonitor.app;

import android.app.Activity;
import android.content.Intent;
import android.graphics.Bitmap;
import android.graphics.Color;
import android.net.Uri;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.view.Gravity;
import android.webkit.CookieManager;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebSettings;
import android.webkit.WebStorage;
import android.webkit.WebChromeClient;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;

import org.json.JSONObject;
import org.json.JSONException;
import org.json.JSONTokener;

import java.io.ByteArrayInputStream;
import java.io.IOException;
import java.io.InputStreamReader;
import java.nio.charset.StandardCharsets;
import java.util.Collections;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

public final class AutoDlWebActivity extends Activity {
    static final String MODE = "mode";
    static final String RENTAL = "rental";
    static final String TARGET = "target";
    private static final int NAVY = Color.rgb(22, 36, 54);
    private static final String LOGIN_GUIDANCE = "请在 AutoDL 官方页面完成手机号或密码登录，成功后自动返回。";
    private static final String PRESET_STATUS = "window.__autoDlRentalPreset";

    private final Handler ui = new Handler(Looper.getMainLooper());
    private final ExecutorService validator = Executors.newSingleThreadExecutor();
    private WebView browser;
    private TextView status;
    private boolean loginMode;
    private boolean closed;
    private boolean accepted;
    private boolean validating;
    private boolean rentalLoadFailed;
    private int rentalNavigation;
    private String target;
    private RentalPreset preset;
    private String lastChecked;
    private String pending;
    private final Runnable inspect = new Runnable() {
        @Override public void run() {
            if (closed || accepted || !loginMode) return;
            inspectSession();
            ui.postDelayed(this, 1000);
        }
    };

    @Override protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        loginMode = !RENTAL.equals(getIntent().getStringExtra(MODE));
        target = loginMode ? OfficialUrls.LOGIN : getIntent().getStringExtra(TARGET);
        if (!loginMode && !OfficialUrls.isRental(target)) {
            finish();
            return;
        }
        if (!loginMode) preset = MonitorEngine.get(this).rentalPreset();
        WebView.setWebContentsDebuggingEnabled(false);
        buildLayout();
        configureBrowser();
        if (loginMode) {
            WebStorage.getInstance().deleteAllData();
            CookieManager.getInstance().removeAllCookies(ignored -> {
                if (!closed) browser.loadUrl(OfficialUrls.LOCAL_SESSION);
            });
            ui.postDelayed(inspect, 1200);
        } else {
            openRental();
        }
    }

    private void buildLayout() {
        LinearLayout shell = new LinearLayout(this);
        shell.setOrientation(LinearLayout.VERTICAL);
        shell.setBackgroundColor(NAVY);

        LinearLayout toolbar = new LinearLayout(this);
        toolbar.setGravity(Gravity.CENTER_VERTICAL);
        toolbar.setPadding(dp(16), dp(5), dp(12), dp(5));
        TextView title = new TextView(this);
        title.setText(loginMode ? "AutoDL 官方登录" : "AutoDL 官方租用");
        title.setTextColor(Color.WHITE);
        title.setTextSize(18);
        toolbar.addView(title, new LinearLayout.LayoutParams(0, dp(46), 1));
        Button reload = new Button(this);
        reload.setText("刷新");
        toolbar.addView(reload);
        reload.setOnClickListener(view -> {
            lastChecked = null;
            if (loginMode) browser.loadUrl(OfficialUrls.LOGIN);
            else openRental();
        });
        if (!loginMode) {
            Button external = new Button(this);
            external.setText("浏览器打开");
            toolbar.addView(external);
            external.setOnClickListener(view -> {
                try { startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse(target))); }
                catch (Exception ex) { status.setText("浏览器暂不可用，请使用当前页面。"); }
            });
        }
        Button close = new Button(this);
        close.setText("返回");
        toolbar.addView(close);
        close.setOnClickListener(view -> finish());
        shell.addView(toolbar);

        browser = new WebView(this);
        shell.addView(browser, new LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, 0, 1));

        status = new TextView(this);
        status.setText(loginMode ? LOGIN_GUIDANCE : getString(R.string.rental_opening));
        status.setTextSize(13);
        status.setTextColor(Color.rgb(29, 42, 59));
        status.setBackgroundColor(Color.rgb(243, 246, 249));
        status.setGravity(Gravity.CENTER_VERTICAL);
        status.setPadding(dp(14), dp(7), dp(14), dp(7));
        shell.addView(status, new LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT));
        setContentView(shell);
        UiInsets.apply(shell);
    }

    private void configureBrowser() {
        WebSettings settings = browser.getSettings();
        settings.setJavaScriptEnabled(true);
        settings.setDomStorageEnabled(true);
        settings.setAllowFileAccess(false);
        settings.setAllowContentAccess(false);
        settings.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW);
        settings.setSaveFormData(false);
        settings.setCacheMode(WebSettings.LOAD_NO_CACHE);
        settings.setSupportZoom(true);
        settings.setBuiltInZoomControls(true);
        settings.setDisplayZoomControls(false);
        settings.setUseWideViewPort(true);
        settings.setLoadWithOverviewMode(true);
        settings.setSafeBrowsingEnabled(true);
        browser.setWebChromeClient(new WebChromeClient());
        browser.setWebViewClient(new WebViewClient() {
            @Override public void onPageStarted(WebView view, String url, Bitmap favicon) {
                if (!loginMode) {
                    rentalNavigation++;
                    rentalLoadFailed = false;
                    status.setText(R.string.rental_opening);
                }
            }

            @Override public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                if (!request.isForMainFrame()) return false;
                String address = request.getUrl().toString();
                return !OfficialUrls.isOfficial(address) && !"about:blank".equals(address);
            }

            @Override public WebResourceResponse shouldInterceptRequest(WebView view, WebResourceRequest request) {
                String address = request.getUrl().toString();
                if (request.isForMainFrame() && OfficialUrls.LOCAL_SESSION.equals(address)
                        && "GET".equals(request.getMethod())) {
                    return localSessionResponse();
                }
                if (loginMode && OfficialUrls.isApi(address)) {
                    for (Map.Entry<String, String> header : request.getRequestHeaders().entrySet()) {
                        if ("Authorization".equalsIgnoreCase(header.getKey())) {
                            String value = header.getValue();
                            ui.post(() -> submitCandidate(value));
                            break;
                        }
                    }
                }
                return null;
            }

            @Override public void onPageFinished(WebView view, String url) {
                if (loginMode) inspectSession();
                else if (!closed && !rentalLoadFailed && isTargetPage(url) && isTargetPage(view.getUrl())) {
                    prepareRental();
                } else if (!closed && !rentalLoadFailed && !OfficialUrls.LOCAL_SESSION.equals(url)) {
                    status.setText(R.string.rental_review);
                }
            }

            @Override public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError error) {
                if (request.isForMainFrame()) {
                    rentalLoadFailed = true;
                    rentalNavigation++;
                    status.setText(R.string.web_load_failed);
                }
            }
        });
    }

    private void inspectSession() {
        if (closed || accepted || browser == null || !OfficialUrls.isOfficial(browser.getUrl())
                || OfficialUrls.LOCAL_SESSION.equals(browser.getUrl())) return;
        browser.evaluateJavascript(
                "(()=>{try{return window.top===window ? localStorage.getItem('token') : null;"
                        + "}catch(e){return null;}})()", value -> {
                    try {
                        Object decoded = new JSONTokener(value).nextValue();
                        if (decoded instanceof String) submitCandidate((String) decoded);
                    } catch (Exception ignored) {}
                });
    }

    private void submitCandidate(String value) {
        if (closed || accepted || !loginMode) return;
        String authorization = MarketClient.normalizeAuthorization(value);
        if (authorization == null || authorization.equals(lastChecked) || authorization.equals(pending)) return;
        pending = authorization;
        if (!validating) validateNext();
    }

    private void validateNext() {
        if (closed || pending == null) return;
        String candidate = pending;
        pending = null;
        lastChecked = candidate;
        validating = true;
        status.setText(R.string.login_validating);
        validator.submit(() -> {
            String problem = null;
            try { new MarketClient().validateAuthorization(candidate); }
            catch (MarketClient.MarketException ex) { problem = ex.getMessage(); }
            catch (InterruptedException ex) { Thread.currentThread().interrupt(); return; }
            final String failure = problem;
            ui.post(() -> {
                if (closed) return;
                validating = false;
                if (failure == null) {
                    accepted = true;
                    AppSession.set(candidate);
                    setResult(RESULT_OK);
                    finish();
                } else {
                    status.setText(getString(R.string.login_validation_failed, failure));
                    if (pending != null) validateNext();
                }
            });
        });
    }

    private void openRental() {
        if (AppSession.get() == null) browser.loadUrl(target);
        else browser.loadUrl(OfficialUrls.LOCAL_SESSION);
    }

    private boolean isTargetPage(String address) {
        if (!OfficialUrls.isRental(address)) return false;
        String path = Uri.parse(address).getEncodedPath();
        String expected = Uri.parse(target).getEncodedPath();
        return expected.equals(path) || (expected + "/").equals(path);
    }

    private void prepareRental() {
        final int navigation = ++rentalNavigation;
        status.setText(getString(R.string.rental_preparing, preset.description()));
        StringBuilder script = new StringBuilder();
        try (InputStreamReader reader = new InputStreamReader(getAssets().open("rental-preset.js"), StandardCharsets.UTF_8)) {
            char[] buffer = new char[2048];
            int count;
            while ((count = reader.read(buffer)) != -1) script.append(buffer, 0, count);
        } catch (IOException ex) {
            status.setText(R.string.rental_manual);
            return;
        }
        script.append('(').append(jsQuote(Uri.parse(target).getEncodedPath()))
                .append(',').append(preset.json()).append(')');
        browser.evaluateJavascript(script.toString(), value -> showPresetResult(navigation, 0, value));
    }

    private void showPresetResult(int navigation, int attempt, String result) {
        if (closed || rentalNavigation != navigation || !isTargetPage(browser.getUrl())) return;
        JSONObject state;
        try { state = new JSONObject(result); }
        catch (JSONException ex) {
            status.setText(R.string.rental_manual);
            return;
        }
        String outcome = state.optString("status");
        if ("pending".equals(outcome) && attempt < 80) {
            ui.postDelayed(() -> {
                if (!closed && rentalNavigation == navigation && isTargetPage(browser.getUrl())) {
                    browser.evaluateJavascript(PRESET_STATUS, value -> showPresetResult(navigation, attempt + 1, value));
                }
            }, 200);
        } else if ("applied".equals(outcome) && state.optInt("expansionGb", -1) >= 0) {
            status.setText(getString(R.string.rental_applied, preset.description(state.optInt("expansionGb"))));
        } else if ("unavailable".equals(outcome)) {
            status.setText(R.string.rental_unavailable);
        } else if ("diskUnavailable".equals(outcome) && state.has("minGb") && state.has("maxGb")) {
            status.setText(getString(R.string.rental_disk_minimum, state.optInt("minGb"), state.optInt("maxGb")));
        } else if ("diskUnavailable".equals(outcome)) {
            status.setText(R.string.rental_disk_unavailable);
        } else {
            status.setText(R.string.rental_manual);
        }
    }

    private WebResourceResponse localSessionResponse() {
        String token = loginMode ? null : AppSession.get();
        String storage = loginMode ? "localStorage.clear();sessionStorage.clear();" : token == null ? ""
                : "localStorage.setItem('token'," + jsQuote(token) + ");";
        String html = "<!doctype html><meta charset=utf-8><meta name=viewport content='width=device-width'>"
                + "<p>正在打开 AutoDL 官方页面</p><script>"
                + "if(location.origin==='https://www.autodl.com'){"
                + "try{" + storage + "}catch(e){}"
                + "location.replace(" + jsQuote(target) + ");}</script>";
        return new WebResourceResponse("text/html", "UTF-8", 200, "OK",
                Collections.singletonMap("Cache-Control", "no-store"),
                new ByteArrayInputStream(html.getBytes(StandardCharsets.UTF_8)));
    }

    private static String jsQuote(String value) {
        return JSONObject.quote(value).replace("<", "\\u003c").replace(">", "\\u003e").replace("&", "\\u0026");
    }

    static void clearBrowserSession() {
        WebStorage.getInstance().deleteAllData();
        CookieManager.getInstance().removeAllCookies(null);
    }

    private int dp(float value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }

    @Override protected void onDestroy() {
        closed = true;
        ui.removeCallbacksAndMessages(null);
        validator.shutdownNow();
        if (browser != null) {
            browser.stopLoading();
            browser.clearHistory();
            browser.clearCache(true);
            browser.destroy();
            clearBrowserSession();
        }
        super.onDestroy();
    }
}
