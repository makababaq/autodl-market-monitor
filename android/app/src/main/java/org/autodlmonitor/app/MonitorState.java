package org.autodlmonitor.app;

import static org.autodlmonitor.app.MarketData.*;
import static org.autodlmonitor.app.MarketClient.payload;

import org.json.JSONArray;
import org.json.JSONObject;

import java.util.ArrayList;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;

final class MonitorState {
    private static final class StockEvent {
        final Region region;
        final String model;
        final long idle;
        final Long hourlyMilli;
        final long time;

        StockEvent(Region region, String model, long idle, Long hourlyMilli, long time) {
            this.region = region;
            this.model = model;
            this.idle = idle;
            this.hourlyMilli = hourlyMilli;
            this.time = time;
        }
    }

    private final Map<String, RegionPoll> lastGood = new LinkedHashMap<>();
    private final Set<String> current = new HashSet<>();
    private final Map<String, String> errors = new LinkedHashMap<>();
    private final List<StockEvent> events = new ArrayList<>();
    private long lastSuccess;

    void apply(List<RegionPoll> results) {
        current.clear();
        errors.clear();
        for (RegionPoll result : results) {
            if (!result.succeeded()) {
                errors.put(result.region.id, result.error);
                continue;
            }
            RegionPoll previous = lastGood.get(result.region.id);
            Map<String, Stock> oldStocks = new LinkedHashMap<>();
            if (previous != null) for (Stock stock : previous.stocks) oldStocks.put(stock.model, stock);

            for (Stock stock : result.stocks) {
                long idle = result.actualIdle(stock);
                if (idle <= 0) continue;

                Stock old = oldStocks.get(stock.model);
                long oldIdle = old == null ? 0 : previous.actualIdle(old);
                Long oldPrice = old == null ? null : previous.lowestPrice(stock.model);
                Long price = result.lowestPrice(stock.model);
                boolean cheaper = price != null && (oldPrice == null || price < oldPrice);
                if (oldIdle == 0 || cheaper) {
                    long eventIdle = idle;
                    if (price != null) {
                        eventIdle = 0;
                        for (Offer offer : result.offersFor(stock.model)) {
                            if (price.equals(offer.hourlyMilli)) eventIdle += offer.idle;
                        }
                    }
                    events.add(0, new StockEvent(result.region, stock.model, eventIdle, price, result.checkedAt));
                }
            }
            lastGood.put(result.region.id, result);
            current.add(result.region.id);
            lastSuccess = Math.max(lastSuccess, result.checkedAt);
        }
        while (events.size() > 300) events.remove(events.size() - 1);
    }

    void invalidate() {
        current.clear();
        errors.clear();
    }

    void clear() {
        invalidate();
        lastGood.clear();
        events.clear();
        lastSuccess = 0;
    }

    long lastSuccess() { return lastSuccess; }
    int countCurrent() { return current.size(); }

    Offer findCurrentOffer(String machineId, long maximumMilli) {
        for (String regionId : current) {
            RegionPoll poll = lastGood.get(regionId);
            if (poll == null || !poll.quotesComplete()) continue;
            for (Stock stock : poll.stocks) {
                for (Offer offer : poll.offersFor(stock.model)) {
                    if (offer.machineId.equals(machineId)
                            && (maximumMilli <= 0 || offer.hourlyMilli != null && offer.hourlyMilli <= maximumMilli)) {
                        return offer;
                    }
                }
            }
        }
        return null;
    }

    JSONObject json(Catalog catalog) {
        JSONArray rows = new JSONArray();
        JSONArray regions = new JSONArray();
        JSONArray models = new JSONArray();
        if (catalog != null) {
            for (String model : catalog.memoryByModel.keySet()) models.put(model);
            for (Region region : catalog.regions) {
                regions.put(payload("id", region.id, "name", region.name, "current", current.contains(region.id),
                        "error", errors.getOrDefault(region.id, "")));
                RegionPoll poll = lastGood.get(region.id);
                if (poll == null) continue;
                for (Stock stock : poll.stocks) {
                    JSONArray offers = new JSONArray();
                    for (Offer offer : poll.offersFor(stock.model)) {
                        offers.put(payload("id", offer.machineId, "alias", offer.alias, "idle", offer.idle,
                                "total", offer.total, "priceMilli", nullable(offer.hourlyMilli),
                                "maxExpansionGb", nullable(offer.maxExpansionGb)));
                    }
                    rows.put(payload("regionId", region.id, "region", region.name, "model", stock.model,
                            "cpu", isCpu(stock.model), "memoryBytes", catalog.memoryByModel.getOrDefault(stock.model, 0L),
                            "idle", stock.idle, "total", stock.total, "checkedAt", poll.checkedAt,
                            "current", current.contains(region.id), "quotesComplete", poll.quotesComplete(),
                            "accountLevelKnown", poll.accountLevelKnown,
                            "quoteError", poll.quoteError == null ? "" : poll.quoteError, "offers", offers));
                }
            }
        }
        JSONArray history = new JSONArray();
        for (StockEvent event : events) {
            history.put(payload("regionId", event.region.id, "region", event.region.name,
                    "model", event.model, "cpu", isCpu(event.model), "idle", event.idle,
                    "priceMilli", nullable(event.hourlyMilli), "time", event.time));
        }
        return payload("rows", rows, "regions", regions, "models", models, "events", history,
                "lastSuccess", lastSuccess, "currentCount", current.size());
    }

    private static Object nullable(Long value) {
        return value == null ? JSONObject.NULL : value;
    }
}
