package org.autodlmonitor.app;

import static org.autodlmonitor.app.MarketClient.payload;
import static org.autodlmonitor.app.MarketData.*;
import static org.junit.Assert.*;

import org.json.JSONArray;
import org.json.JSONObject;
import org.junit.Test;

import java.util.Arrays;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.atomic.AtomicInteger;

public class MarketTest {
    private static final String AUTHORIZATION = "fixture-token";

    private Region region() {
        Region region = new Region("zone", "测试地区");
        region.signs.add("public-a");
        return region;
    }

    private JSONArray regions() {
        return new JSONArray().put(payload("data_center", "zone", "region_sign", "public-a",
                "region_name", "测试地区", "visible", "all", "used_for", "all"))
                .put(payload("data_center", "zone", "region_sign", "public-b", "region_name", "测试地区",
                        "visible", "all", "used_for", "all"))
                .put(payload("data_center", "hidden", "region_sign", "other", "visible", "private", "used_for", "all"));
    }

    private JSONArray stocks() {
        return new JSONArray().put(payload("CPU", payload("idle_gpu_num", 4, "total_gpu_num", 10)))
                .put(payload("CPU-close-HT", payload("idle_gpu_num", 2, "total_gpu_num", 6)))
                .put(payload("RTX 4090", payload("idle_gpu_num", 2, "total_gpu_num", 8)));
    }

    private JSONObject machine(String id, String model, int idle, long hourlyMilli) {
        return payload("machine_id", id, "machine_alias", "测试主机", "gpu_name", model,
                "region_sign", "public-a", "gpu_idle_num", idle, "gpu_number", 8,
                "on_line", 1, "max_instance_num", 8, "binding_instance_num", 2,
                "payg_price", hourlyMilli);
    }

    @Test public void parsesPublicCatalogCpuAndGpu() throws Exception {
        List<Region> regions = MarketClient.parseRegions(regions());
        assertEquals(1, regions.size());
        assertEquals(Arrays.asList("public-a", "public-b"), regions.get(0).signs);
        Map<String, Long> models = MarketClient.parseModels(new JSONArray()
                .put(payload("gpu_name", "CPU", "gpu_memory", 0))
                .put(payload("gpu_name", "CPU-close-HT", "gpu_memory", 0))
                .put(payload("gpu_name", "RTX 4090", "gpu_memory", 24L * 1024 * 1024 * 1024)));
        assertEquals(Long.valueOf(24L << 30), models.get("RTX 4090"));
        List<Stock> stocks = MarketClient.parseStocks(stocks());
        assertEquals(3, stocks.size());
        assertTrue(isCpu(stocks.get(0).model));
        assertTrue(isCpu(stocks.get(1).model));
        assertFalse(isCpu(stocks.get(2).model));
        assertEquals(4, stocks.get(0).idle);
    }

    @Test public void computesPaygPriceForMembershipAndFallbacks() {
        JSONArray levels = new JSONArray()
                .put(payload("level_name", "normal_user", "discounted_price", "1800"))
                .put(payload("level_name", "member_user", "discounted_price", 1250));
        JSONObject machine = payload("payg_price", 2100, "machine_sku_info", new JSONArray()
                .put(payload("charge_type", "month", "current_price", 20000))
                .put(payload("charge_type", "payg", "current_price", 1750, "level_config", levels)));
        assertEquals(Long.valueOf(1800), MarketClient.hourlyPrice(machine, "normal_user"));
        assertEquals(Long.valueOf(1800), MarketClient.hourlyPrice(machine, null));
        assertEquals(Long.valueOf(1250), MarketClient.hourlyPrice(machine, "member_level_1"));
        assertEquals(Long.valueOf(1250), MarketClient.hourlyPrice(machine, "member_level_3"));
        assertEquals(Long.valueOf(1750), MarketClient.hourlyPrice(machine, "unknown"));
        assertEquals(Long.valueOf(245), MarketClient.hourlyPrice(machine("cpu", "CPU", 2, 245), null));
        assertNull(MarketClient.hourlyPrice(payload("payg_price", "invalid"), null));
    }

