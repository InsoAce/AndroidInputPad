package com.androidinputpad;

import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.PixelFormat;
import android.graphics.PorterDuff;
import android.view.Surface;

import java.lang.reflect.Method;

final class CursorLayer implements AutoCloseable {
    private static final int SIZE = 64;
    private static final int HOTSPOT = 5;
    private static final long REFRESH_INTERVAL_NS = 2_000_000_000L;
    private final Object layer;
    private final Object transaction;
    private final Surface surface;
    private final Method setPosition;
    private final Method setStack;
    private final Method show;
    private final Method hide;
    private final Method apply;
    private final Method remove;
    private final Method release;
    private final Method isValid;
    private int stack = -1;
    private boolean visible;
    private int lastX;
    private int lastY;
    private long paintedAt;
    private long verifiedAt;

    CursorLayer() throws Exception {
        Class<?> sc = Class.forName("android.view.SurfaceControl");
        Class<?> builderClass = Class.forName("android.view.SurfaceControl$Builder");
        Class<?> transactionClass = Class.forName("android.view.SurfaceControl$Transaction");
        Object builder = builderClass.getConstructor().newInstance();
        builderClass.getMethod("setName", String.class).invoke(builder, "AndroidInputPadCursor");
        // A cursor glyph is visual decoration and must be excluded from touch occlusion.
        int cursorFlags = sc.getField("CURSOR_WINDOW").getInt(null) | sc.getField("HIDDEN").getInt(null);
        builderClass.getMethod("setFlags", int.class).invoke(builder, cursorFlags);
        builderClass.getMethod("setBufferSize", int.class, int.class).invoke(builder, SIZE, SIZE);
        builderClass.getMethod("setFormat", int.class).invoke(builder, PixelFormat.TRANSLUCENT);
        layer = builderClass.getMethod("build").invoke(builder);
        release = sc.getMethod("release");
        isValid = sc.getMethod("isValid");
        transaction = transactionClass.getConstructor().newInstance();
        transactionClass.getMethod("setLayer", sc, int.class).invoke(transaction, layer, Integer.MAX_VALUE - 5);
        setPosition = transactionClass.getMethod("setPosition", sc, float.class, float.class);
        setStack = transactionClass.getMethod("setLayerStack", sc, int.class);
        show = transactionClass.getMethod("show", sc);
        hide = transactionClass.getMethod("hide", sc);
        apply = transactionClass.getMethod("apply");
        remove = transactionClass.getMethod("remove", sc);
        surface = (Surface) Surface.class.getConstructor().newInstance();
        Surface.class.getMethod("copyFrom", sc).invoke(surface, layer);
        paint();
    }

    private void paint() throws Surface.OutOfResourcesException {
        Canvas canvas = surface.lockCanvas(null);
        try {
            canvas.drawColor(0, PorterDuff.Mode.CLEAR);
            Paint ink = new Paint(Paint.ANTI_ALIAS_FLAG);
            Path arrow = new Path();
            arrow.moveTo(HOTSPOT, HOTSPOT);
            arrow.lineTo(52, 39);
            arrow.lineTo(32, 42);
            arrow.lineTo(38, 57);
            arrow.lineTo(30, 60);
            arrow.lineTo(22, 44);
            arrow.lineTo(HOTSPOT, 55);
            arrow.close();
            ink.setStyle(Paint.Style.FILL);
            ink.setColor(0xFF18202B);
            canvas.drawPath(arrow, ink);
            ink.setStyle(Paint.Style.STROKE);
            ink.setStrokeWidth(3);
            ink.setStrokeJoin(Paint.Join.ROUND);
            ink.setColor(0xFFFFFFFF);
            canvas.drawPath(arrow, ink);
        } finally {
            surface.unlockCanvasAndPost(canvas);
        }
        paintedAt = System.nanoTime();
    }

    void move(int x, int y, int displayStack) throws Exception {
        long now = System.nanoTime();
        boolean moved = stack != displayStack || x != lastX || y != lastY;
        if (now - verifiedAt >= REFRESH_INTERVAL_NS) {
            if (!surface.isValid() || !((Boolean) isValid.invoke(layer)))
                throw new IllegalStateException("The cursor surface was lost");
            verifiedAt = now;
        }
        boolean refresh = (!visible || !moved) && now - paintedAt >= REFRESH_INTERVAL_NS;
        if (refresh)
            paint();
        if (!refresh && visible && !moved)
            return;
        lastX = x;
        lastY = y;
        if (refresh || stack != displayStack) {
            setStack.invoke(transaction, layer, displayStack);
            stack = displayStack;
        }
        setPosition.invoke(transaction, layer, (float) (x - HOTSPOT), (float) (y - HOTSPOT));
        if (refresh || !visible) {
            show.invoke(transaction, layer);
            visible = true;
        }
        apply.invoke(transaction);
    }

    void hide() throws Exception {
        if (visible) {
            hide.invoke(transaction, layer);
            apply.invoke(transaction);
            visible = false;
        }
    }

    @Override
    public void close() throws Exception {
        try {
            remove.invoke(transaction, layer);
            apply.invoke(transaction);
        } finally {
            surface.release();
            release.invoke(layer);
        }
    }
}
