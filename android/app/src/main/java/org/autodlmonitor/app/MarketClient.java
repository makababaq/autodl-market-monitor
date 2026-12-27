package org.autodlmonitor.app;

import static org.autodlmonitor.app.MarketData.*;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.math.BigDecimal;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.Iterator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;

import javax.net.ssl.HttpsURLConnection;

final class MarketClient {
    enum Failure { AUTHORIZATION, RATE_LIMIT, NETWORK, RESPONSE }

    static final class MarketException extends Exception {
        final Failure failure;
        final int retrySeconds;

        MarketException(Failure failure, String message) {
            this(failure, message, 0);
        }

        MarketException(Failure failure, String message, int retrySeconds) {
            super(message);
            this.failure = failure;
            this.retrySeconds = retrySeconds;
        }
    }

    interface Transport {
        Object call(String method, String path, String authorization, JSONObject payload)
                throws MarketException, InterruptedException;
    }

    private static final int PAGE_SIZE = 90;
    private final Transport transport;

    MarketClient() { this(new HttpsTransport()); }
    MarketClient(Transport transport) { this.transport = transport; }

    static String normalizeAuthorization(String value) {
        String token = value == null ? "" : value.trim();
        if (token.regionMatches(true, 0, "authorization:", 0, "authorization:".length())) {
            token = token.substring("authorization:".length()).trim();
        }
        if (token.isEmpty() || token.equalsIgnoreCase("undefined") || token.equalsIgnoreCase("null")) {
            return null;
        }
        for (int i = 0; i < token.length(); i++) {
            char ch = token.charAt(i);
            if (ch < ' ' || ch > '~') return null;
        }
        return token;
    }

    Catalog getCatalog() throws MarketException, InterruptedException {
        List<Region> regions = parseRegions(transport.call("GET", "/region/list", null, null));
        Map<String, Long> models = parseModels(transport.call("GET", "/machine/gpu_type", null, null));
        return new Catalog(regions, models);
    }

    JSONArray getRentalImages(String authorization) throws MarketException, InterruptedException {
        return array(transport.call("POST", "/image/all", authorization,
                payload("cpu_arch", new JSONArray(), "chip_corp", new JSONArray())), "基础镜像");
    }

    void validateAuthorization(String authorization) throws MarketException, InterruptedException {
        if (normalizeAuthorization(authorization) == null) throw authorizationError();
        List<Region> regions = parseRegions(transport.call("GET", "/region/list", null, null));
        parseStocks(fetchStock(regions.get(0), authorization));
    }

    List<RegionPoll> poll(Catalog catalog, String authorization)
            throws MarketException, InterruptedException {
        List<RegionPoll> results = new ArrayList<>();
        String memberLevel = memberLevel(authorization);
        int consecutiveStockErrors = 0;
        int consecutiveQuoteErrors = 0;

        for (Region region : catalog.regions) {
            checkInterrupted();
            if (consecutiveStockErrors >= 2) {
                results.add(new RegionPoll(region, "网络暂不可用，等待下轮查询"));
                continue;
            }
            try {
                List<Stock> stocks = parseStocks(fetchStock(region, authorization));
                consecutiveStockErrors = 0;
                List<String> activeModels = new ArrayList<>();
                for (Stock stock : stocks) if (stock.idle > 0) activeModels.add(stock.model);

                List<Offer> offers = null;
                String quoteError = null;
                if (activeModels.isEmpty()) {
                    offers = new ArrayList<>();
                } else if (consecutiveQuoteErrors >= 2) {
                    quoteError = "报价暂不可用，等待下轮查询";
                } else {
                    try {
                        offers = machineOffers(region, activeModels, authorization, memberLevel);
                        consecutiveQuoteErrors = 0;
                    } catch (MarketException ex) {
                        rethrowAuthenticationOrLimit(ex);
                        quoteError = ex.getMessage();
                        consecutiveQuoteErrors++;
                    }
                }
                results.add(new RegionPoll(region, stocks, offers, quoteError, memberLevel != null));
            } catch (MarketException ex) {
                rethrowAuthenticationOrLimit(ex);
                consecutiveStockErrors = ex.failure == Failure.NETWORK ? consecutiveStockErrors + 1 : 0;
                results.add(new RegionPoll(region, ex.getMessage()));
            }
            Thread.sleep(120);
        }
        return results;
    }

