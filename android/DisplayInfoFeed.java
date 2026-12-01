package com.androidinputpad;

import android.net.LocalServerSocket;
import android.net.LocalSocket;

import java.io.BufferedInputStream;
import java.io.DataInputStream;
import java.io.EOFException;
import java.io.InputStream;
import java.io.OutputStream;
import java.io.IOException;
import java.lang.reflect.Field;
import java.lang.reflect.Method;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.atomic.AtomicReference;
import java.util.concurrent.locks.LockSupport;

/** Keep the latest pointer sample and draw it independently of the ADB input reader. */
public final class DisplayInfoFeed {
    private static final long FRAME_INTERVAL = 8_000_000L;
    private static final long DISPLAY_INTERVAL = 250_000_000L;
    private static final long HEARTBEAT_INTERVAL = 750_000_000L;

    private DisplayInfoFeed() { }

    public static void main(String[] args) throws Exception {
        LocalServerSocket listener = new LocalServerSocket(args[0]);
        try {
            LocalSocket client = listener.accept();
            try { runClient(client); }
            finally { client.close(); }
        } finally {
            listener.close();
        }
    }

    private static void runClient(LocalSocket client) throws Exception {
        DisplayAccess access = new DisplayAccess();
        AtomicReference<Frame> latest = new AtomicReference<>(new Frame(false, 0, 0));

        try (CursorLayer cursor = new CursorLayer()) {
            OutputStream output = client.getOutputStream();
            DisplayState display = access.read();
            if (display == null)
                throw new IllegalStateException("Primary display is unavailable");
            report(output, display);

            Receiver receiver = new Receiver(client.getInputStream(), output, latest, Thread.currentThread());
            Thread reader = new Thread(receiver, "cursor-input");
            reader.setDaemon(true);
            reader.start();

            Frame drawn = null;
            long nextFrame = 0;
            long nextPoll = System.nanoTime() + DISPLAY_INTERVAL;
            long nextHeartbeat = System.nanoTime() + HEARTBEAT_INTERVAL;
            while (!receiver.finished) {
                long now = System.nanoTime();
                boolean displayChanged = false;
                boolean poll = now >= nextPoll;
                if (poll) {
                    DisplayState updated = access.read();
                    if (updated != null) {
                        displayChanged = !display.sameAs(updated);
                        display = updated;
                    }
                    nextPoll = now + DISPLAY_INTERVAL;
                }

                Frame frame = latest.get();
                if (displayChanged || (frame != drawn && now >= nextFrame) || (poll && frame == drawn)) {
                    if (frame.visible) {
                        cursor.move(map(frame.x, display.width), map(frame.y, display.height), display.stack);
                    } else {
                        cursor.hide();
                    }
                    drawn = frame;
                    nextFrame = System.nanoTime() + FRAME_INTERVAL;
                }
                if (displayChanged || now >= nextHeartbeat) {
                    report(output, display);
                    nextHeartbeat = now + HEARTBEAT_INTERVAL;
                }

                long deadline = Math.min(nextPoll, nextHeartbeat);
                if (latest.get() != drawn)
                    deadline = Math.min(deadline, nextFrame);
                long wait = deadline - System.nanoTime();
                if (wait > 0 && !receiver.finished)
                    LockSupport.parkNanos(wait);
            }
        }
    }

    private static void report(OutputStream output, DisplayState display) throws IOException {
        send(output, "DISPLAY " + display.width + " " + display.height + " " + display.rotation);
    }

    private static void send(OutputStream output, String line) throws IOException {
        synchronized (output) {
            output.write((line + "\n").getBytes(StandardCharsets.US_ASCII));
            output.flush();
        }
    }

    private static int map(int normalized, int span) {
        return (int) ((normalized * (long) (span - 1) + 32767) / 65535);
    }

    private static final class Receiver implements Runnable {
        private final InputStream input;
        private final OutputStream output;
        private final AtomicReference<Frame> latest;
        private final Thread renderer;
        volatile boolean finished;

        Receiver(InputStream input, OutputStream output, AtomicReference<Frame> latest, Thread renderer) {
            this.input = input;
            this.output = output;
            this.latest = latest;
            this.renderer = renderer;
        }

        @Override
        public void run() {
            DataInputStream commands = new DataInputStream(new BufferedInputStream(input));
            try {
                for (;;) {
                    int sequence = commands.readInt();
                    boolean visible = commands.readUnsignedByte() == 1;
                    latest.set(new Frame(visible, commands.readUnsignedShort(), commands.readUnsignedShort()));
                    LockSupport.unpark(renderer);
                    send(output, "ACK " + Integer.toUnsignedString(sequence));
                }
            } catch (EOFException disconnected) {
                // Closing the ADB stream ends this cursor session.
            } catch (java.io.IOException error) {
                System.err.println(error.getMessage());
            } finally {
                finished = true;
                LockSupport.unpark(renderer);
            }
        }
    }

    private static final class Frame {
        final boolean visible;
        final int x;
        final int y;

        Frame(boolean visible, int x, int y) {
            this.visible = visible;
            this.x = x;
            this.y = y;
        }
    }

    private static final class DisplayState {
        final int width;
        final int height;
        final int rotation;
        final int stack;

        DisplayState(int width, int height, int rotation, int stack) {
            this.width = width;
            this.height = height;
            this.rotation = rotation;
            this.stack = stack;
        }

        boolean sameAs(DisplayState other) {
            return width == other.width && height == other.height && rotation == other.rotation && stack == other.stack;
        }
    }

    private static final class DisplayAccess {
        private final Object displays;
        private final Method getInfo;
        private final Field width;
        private final Field height;
        private final Field rotation;
        private final Field stack;

        DisplayAccess() throws Exception {
            Class<?> manager = Class.forName("android.hardware.display.DisplayManagerGlobal");
            displays = manager.getMethod("getInstance").invoke(null);
            getInfo = manager.getMethod("getDisplayInfo", int.class);
            Class<?> info = Class.forName("android.view.DisplayInfo");
            width = info.getField("logicalWidth");
            height = info.getField("logicalHeight");
            rotation = info.getField("rotation");
            stack = info.getField("layerStack");
        }

        DisplayState read() throws Exception {
            Object info = getInfo.invoke(displays, 0);
            return info == null ? null :
                new DisplayState(width.getInt(info), height.getInt(info), rotation.getInt(info), stack.getInt(info));
        }
    }
}