    @Test public void excludesUnavailableMachinesAndQuotesAllPages() throws Exception {
        JSONObject full = machine("full", "CPU", 2, 200).put("binding_instance_num", 8);
        JSONObject offline = machine("maintenance", "RTX 4090", 2, 1200).put("on_line", 4);
        assertNull(MarketClient.parseOffer(full, null));
        assertNull(MarketClient.parseOffer(offline, null));
        AtomicInteger calls = new AtomicInteger();
        MarketClient client = new MarketClient((method, path, authorization, query) -> {
            assertEquals("POST", method);
            assertEquals("/user/machine/list", path);
            assertEquals(AUTHORIZATION, authorization);
            assertEquals("payg", query.optString("charge_type"));
            int page = calls.incrementAndGet();
            assertEquals(page, query.optInt("page_index"));
            JSONArray entries = page == 1 ? new JSONArray().put(full)
                    .put(machine("cpu", "CPU", 2, 250)) : new JSONArray()
                    .put(machine("gpu", "RTX 4090", 1, 1350)).put(offline);
            return payload("list", entries, "page_size", 2, "result_total", 4, "max_page", 2);
        });
        List<Offer> offers = client.machineOffers(region(), Arrays.asList("CPU", "RTX 4090"), AUTHORIZATION, "normal_user");
        assertEquals(2, calls.get());
        assertEquals(2, offers.size());
        assertEquals(Long.valueOf(250), offers.get(0).hourlyMilli);
        assertEquals("https://www.autodl.com/create/public-a/gpu/1/payg", offers.get(1).rentalUrl());
    }

    @Test public void recordsAvailabilityPricesAndRejectsStaleRental() throws Exception {
        Region region = region();
        List<Stock> raw = Collections.singletonList(new Stock("CPU-close-HT", 8, 20));
        Map<String, Long> models = new LinkedHashMap<>();
        models.put("CPU-close-HT", 0L);
        Catalog catalog = new Catalog(Collections.singletonList(region), models);
        Offer offer = new Offer("cpu", "测试主机", "CPU-close-HT", "public-a", 3, 8, 750L);
        MonitorState state = new MonitorState();
        state.apply(Collections.singletonList(new RegionPoll(region, raw, Collections.singletonList(offer), null, true)));
        JSONObject first = state.json(catalog);
        assertEquals(1, state.countCurrent());
        assertEquals(1, first.getJSONArray("events").length());
        assertEquals(3, first.getJSONArray("events").getJSONObject(0).getLong("idle"));
        assertNull(state.findCurrentOffer("cpu", 700));
        assertEquals(offer, state.findCurrentOffer("cpu", 750));
        state.apply(Collections.singletonList(new RegionPoll(region, raw, Collections.singletonList(offer), null, true)));
        assertEquals(1, state.json(catalog).getJSONArray("events").length());
        Offer cheaper = new Offer("cpu", "测试主机", "CPU-close-HT", "public-a", 3, 8, 600L);
        state.apply(Collections.singletonList(new RegionPoll(region, raw, Collections.singletonList(cheaper), null, true)));
        assertEquals(2, state.json(catalog).getJSONArray("events").length());
        assertEquals(cheaper, state.findCurrentOffer("cpu", 700));
        state.apply(Collections.singletonList(new RegionPoll(region, "查询失败")));
        JSONObject stale = state.json(catalog).getJSONArray("rows").getJSONObject(0);
        assertFalse(stale.getBoolean("current"));
        assertNull(state.findCurrentOffer("cpu", 0));
        state.clear();
        assertEquals(0, state.json(catalog).getJSONArray("events").length());
    }

    @Test public void missingQuotesRemainUnpricedAndCannotOpenRental() throws Exception {
        Region region = region();
        Stock stock = new Stock("CPU", 4, 8);
        RegionPoll poll = new RegionPoll(region, Collections.singletonList(stock), null, "报价待确认", false);
        assertEquals(4, poll.actualIdle(stock));
        assertFalse(poll.quotesComplete());
        assertNull(poll.lowestPrice("CPU"));
        MonitorState state = new MonitorState();
        state.apply(Collections.singletonList(poll));
        assertNull(state.findCurrentOffer("cpu", 0));
    }

    @Test public void checksOfficialUrlsAndAuthorizationInput() {
        assertEquals(AUTHORIZATION, MarketClient.normalizeAuthorization(" Authorization: " + AUTHORIZATION + " "));
        assertNull(MarketClient.normalizeAuthorization("abc\nInjected: true"));
        assertNull(MarketClient.normalizeAuthorization("null"));
        assertTrue(OfficialUrls.isApi("https://www.autodl.com/api/v1/region/list"));
        assertFalse(OfficialUrls.isOfficial("http://www.autodl.com/"));
        assertFalse(OfficialUrls.isOfficial("https://www.autodl.com.evil.example/"));
        assertFalse(OfficialUrls.isOfficial("https://other@www.autodl.com/"));
        String rental = OfficialUrls.rental("zone 1", "machine/2");
        assertEquals("https://www.autodl.com/create/zone%201/machine%2F2/1/payg", rental);
        assertTrue(OfficialUrls.isRental(rental));
    }
}
