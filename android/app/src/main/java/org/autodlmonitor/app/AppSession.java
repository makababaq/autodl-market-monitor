package org.autodlmonitor.app;

final class AppSession {
    private static volatile String authorization;
    private AppSession() {}

    static String get() { return authorization; }
    static void set(String value) { authorization = MarketClient.normalizeAuthorization(value); }
    static void clear() { authorization = null; }
}
