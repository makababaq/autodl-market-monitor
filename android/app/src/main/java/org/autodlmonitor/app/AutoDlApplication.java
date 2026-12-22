package org.autodlmonitor.app;

import android.app.Application;

public final class AutoDlApplication extends Application {
    private MonitorEngine engine;

    synchronized MonitorEngine monitorEngine() {
        if (engine == null) engine = new MonitorEngine(this);
        return engine;
    }
}