    private String memberLevel(String authorization) throws MarketException, InterruptedException {
        try {
            JSONObject data = object(transport.call("GET", "/user/member/detail", authorization, null), "会员等级");
            String level = text(data, "member_level");
            return level.isEmpty() ? null : level;
        } catch (MarketException ex) {
            rethrowAuthenticationOrLimit(ex);
            return null;
        }
    }

    private Object fetchStock(Region region, String authorization)
            throws MarketException, InterruptedException {
        return transport.call("POST", "/machine/region/gpu_type", authorization,
                payload("region_sign_list", new JSONArray(region.signs)));
    }

    List<Offer> machineOffers(Region region, List<String> models, String authorization, String memberLevel)
            throws MarketException, InterruptedException {
        List<Offer> offers = new ArrayList<>();
        Set<String> seen = new HashSet<>();
        Set<String> requested = new HashSet<>(models);
        for (int page = 1; ; page++) {
            checkInterrupted();
            JSONObject query = payload(
                    "charge_type", "payg", "region_sign", "", "region_sign_list", new JSONArray(region.signs),
                    "gpu_type_name", new JSONArray(models), "machine_tag_name", new JSONArray(),
                    "gpu_idle_num", 1, "mount_net_disk", false, "page_index", page, "page_size", PAGE_SIZE,
                    "pay_price_order", "asc", "gpu_idle_type", "", "default_order", false);
            JSONObject result = object(transport.call("POST", "/user/machine/list", authorization, query), "主机报价");
            int total = optionalCount(result, "result_total");
            JSONArray entries = result.optJSONArray("list");
            if (entries == null && total == 0) entries = new JSONArray();
            if (entries == null) throw invalid("主机报价");

            int previous = seen.size();
            for (int index = 0; index < entries.length(); index++) {
                JSONObject item = object(entries.opt(index), "主机报价");
                String id = text(item, "machine_id");
                if (id.isEmpty()) throw invalid("主机报价");
                if (!seen.add(id)) continue;
                Offer offer = parseOffer(item, memberLevel);
                if (offer != null && requested.contains(offer.model) && region.signs.contains(offer.regionSign)) {
                    offers.add(offer);
                }
            }
            int actualPageSize = optionalCount(result, "page_size");
            if (actualPageSize <= 0) actualPageSize = PAGE_SIZE;
            int pages = optionalCount(result, "max_page");
            if (entries.length() == 0 || (pages > 0 && page >= pages)
                    || (total >= 0 && (long) page * actualPageSize >= total)
                    || (pages <= 0 && total < 0 && entries.length() < actualPageSize)) break;
            if (seen.size() == previous) throw invalid("主机分页");
            Thread.sleep(120);
        }
        return offers;
    }

    static List<Region> parseRegions(Object data) throws MarketException {
        JSONArray array = array(data, "地区目录");
        Map<String, Region> groups = new LinkedHashMap<>();
        for (int i = 0; i < array.length(); i++) {
            JSONObject item = object(array.opt(i), "地区目录");
            if (!"all".equals(text(item, "visible")) || !"all".equals(text(item, "used_for"))) continue;
            String id = text(item, "data_center");
            String sign = text(item, "region_sign");
            String name = text(item, "region_name");
            if (id.isEmpty() || sign.isEmpty()) throw invalid("地区目录");
            Region region = groups.computeIfAbsent(id, key -> new Region(id, name.isEmpty() ? id : name));
            if (!region.signs.contains(sign)) region.signs.add(sign);
        }
        if (groups.isEmpty()) throw invalid("公开地区目录");
        return new ArrayList<>(groups.values());
    }

    static Map<String, Long> parseModels(Object data) throws MarketException {
        JSONArray array = array(data, "型号目录");
        Map<String, Long> models = new LinkedHashMap<>();
        for (int i = 0; i < array.length(); i++) {
            JSONObject item = object(array.opt(i), "型号目录");
            String model = text(item, "gpu_name");
            if (!model.isEmpty()) models.put(model, Math.max(0, item.optLong("gpu_memory", 0)));
        }
        if (models.isEmpty()) throw invalid("型号目录");
        return models;
    }

