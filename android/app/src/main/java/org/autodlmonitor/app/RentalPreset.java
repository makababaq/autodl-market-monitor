package org.autodlmonitor.app;

import static org.autodlmonitor.app.MarketClient.payload;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.util.Arrays;
import java.util.Locale;

final class RentalPreset {
    static final RentalPreset DEFAULT = new RentalPreset(
            new String[]{"Miniconda", "conda3", "Ubuntu 22.04", "11.8"}, 0);

    private final String[] image;
    private final int expansionGb;

    private RentalPreset(String[] image, int expansionGb) {
        this.image = image;
        this.expansionGb = expansionGb;
    }

    static RentalPreset parse(String text) {
        if (text == null || text.length() > 4096) return null;
        try {
            JSONObject data = new JSONObject(text);
            JSONArray parts = data.getJSONArray("image");
            Object size = data.get("expansionGb");
            if (parts.length() != 4 || !(size instanceof Integer) || (Integer) size < 0) return null;
            String[] labels = new String[4];
            for (int i = 0; i < labels.length; i++) {
                String label = parts.getString(i).trim();
                if (label.isEmpty() || label.length() > 64 || label.contains("/")
                        || label.chars().anyMatch(Character::isISOControl)) return null;
                labels[i] = label;
            }
            return new RentalPreset(labels, (Integer) size);
        } catch (JSONException ex) {
            return null;
        }
    }

    JSONObject json() {
        return payload("image", new JSONArray(Arrays.asList(image)), "expansionGb", expansionGb);
    }

    String description() {
        return description(expansionGb);
    }

    String description(int actualGb) {
        String name = image[0].equals("Miniconda") && image[1].equals("conda3")
                ? "Miniconda3" : image[0] + " " + image[1];
        String cuda = image[3].toLowerCase(Locale.ROOT).startsWith("cuda") ? image[3] : "CUDA " + image[3];
        String disk = actualGb == 0 ? "不扩容" : "扩容 " + actualGb + " GB";
        if (actualGb < expansionGb) disk += "（主机上限 " + actualGb + " GB，目标 " + expansionGb + " GB）";
        return name + " · " + image[2] + " · " + cuda + " · " + disk;
    }
}
