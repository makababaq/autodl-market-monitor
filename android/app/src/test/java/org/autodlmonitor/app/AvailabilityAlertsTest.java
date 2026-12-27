package org.autodlmonitor.app;

import static org.autodlmonitor.app.MarketData.*;
import static org.junit.Assert.*;

import org.junit.Test;

import java.util.Arrays;
import java.util.Collections;
import java.util.List;

public class AvailabilityAlertsTest {
    private final Region region = new Region("district", "测试地区");

    private Offer offer(String id, String model, int idle, Long price) {
        return new Offer(id, id, model, "district-a", idle, 10, price, null);
    }

    private RegionPoll poll(int cpuIdle, Offer... offers) {
        List<Stock> stocks = Arrays.asList(new Stock("CPU-close-HT", cpuIdle, 10), new Stock("RTX 4090", 2, 8));
        return new RegionPoll(region, stocks, Arrays.asList(offers), null, true);
    }

    private MonitorFilter filter(String model, String keywords, String price) {
        return new MonitorFilter(model, keywords, "district", price, true, false, false);
    }

    @Test public void respectsModelRegionKeywordsAndPricePerHour() {
        MonitorFilter cpu = filter("@cpu", "CPU,5090", "0.4");
        assertTrue(cpu.matches("district", "CPU-close-HT"));
        assertFalse(cpu.matches("district", "RTX 5090"));
        assertFalse(cpu.matches("other", "CPU"));
        assertTrue(cpu.acceptsPrice(400L));
        assertFalse(cpu.acceptsPrice(401L));
        assertFalse(cpu.acceptsPrice(null));

        AvailabilityAlerts alerts = new AvailabilityAlerts();
        RegionPoll result = poll(5, offer("cheap", "CPU-close-HT", 3, 250L),
                offer("expensive", "CPU-close-HT", 2, 450L), offer("gpu", "RTX 4090", 2, 200L));
        List<AvailabilityAlerts.Match> matches = alerts.update(Collections.singletonList(result), cpu);
        assertEquals(1, matches.size());
        assertEquals("CPU-close-HT", matches.get(0).model);
        assertEquals(3, matches.get(0).idle);
        assertEquals(Long.valueOf(250), matches.get(0).hourlyMilli);
        assertTrue(alerts.update(Collections.singletonList(result), cpu).isEmpty());
    }

    @Test public void sendsRestockAndPriceDropWithoutRepeatedAlerts() {
        AvailabilityAlerts alerts = new AvailabilityAlerts();
        MonitorFilter cpu = filter("@cpu", "", "0.5");
        RegionPoll initial = poll(3, offer("cpu", "CPU-close-HT", 3, 400L));
        assertEquals(1, alerts.update(Collections.singletonList(initial), cpu).size());
        assertTrue(alerts.update(Collections.singletonList(initial), cpu).isEmpty());

        RegionPoll cheaper = poll(3, offer("cpu", "CPU-close-HT", 3, 350L));
        assertEquals(Long.valueOf(350), alerts.update(Collections.singletonList(cheaper), cpu).get(0).hourlyMilli);
        assertTrue(alerts.update(Collections.singletonList(cheaper), cpu).isEmpty());
        assertTrue(alerts.update(Collections.singletonList(poll(0)), cpu).isEmpty());
        assertEquals(1, alerts.update(Collections.singletonList(cheaper), cpu).size());
    }

    @Test public void failedQueriesAndMissingPricesCannotCreateFalseBudgetAlerts() {
        AvailabilityAlerts alerts = new AvailabilityAlerts();
        MonitorFilter capped = filter("@cpu", "", "0.4");
        RegionPoll known = poll(3, offer("cpu", "CPU-close-HT", 3, 250L));
        assertEquals(1, alerts.update(Collections.singletonList(known), capped).size());
        assertTrue(alerts.update(Collections.singletonList(new RegionPoll(region, "网络错误")), capped).isEmpty());
        RegionPoll incomplete = new RegionPoll(region, known.stocks, null, "报价暂缺", true);
        assertTrue(alerts.update(Collections.singletonList(incomplete), capped).isEmpty());
        assertTrue(alerts.update(Collections.singletonList(known), capped).isEmpty());

        alerts.reset();
        assertTrue(alerts.update(Collections.singletonList(incomplete), capped).isEmpty());
        assertEquals(1, alerts.update(Collections.singletonList(known), capped).size());
        assertTrue(alerts.update(Collections.singletonList(known), capped).isEmpty());
    }

    @Test public void retainsPreviousMatchDuringUnknownUncappedQuote() {
        AvailabilityAlerts alerts = new AvailabilityAlerts();
        MonitorFilter all = filter("", "", "");
        RegionPoll known = poll(3, offer("cpu", "CPU-close-HT", 3, 250L));
        RegionPoll incomplete = new RegionPoll(region, Collections.singletonList(known.stocks.get(0)), null, "报价暂缺", true);
        assertEquals(1, alerts.update(Collections.singletonList(known), all).size());
        assertTrue(alerts.update(Collections.singletonList(incomplete), all).isEmpty());
        assertTrue(alerts.update(Collections.singletonList(known), all).isEmpty());
        alerts.reset();
        assertNull(alerts.update(Collections.singletonList(incomplete), all).get(0).hourlyMilli);
    }

    @Test public void persistsCriteriaAndRejectsInvalidLimits() {
        MonitorFilter original = new MonitorFilter("@gpu", "4090，5090", "district", "1.25", true, true, true);
        MonitorFilter restored = MonitorFilter.fromJson(original.json().toString());
        assertTrue(original.sameAlertCriteria(restored));
        assertTrue(restored.onlyAvailable);
        assertTrue(restored.lowPrice);
        assertEquals(1250, restored.maximumMilli);
        assertTrue(restored.matches("district", "RTX 5090"));
        assertFalse(restored.matches("district", "CPU"));
        assertTrue(original.sameAlertCriteria(new MonitorFilter("@gpu", "4090，5090", "district", "1.250", true, false, false)));
        assertFalse(filter("", "", "-1").valid);
        assertFalse(filter("", "", "0.0001").valid);
        assertFalse(filter("", "", "10001").valid);
    }
}