    static List<Stock> parseStocks(Object data) throws MarketException {
        JSONArray array = array(data, "算力库存");
        List<Stock> stocks = new ArrayList<>();
        Set<String> seen = new HashSet<>();
        for (int i = 0; i < array.length(); i++) {
            JSONObject group = object(array.opt(i), "算力库存");
            Iterator<String> keys = group.keys();
            while (keys.hasNext()) {
                String model = keys.next();
                JSONObject item = object(group.opt(model), "算力库存");
                int idle = optionalCount(item, "idle_gpu_num");
                int total = optionalCount(item, "total_gpu_num");
                if (model.trim().isEmpty() || idle < 0 || total < idle || !seen.add(model)) throw invalid("算力库存");
                stocks.add(new Stock(model, idle, total));
            }
        }
        return stocks;
    }

    static Offer parseOffer(JSONObject item, String memberLevel) throws MarketException {
        String id = text(item, "machine_id");
        String model = text(item, "gpu_name");
        if (model.isEmpty()) model = text(item, "gpu_type_name");
        String sign = text(item, "region_sign");
        int idle = optionalCount(item, "gpu_idle_num");
        int total = optionalCount(item, "gpu_number");
        if (id.isEmpty() || model.isEmpty() || sign.isEmpty() || idle < 0 || total < idle) {
            throw invalid("主机库存");
        }
        int online = optionalCount(item, "on_line");
        int maxInstances = optionalCount(item, "max_instance_num");
        int boundInstances = optionalCount(item, "binding_instance_num");
        if (idle == 0 || (online >= 3 && online <= 6)
                || (maxInstances >= 0 && boundInstances >= maxInstances)) return null;
        long bytes = item.optLong("max_data_disk_expand_size", -1);
        Long maxExpansionGb = bytes < 0 ? null : bytes / (1L << 30);
        return new Offer(id, text(item, "machine_alias"), model, sign, idle, total,
                hourlyPrice(item, memberLevel), maxExpansionGb);
    }

    static Long hourlyPrice(JSONObject item, String memberLevel) {
        JSONArray skus = item.optJSONArray("machine_sku_info");
        JSONObject payg = null;
        if (skus != null && skus.length() > 0) {
            payg = skus.optJSONObject(0);
            for (int i = 0; i < skus.length(); i++) {
                JSONObject sku = skus.optJSONObject(i);
                if (sku != null && "payg".equals(text(sku, "charge_type"))) {
                    payg = sku;
                    break;
                }
            }
        }
        if (payg != null) {
            String level = memberLevel == null ? "normal_user" : memberLevel;
            if (level.equals("member_level_1") || level.equals("member_level_2") || level.equals("member_level_3")) {
                level = "member_user";
            }
            JSONArray configs = payg.optJSONArray("level_config");
            if (configs != null) {
                for (int i = 0; i < configs.length(); i++) {
                    JSONObject config = configs.optJSONObject(i);
                    if (config != null && level.equals(text(config, "level_name"))) {
                        Long price = milliPrice(config, "discounted_price");
                        if (price != null) return price;
                        break;
                    }
                }
            }
            Long current = milliPrice(payg, "current_price");
            if (current != null) return current;
        }
        return milliPrice(item, "payg_price");
    }

    private static Long milliPrice(JSONObject item, String key) {
        try {
            long amount = new BigDecimal(text(item, key)).longValueExact();
            return amount > 0 ? amount : null;
        } catch (NumberFormatException | ArithmeticException ex) {
            return null;
        }
    }

    private static int optionalCount(JSONObject object, String key) {
        try {
            int value = new BigDecimal(text(object, key)).intValueExact();
            return value >= 0 ? value : -1;
        } catch (NumberFormatException | ArithmeticException ex) {
            return -1;
        }
    }

    private static String text(JSONObject object, String key) {
        Object value = object.opt(key);
        return value == null || value == JSONObject.NULL ? "" : String.valueOf(value);
    }

    private static JSONObject object(Object data, String section) throws MarketException {
        if (data instanceof JSONObject) return (JSONObject) data;
        throw invalid(section);
    }

    private static JSONArray array(Object data, String section) throws MarketException {
        if (data instanceof JSONArray) return (JSONArray) data;
        throw invalid(section);
    }

    static JSONObject payload(Object... pairs) {
        JSONObject json = new JSONObject();
        try {
            for (int i = 0; i < pairs.length; i += 2) json.put((String) pairs[i], pairs[i + 1]);
            return json;
        } catch (JSONException ex) {
            throw new IllegalArgumentException("Invalid request data", ex);
        }
    }

