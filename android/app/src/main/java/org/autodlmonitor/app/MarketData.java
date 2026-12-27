package org.autodlmonitor.app;

import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

final class MarketData {
    private MarketData() {}

    static boolean isCpu(String model) {
        if (model == null) return false;
        String upper = model.toUpperCase(java.util.Locale.ROOT);
        return upper.equals("CPU") || upper.startsWith("CPU-") || upper.startsWith("CPU ");
    }

    static final class Region {
        final String id;
        final String name;
        final List<String> signs = new ArrayList<>();

        Region(String id, String name) {
            this.id = id;
            this.name = name;
        }
    }

    static final class Catalog {
        final List<Region> regions;
        final Map<String, Long> memoryByModel;

        Catalog(List<Region> regions, Map<String, Long> memoryByModel) {
            this.regions = regions;
            this.memoryByModel = memoryByModel;
        }
    }

    static final class Stock {
        final String model;
        final int idle;
        final int total;

        Stock(String model, int idle, int total) {
            this.model = model;
            this.idle = idle;
            this.total = total;
        }
    }

    static final class Offer {
        final String machineId;
        final String alias;
        final String model;
        final String regionSign;
        final int idle;
        final int total;
        final Long hourlyMilli;
        final Long maxExpansionGb;

        Offer(String machineId, String alias, String model, String regionSign,
              int idle, int total, Long hourlyMilli, Long maxExpansionGb) {
            this.machineId = machineId;
            this.alias = alias == null || alias.trim().isEmpty() ? machineId : alias;
            this.model = model;
            this.regionSign = regionSign;
            this.idle = idle;
            this.total = total;
            this.hourlyMilli = hourlyMilli;
            this.maxExpansionGb = maxExpansionGb;
        }

        String rentalUrl() {
            return OfficialUrls.rental(regionSign, machineId);
        }
    }

    static final class RegionPoll {
        final Region region;
        final List<Stock> stocks;
        final Map<String, List<Offer>> offersByModel;
        final String error;
        final String quoteError;
        final boolean accountLevelKnown;
        final long checkedAt;

        RegionPoll(Region region, List<Stock> stocks, List<Offer> offers,
                   String quoteError, boolean accountLevelKnown) {
            this.region = region;
            this.stocks = stocks;
            this.error = null;
            this.quoteError = quoteError;
            this.accountLevelKnown = accountLevelKnown;
            this.checkedAt = System.currentTimeMillis();
            if (offers == null) {
                offersByModel = null;
            } else {
                offersByModel = new LinkedHashMap<>();
                for (Offer offer : offers) {
                    offersByModel.computeIfAbsent(offer.model, key -> new ArrayList<>()).add(offer);
                }
            }
        }

        RegionPoll(Region region, String error) {
            this.region = region;
            this.stocks = Collections.emptyList();
            this.offersByModel = null;
            this.error = error;
            this.quoteError = null;
            this.accountLevelKnown = false;
            this.checkedAt = System.currentTimeMillis();
        }

        boolean succeeded() { return error == null; }
        boolean quotesComplete() { return offersByModel != null; }

        List<Offer> offersFor(String model) {
            if (offersByModel == null) return Collections.emptyList();
            return offersByModel.getOrDefault(model, Collections.emptyList());
        }

        long actualIdle(Stock stock) {
            if (!quotesComplete()) return stock.idle;
            long total = 0;
            for (Offer offer : offersFor(stock.model)) total += offer.idle;
            return total;
        }

        Long lowestPrice(String model) {
            Long minimum = null;
            for (Offer offer : offersFor(model)) {
                if (offer.hourlyMilli != null && (minimum == null || offer.hourlyMilli < minimum)) {
                    minimum = offer.hourlyMilli;
                }
            }
            return minimum;
        }
    }
}
