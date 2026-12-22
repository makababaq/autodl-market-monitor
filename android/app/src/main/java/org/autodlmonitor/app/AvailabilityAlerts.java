package org.autodlmonitor.app;

import static org.autodlmonitor.app.MarketData.*;

import java.util.ArrayList;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;

final class AvailabilityAlerts {
    static final class Match {
        final String regionId;
        final String region;
        final String model;
        final long idle;
        final Long hourlyMilli;

        Match(Region region, String model, long idle, Long hourlyMilli) {
            this.regionId = region.id;
            this.region = region.name;
            this.model = model;
            this.idle = idle;
            this.hourlyMilli = hourlyMilli;
        }
    }

    private final Map<String, Match> previous = new LinkedHashMap<>();

    void reset() { previous.clear(); }

    List<Match> update(List<RegionPoll> results, MonitorFilter filter) {
        List<Match> changes = new ArrayList<>();
        if (!filter.valid) return changes;

        for (RegionPoll poll : results) {
            if (!poll.succeeded()) continue;
            Set<String> observed = new HashSet<>();
            for (Stock stock : poll.stocks) {
                if (!filter.matches(poll.region.id, stock.model)) continue;
                String key = poll.region.id + "\n" + stock.model;
                observed.add(key);
                Match old = previous.get(key);
                long idle = 0;
                Long price = null;

                if (poll.quotesComplete()) {
                    for (Offer offer : poll.offersFor(stock.model)) {
                        if (!filter.acceptsPrice(offer.hourlyMilli)) continue;
                        idle += offer.idle;
                        if (offer.hourlyMilli != null && (price == null || offer.hourlyMilli < price)) {
                            price = offer.hourlyMilli;
                        }
                    }
                } else if (stock.idle > 0) {
                    // A missing quote must not cause a false restock after a healthy response returns.
                    if (filter.maximumMilli > 0 || old != null) continue;
                    idle = stock.idle;
                }

                if (idle <= 0) {
                    previous.remove(key);
                    continue;
                }
                Match match = new Match(poll.region, stock.model, idle, price);
                if (old == null || price != null && (old.hourlyMilli == null || price < old.hourlyMilli)) {
                    changes.add(match);
                }
                // Keep the last known price when a host's quote temporarily disappears.
                previous.put(key, price == null && old != null && old.hourlyMilli != null
                        ? new Match(poll.region, stock.model, idle, old.hourlyMilli) : match);
            }
            previous.entrySet().removeIf(entry -> entry.getValue().regionId.equals(poll.region.id)
                    && !observed.contains(entry.getKey()));
        }
        return changes;
    }
}
