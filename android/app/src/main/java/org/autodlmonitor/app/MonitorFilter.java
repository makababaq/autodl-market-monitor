package org.autodlmonitor.app;

import static org.autodlmonitor.app.MarketClient.payload;

import org.json.JSONObject;

import java.math.BigDecimal;
import java.util.Locale;

final class MonitorFilter {
    final String model;
    final String keywords;
    final String region;
    final String maximumInput;
    final long maximumMilli;
    final boolean valid;
    final boolean onlyAvailable;
    final boolean lowPrice;

    MonitorFilter(String model, String keywords, String region, String maximumInput,
                  boolean validInput, boolean onlyAvailable, boolean lowPrice) {
        this.model = model == null ? "" : model;
        this.keywords = keywords == null ? "" : keywords;
        this.region = region == null ? "" : region;
        this.maximumInput = maximumInput == null ? "" : maximumInput;
        this.onlyAvailable = onlyAvailable;
        this.lowPrice = lowPrice;
        long limit = 0;
        boolean parsed = validInput;
        try {
            if (!this.maximumInput.trim().isEmpty()) {
                limit = new BigDecimal(this.maximumInput.trim()).movePointRight(3).longValueExact();
                if (limit < 0 || limit > 10_000_000) parsed = false;
            }
        } catch (ArithmeticException | NumberFormatException ex) {
            parsed = false;
        }
        this.maximumMilli = parsed ? limit : 0;
        this.valid = parsed;
    }

    static MonitorFilter fromJson(String saved) {
        try {
            JSONObject value = new JSONObject(saved);
            return new MonitorFilter(value.optString("model"), value.optString("keywords"),
                    value.optString("region"), value.optString("maximumInput"), value.optBoolean("valid", true),
                    value.optBoolean("onlyAvailable"), value.optBoolean("lowPrice"));
        } catch (Exception ex) {
            return new MonitorFilter("", "", "", "", true, false, false);
        }
    }

    JSONObject json() {
        return payload("model", model, "keywords", keywords, "region", region, "maximumInput", maximumInput,
                "valid", valid, "onlyAvailable", onlyAvailable, "lowPrice", lowPrice);
    }

    boolean matches(String regionId, String resourceModel) {
        if (!valid || !region.isEmpty() && !region.equals(regionId)) return false;
        boolean cpu = MarketData.isCpu(resourceModel);
        if ("@cpu".equals(model)) {
            if (!cpu) return false;
        } else if ("@gpu".equals(model)) {
            if (cpu) return false;
        } else if (!model.isEmpty() && !model.equals(resourceModel)) return false;

        String lower = resourceModel.toLowerCase(Locale.ROOT);
        String[] terms = keywords.toLowerCase(Locale.ROOT).split("[\\s\\p{javaWhitespace},，、;；]+");
        boolean hasTerm = false;
        for (String term : terms) {
            if (term.isEmpty()) continue;
            hasTerm = true;
            if (lower.contains(term)) return true;
        }
        return !hasTerm;
    }

    boolean acceptsPrice(Long price) {
        return valid && (maximumMilli == 0 || price != null && price <= maximumMilli);
    }

    boolean sameAlertCriteria(MonitorFilter other) {
        return model.equals(other.model) && keywords.equals(other.keywords) && region.equals(other.region)
                && maximumMilli == other.maximumMilli && valid == other.valid;
    }
}
