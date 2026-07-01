package com.codex.etstracker;

import android.app.Activity;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.hardware.Sensor;
import android.hardware.SensorEvent;
import android.hardware.SensorEventListener;
import android.hardware.SensorManager;
import android.os.Bundle;
import android.os.SystemClock;
import android.view.Gravity;
import android.view.View;
import android.view.WindowManager;
import android.widget.Button;
import android.widget.EditText;
import android.widget.ArrayAdapter;
import android.widget.AdapterView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.Spinner;
import android.widget.TextView;
import android.text.InputType;

import java.io.BufferedReader;
import java.io.BufferedWriter;
import java.io.InputStreamReader;
import java.io.OutputStreamWriter;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.util.Locale;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicLong;
import java.util.concurrent.atomic.AtomicReference;

public final class MainActivity extends Activity implements SensorEventListener {
    private static final int PORT = 4242;
    private static final int GREEN = Color.rgb(107, 255, 135);
    private static final int MUTED = Color.rgb(171, 190, 178);

    private final AtomicReference<float[]> latestQuaternion =
            new AtomicReference<>(new float[]{1f, 0f, 0f, 0f});
    private final AtomicLong sampleSequence = new AtomicLong();
    private final AtomicBoolean centerRequested = new AtomicBoolean(false);
    private final AtomicInteger pendingRateAck = new AtomicInteger();

    private SensorManager sensorManager;
    private Sensor orientationSensor;
    private boolean rawGyroscopeFallback;
    private long lastGyroTimestamp;
    private final float[] integratedQ = {1f, 0f, 0f, 0f};
    private LinkThread linkThread;
    private SharedPreferences preferences;
    private volatile boolean wifiMode;
    private volatile String serverHost = "";
    private volatile String pairingCode = "";
    private volatile int sensorRateHz = 100;
    private boolean resumed;

    private TextView connectionView;
    private TextView sensorView;
    private TextView rateView;
    private TextView valuesView;
    private EditText hostInput;
    private EditText pairingInput;
    private Button usbModeButton;
    private Button wifiModeButton;
    private Spinner rateSpinner;
    private long sampleWindowStarted;
    private int sampleCount;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        preferences = getSharedPreferences("connection", MODE_PRIVATE);
        wifiMode = preferences.getBoolean("wifiMode", false);
        serverHost = preferences.getString("serverHost", "");
        pairingCode = preferences.getString("pairingCode", "");
        sensorRateHz = preferences.getInt("sensorRateHz", 100);
        buildUi();

        sensorManager = (SensorManager) getSystemService(SENSOR_SERVICE);
        orientationSensor = sensorManager.getDefaultSensor(Sensor.TYPE_GAME_ROTATION_VECTOR);
        if (orientationSensor == null) {
            orientationSensor = sensorManager.getDefaultSensor(Sensor.TYPE_ROTATION_VECTOR);
        }
        if (orientationSensor == null) {
            orientationSensor = sensorManager.getDefaultSensor(Sensor.TYPE_GYROSCOPE);
            rawGyroscopeFallback = orientationSensor != null;
        }

