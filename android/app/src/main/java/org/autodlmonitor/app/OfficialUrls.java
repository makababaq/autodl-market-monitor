package org.autodlmonitor.app;

import java.net.URI;
import java.net.URLEncoder;
import java.io.UnsupportedEncodingException;

final class OfficialUrls {
    static final String ROOT = "https://www.autodl.com";
    static final String MARKET = ROOT + "/market/list";
    static final String LOGIN = ROOT + "/login?url=%2Fmarket%2Flist";
    static final String LOCAL_SESSION = ROOT + "/__autodl-monitor-local-session";

    private OfficialUrls() {}

    static boolean isOfficial(String address) {
        if (address == null) return false;
        try {
            URI uri = URI.create(address);
            String host = uri.getHost();
            return "https".equalsIgnoreCase(uri.getScheme())
                    && uri.getUserInfo() == null
                    && (uri.getPort() == -1 || uri.getPort() == 443)
                    && ("www.autodl.com".equalsIgnoreCase(host) || "autodl.com".equalsIgnoreCase(host));
        } catch (IllegalArgumentException ex) {
            return false;
        }
    }

    static boolean isApi(String address) {
        return isOfficial(address) && URI.create(address).getPath().startsWith("/api/v1/");
    }

    static boolean isRental(String address) {
        return isOfficial(address) && URI.create(address).getPath().startsWith("/create/");
    }

    static String rental(String regionSign, String machineId) {
        return ROOT + "/create/" + segment(regionSign) + "/" + segment(machineId) + "/1/payg";
    }

    private static String segment(String value) {
        try {
            return URLEncoder.encode(value, "UTF-8").replace("+", "%20");
        } catch (UnsupportedEncodingException ex) {
            throw new AssertionError(ex);
        }
    }
}