    private static void rethrowAuthenticationOrLimit(MarketException ex) throws MarketException {
        if (ex.failure == Failure.AUTHORIZATION || ex.failure == Failure.RATE_LIMIT) throw ex;
    }

    private static void checkInterrupted() throws InterruptedException {
        if (Thread.currentThread().isInterrupted()) throw new InterruptedException();
    }

    private static MarketException invalid(String section) {
        return new MarketException(Failure.RESPONSE, section + "格式异常，等待重新查询");
    }

    private static MarketException authorizationError() {
        return new MarketException(Failure.AUTHORIZATION, "AutoDL 登录状态无效或已过期，请重新登录");
    }

    private static final class HttpsTransport implements Transport {
        @Override
        public Object call(String method, String path, String authorization, JSONObject payload)
                throws MarketException, InterruptedException {
            checkInterrupted();
            HttpsURLConnection connection = null;
            try {
                URL url = new URL(OfficialUrls.ROOT + "/api/v1" + path);
                connection = (HttpsURLConnection) url.openConnection();
                connection.setConnectTimeout(12000);
                connection.setReadTimeout(12000);
                connection.setInstanceFollowRedirects(false);
                connection.setRequestMethod(method);
                connection.setRequestProperty("Accept", "application/json");
                connection.setRequestProperty("Referer", OfficialUrls.MARKET);
                connection.setRequestProperty("User-Agent", "AutoDLMarketMonitor-Android/1.6");
                if (authorization != null) connection.setRequestProperty("Authorization", authorization);
                if (payload != null) {
                    byte[] bytes = payload.toString().getBytes(StandardCharsets.UTF_8);
                    connection.setDoOutput(true);
                    connection.setRequestProperty("Content-Type", "application/json; charset=utf-8");
                    connection.setFixedLengthStreamingMode(bytes.length);
                    try (OutputStream out = connection.getOutputStream()) { out.write(bytes); }
                }
                int code = connection.getResponseCode();
                if (code == 401 || code == 403) throw authorizationError();
                if (code == 429) {
                    int retry = 60;
                    try { retry = Math.max(60, Math.min(3600, Integer.parseInt(connection.getHeaderField("Retry-After")))); }
                    catch (NumberFormatException ignored) {}
                    throw new MarketException(Failure.RATE_LIMIT, "AutoDL 请求受限，稍后自动重试", retry);
                }
                if (code < 200 || code >= 300) {
                    throw new MarketException(Failure.NETWORK, "AutoDL 请求失败（HTTP " + code + "）");
                }
                String response;
                try (InputStream input = connection.getInputStream(); ByteArrayOutputStream buffer = new ByteArrayOutputStream()) {
                    byte[] chunk = new byte[8192];
                    int count;
                    while ((count = input.read(chunk)) != -1) {
                        checkInterrupted();
                        buffer.write(chunk, 0, count);
                        if (buffer.size() > 8 * 1024 * 1024) throw invalid("服务响应");
                    }
                    response = buffer.toString(StandardCharsets.UTF_8.name());
                }
                return envelope(response);
            } catch (IOException ex) {
                checkInterrupted();
                throw new MarketException(Failure.NETWORK, "连接 AutoDL 失败，请检查网络");
            } finally {
                if (connection != null) connection.disconnect();
            }
        }

        private Object envelope(String response) throws MarketException {
            JSONObject body;
            try { body = new JSONObject(response.replaceFirst("^\uFEFF", "")); }
            catch (JSONException ex) { throw invalid("服务响应"); }
            String code = text(body, "code");
            String message = text(body, "msg");
            if ("AuthorizeFailed".equalsIgnoreCase(code) || "Unauthorized".equalsIgnoreCase(code)
                    || message.contains("重新登录") || message.contains("登录超时")) throw authorizationError();
            if ("TooManyRequests".equalsIgnoreCase(code) || "RateLimit".equalsIgnoreCase(code)
                    || message.contains("请求频繁") || message.contains("请求过于频繁")) {
                throw new MarketException(Failure.RATE_LIMIT, "AutoDL 请求受限，稍后自动重试", 60);
            }
            if (!"Success".equalsIgnoreCase(code)) {
                throw new MarketException(Failure.RESPONSE, "AutoDL 未返回成功结果，请稍后再试");
            }
            Object data = body.opt("data");
            if (data == null || data == JSONObject.NULL) throw invalid("服务响应");
            return data;
        }
    }
}