        if (orientationSensor == null) {
            sensorView.setText("未找到可用的旋转传感器");
            connectionView.setText("无法启动");
            connectionView.setTextColor(Color.rgb(255, 104, 104));
        } else {
            String suffix = rawGyroscopeFallback ? "（原始积分，会缓慢漂移）" : "";
            sensorView.setText(orientationSensor.getName() + suffix);
        }
    }

    private void buildUi() {
        int pad = dp(24);
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setPadding(pad, pad, pad, pad);
        root.setBackgroundColor(Color.rgb(7, 24, 14));

        TextView title = text("ETS2 Gyro Track", 30, GREEN);
        title.setTypeface(null, android.graphics.Typeface.BOLD);
        root.addView(title);

        TextView subtitle = text("旧手机陀螺仪 · USB 低延迟头部跟踪", 15, MUTED);
        LinearLayout.LayoutParams subtitleLp =
                new LinearLayout.LayoutParams(-1, -2);
        subtitleLp.setMargins(0, dp(4), 0, dp(36));
        root.addView(subtitle, subtitleLp);

        root.addView(label("连接方式"));
        LinearLayout modes = new LinearLayout(this);
        modes.setOrientation(LinearLayout.HORIZONTAL);
        usbModeButton = new Button(this);
        usbModeButton.setText("使用 USB");
        usbModeButton.setAllCaps(false);
        wifiModeButton = new Button(this);
        wifiModeButton.setText("使用 Wi-Fi");
        wifiModeButton.setAllCaps(false);
        modes.addView(usbModeButton, new LinearLayout.LayoutParams(0, dp(50), 1));
        LinearLayout.LayoutParams wifiButtonLp =
                new LinearLayout.LayoutParams(0, dp(50), 1);
        wifiButtonLp.setMargins(dp(8), 0, 0, 0);
        modes.addView(wifiModeButton, wifiButtonLp);
        root.addView(modes);

        hostInput = new EditText(this);
        hostInput.setSingleLine(true);
        hostInput.setHint("电脑 IP，例如 192.168.1.10");
        hostInput.setText(serverHost);
        hostInput.setTextColor(Color.WHITE);
        hostInput.setHintTextColor(Color.rgb(120, 145, 128));
        hostInput.setInputType(
                InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS);
        root.addView(hostInput, new LinearLayout.LayoutParams(-1, dp(58)));

        pairingInput = new EditText(this);
        pairingInput.setSingleLine(true);
        pairingInput.setHint("电脑端显示的 6 位配对码");
        pairingInput.setText(pairingCode);
        pairingInput.setTextColor(Color.WHITE);
        pairingInput.setHintTextColor(Color.rgb(120, 145, 128));
        pairingInput.setInputType(InputType.TYPE_CLASS_NUMBER);
        root.addView(pairingInput, new LinearLayout.LayoutParams(-1, dp(58)));

        root.addView(label("传感器频率"));
        rateSpinner = new Spinner(this);
        String[] rates = {
                "50 Hz（省电）",
                "100 Hz（推荐）",
                "200 Hz（最高）"
        };
        ArrayAdapter<String> rateAdapter = new ArrayAdapter<>(
                this, android.R.layout.simple_spinner_item, rates);
        rateAdapter.setDropDownViewResource(
                android.R.layout.simple_spinner_dropdown_item);
        rateSpinner.setAdapter(rateAdapter);
        rateSpinner.setSelection(
                sensorRateHz >= 200 ? 2 : sensorRateHz >= 100 ? 1 : 0);
        rateSpinner.setOnItemSelectedListener(new AdapterView.OnItemSelectedListener() {
            @Override
            public void onItemSelected(
                    AdapterView<?> parent, View view, int position, long id) {
                int selected = position == 2 ? 200 : position == 1 ? 100 : 50;
                if (sensorRateHz == selected) {
                    return;
                }
                sensorRateHz = selected;
                preferences.edit().putInt("sensorRateHz", selected).apply();
                if (resumed && sensorManager != null && orientationSensor != null) {
                    registerOrientationSensor();
                }
            }

            @Override
            public void onNothingSelected(AdapterView<?> parent) {
            }
        });
        root.addView(rateSpinner, new LinearLayout.LayoutParams(-1, dp(56)));

        usbModeButton.setOnClickListener(v -> applyConnectionMode(false));
        wifiModeButton.setOnClickListener(v -> applyConnectionMode(true));
        updateModeControls();

        connectionView = text("等待电脑连接…", 24, Color.rgb(255, 190, 92));
        connectionView.setGravity(Gravity.CENTER);
        connectionView.setPadding(0, dp(26), 0, dp(26));
        root.addView(connectionView, new LinearLayout.LayoutParams(-1, -2));

        root.addView(label("姿态传感器"));
        sensorView = text("正在检测…", 16, Color.WHITE);
        root.addView(sensorView);

        root.addView(spacer(22));
        root.addView(label("采样率"));
        rateView = text("0 Hz", 16, Color.WHITE);
        root.addView(rateView);

        root.addView(spacer(22));
        root.addView(label("四元数（w, x, y, z）"));
        valuesView = text("1.000  0.000  0.000  0.000", 15, Color.WHITE);
        root.addView(valuesView);

        Button center = new Button(this);
        center.setText("居中");
        center.setTextSize(20);
        center.setAllCaps(false);
        center.setOnClickListener(v -> {
            centerRequested.set(true);
            connectionView.setText("已发送居中");
        });
        LinearLayout.LayoutParams buttonLp = new LinearLayout.LayoutParams(-1, dp(58));
        buttonLp.setMargins(0, dp(42), 0, dp(18));
        root.addView(center, buttonLp);

        TextView help = text(
                "USB：电脑端点击“连接 USB 手机”。\n" +
                "Wi-Fi：两台设备在同一局域网，填写电脑 IP 与配对码。\n" +
                "采样率可在手机或电脑端调校区设置。\n" +
                "两种方式都不会把姿态发送到互联网。",
                14, MUTED);
        help.setGravity(Gravity.CENTER);
        help.setLineSpacing(0, 1.25f);
        root.addView(help);

        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        scroll.addView(root);
        setContentView(scroll);
    }

    private void applyConnectionMode(boolean useWifi) {
        if (useWifi) {
            String host = hostInput.getText().toString().trim();
            String code = pairingInput.getText().toString().trim();
            if (host.isEmpty()) {
                connectionView.setText("请填写电脑 IP");
                connectionView.setTextColor(Color.rgb(255, 104, 104));
                return;
            }
            if (!code.matches("\\d{6}")) {
                connectionView.setText("请输入电脑端的 6 位配对码");
                connectionView.setTextColor(Color.rgb(255, 104, 104));
                return;
            }
            serverHost = host;
            pairingCode = code;
        }

        wifiMode = useWifi;
        preferences.edit()
                .putBoolean("wifiMode", wifiMode)
                .putString("serverHost", serverHost)
                .putString("pairingCode", pairingCode)
                .apply();
        updateModeControls();
        restartLink();
    }

    private void updateModeControls() {
        if (usbModeButton == null || wifiModeButton == null) {
            return;
        }
        usbModeButton.setEnabled(wifiMode);
        wifiModeButton.setEnabled(!wifiMode);
        hostInput.setEnabled(true);
        pairingInput.setEnabled(true);
    }

    private void restartLink() {
        if (linkThread != null) {
            linkThread.shutdown();
        }
        linkThread = new LinkThread();
        linkThread.start();
    }

    private TextView label(String value) {
        TextView view = text(value, 13, MUTED);
        view.setAllCaps(false);
        return view;
    }

    private TextView text(String value, int sp, int color) {
        TextView view = new TextView(this);
        view.setText(value);
        view.setTextSize(sp);
        view.setTextColor(color);
        return view;
    }

    private View spacer(int height) {
        View view = new View(this);
        view.setLayoutParams(new LinearLayout.LayoutParams(1, dp(height)));
        return view;
    }

    private int dp(int value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }

    @Override
    protected void onResume() {
        super.onResume();
        resumed = true;
        if (orientationSensor != null) {
            sampleWindowStarted = SystemClock.elapsedRealtime();
            sampleCount = 0;
            registerOrientationSensor();
            restartLink();
        }
    }

    private void registerOrientationSensor() {
        sensorManager.unregisterListener(this);
        int samplingPeriodUs = 1_000_000 / Math.max(1, sensorRateHz);
        sensorManager.registerListener(
                this, orientationSensor, samplingPeriodUs, 0);
    }

    private void applySensorRateFromDesktop(int requestedRate) {
        if (requestedRate != 50 && requestedRate != 100 && requestedRate != 200) {
            return;
        }
        runOnUiThread(() -> {
            sensorRateHz = requestedRate;
            preferences.edit()
                    .putInt("sensorRateHz", requestedRate)
                    .apply();
            int selection = requestedRate == 200 ? 2 : requestedRate == 100 ? 1 : 0;
            if (rateSpinner.getSelectedItemPosition() != selection) {
                rateSpinner.setSelection(selection);
            }
            if (resumed && sensorManager != null && orientationSensor != null) {
                sampleWindowStarted = SystemClock.elapsedRealtime();
                sampleCount = 0;
                registerOrientationSensor();
            }
            pendingRateAck.set(requestedRate);
        });
    }

    private void handleDesktopCommand(String command) {
        if (!command.startsWith("R ")) {
            return;
        }
        try {
            applySensorRateFromDesktop(
                    Integer.parseInt(command.substring(2).trim()));
        } catch (NumberFormatException ignored) {
        }
    }

    @Override
    protected void onPause() {
        resumed = false;
        sensorManager.unregisterListener(this);
        if (linkThread != null) {
            linkThread.shutdown();
            linkThread = null;
        }
        super.onPause();
    }

    @Override
    public void onSensorChanged(SensorEvent event) {
        float[] q;
        if (rawGyroscopeFallback) {
            integrateGyroscope(event);
            q = integratedQ.clone();
        } else {
            q = new float[4];
            SensorManager.getQuaternionFromVector(q, event.values);
            normalize(q);
        }
        latestQuaternion.set(q);
        sampleSequence.incrementAndGet();

        sampleCount++;
        long now = SystemClock.elapsedRealtime();
        long elapsed = now - sampleWindowStarted;
        if (elapsed >= 500) {
            final int hz = Math.round(sampleCount * 1000f / elapsed);
            final float[] shown = q;
            sampleCount = 0;
            sampleWindowStarted = now;
            runOnUiThread(() -> {
                rateView.setText(hz + " Hz");
                valuesView.setText(String.format(Locale.US,
                        "%.3f  %.3f  %.3f  %.3f",
                        shown[0], shown[1], shown[2], shown[3]));
            });
        }
    }

    private void integrateGyroscope(SensorEvent event) {
        if (lastGyroTimestamp != 0) {
            float dt = (event.timestamp - lastGyroTimestamp) * 1.0e-9f;
            float wx = event.values[0];
            float wy = event.values[1];
            float wz = event.values[2];
            float omega = (float) Math.sqrt(wx * wx + wy * wy + wz * wz);
            if (omega > 1.0e-5f && dt > 0f && dt < 0.2f) {
                float half = omega * dt * 0.5f;
                float s = (float) Math.sin(half) / omega;
                float[] dq = {
                        (float) Math.cos(half),
                        wx * s, wy * s, wz * s
                };
                multiplyInPlace(integratedQ, dq);
                normalize(integratedQ);
            }
        }
        lastGyroTimestamp = event.timestamp;
    }

    private static void multiplyInPlace(float[] a, float[] b) {
        float aw = a[0], ax = a[1], ay = a[2], az = a[3];
        float bw = b[0], bx = b[1], by = b[2], bz = b[3];
        a[0] = aw * bw - ax * bx - ay * by - az * bz;
        a[1] = aw * bx + ax * bw + ay * bz - az * by;
        a[2] = aw * by - ax * bz + ay * bw + az * bx;
        a[3] = aw * bz + ax * by - ay * bx + az * bw;
    }

    private static void normalize(float[] q) {
        float n = (float) Math.sqrt(
                q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3]);
        if (n > 1.0e-6f) {
            q[0] /= n;
            q[1] /= n;
            q[2] /= n;
            q[3] /= n;
        }
    }

    @Override
    public void onAccuracyChanged(Sensor sensor, int accuracy) {
        // Rotation-vector providers handle their own calibration.
    }

    private final class LinkThread extends Thread {
        private volatile boolean running = true;
        private Socket activeSocket;

        LinkThread() {
            super("usb-pose-link");
        }

        void shutdown() {
            running = false;
            interrupt();
            closeSocket();
        }

        @Override
        public void run() {
            while (running) {
                try (Socket socket = new Socket()) {
                    activeSocket = socket;
                    String targetHost = wifiMode ? serverHost : "127.0.0.1";
                    String mode = wifiMode ? "Wi-Fi" : "USB";
                    updateConnection(
                            "正在通过 " + mode + " 连接…",
                            Color.rgb(255, 190, 92));
                    socket.connect(new InetSocketAddress(targetHost, PORT), 1500);
                    socket.setTcpNoDelay(true);
                    socket.setKeepAlive(true);
                    updateConnection(
                            mode + " 已连接" +
                                    (wifiMode ? "\n" + targetHost : ""),
                            GREEN);

                    BufferedWriter writer = new BufferedWriter(new OutputStreamWriter(
                            socket.getOutputStream(), StandardCharsets.US_ASCII));
                    BufferedReader reader = new BufferedReader(new InputStreamReader(
                            socket.getInputStream(), StandardCharsets.US_ASCII));
                    Thread commandThread = new Thread(() -> {
                        try {
                            String command;
                            while (running && (command = reader.readLine()) != null) {
                                handleDesktopCommand(command);
                            }
                        } catch (Exception ignored) {
                        }
                    }, "pc-command-link");
                    commandThread.setDaemon(true);
                    commandThread.start();

                    writer.write("H " + (wifiMode ? pairingCode : "USB") + "\n");
                    writer.flush();
                    long lastSentSequence = -1;
                    while (running && socket.isConnected() && !socket.isClosed()) {
                        if (centerRequested.getAndSet(false)) {
                            writer.write("C\n");
                            writer.flush();
                        }
                        int confirmedRate = pendingRateAck.getAndSet(0);
                        if (confirmedRate != 0) {
                            writer.write("A R " + confirmedRate + "\n");
                            writer.flush();
                        }
                        long sequence = sampleSequence.get();
                        if (sequence == lastSentSequence) {
                            SystemClock.sleep(1);
                            continue;
                        }
                        lastSentSequence = sequence;
                        float[] q = latestQuaternion.get();
                        writer.write(String.format(Locale.US,
                                "Q %d %.8f %.8f %.8f %.8f\n",
                                SystemClock.elapsedRealtimeNanos(),
                                q[0], q[1], q[2], q[3]));
                        writer.flush();
                    }
                } catch (Exception ignored) {
                    if (running) {
                        updateConnection(
                                wifiMode
                                        ? "Wi-Fi 连接失败，正在重试…"
                                        : "等待 USB 连接…",
                                Color.rgb(255, 190, 92));
                        SystemClock.sleep(800);
                    }
                } finally {
                    activeSocket = null;
                }
            }
        }

        private void closeSocket() {
            Socket socket = activeSocket;
            if (socket != null) {
                try {
                    socket.close();
                } catch (Exception ignored) {
                }
            }
        }

        private void updateConnection(String value, int color) {
            runOnUiThread(() -> {
                connectionView.setText(value);
                connectionView.setTextColor(color);
            });
        }
    }
}
