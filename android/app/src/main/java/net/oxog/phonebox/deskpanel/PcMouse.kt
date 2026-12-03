package net.oxog.phonebox.deskpanel

import android.app.Activity
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Path
import android.os.SystemClock
import android.view.InputDevice
import android.view.MotionEvent
import android.view.View
import android.webkit.WebView
import org.json.JSONObject
import java.io.Closeable

/** Draws inside PhoneBox and dispatches input only into its own WebView, including HTML frames. */
class PcMouse(private val activity: Activity, private val web: WebView, private val link: AgentLink) : View(activity) {
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG)
    private val pointer = Path()
    private val gate = Any()
    private var xPos = 0f
    private var yPos = 0f
    private var downAt = 0L
    private var captured = false
    @Volatile private var stopped = false
    @Volatile private var generation = 0
    @Volatile private var current: Closeable? = null
    @Volatile private var lastMessage = 0L
    @Volatile private var viewport = 0 to 0
    private var worker: Thread? = null
    private val watchdog = object : Runnable {
        override fun run() {
            if (stopped) return
            if (captured && SystemClock.elapsedRealtime() - lastMessage > 3000) release()
            postDelayed(this, 500)
        }
    }

    override fun onSizeChanged(w: Int, h: Int, oldw: Int, oldh: Int) {
        super.onSizeChanged(w, h, oldw, oldh)
        viewport = w to h
        release()
        val hasWorker = synchronized(gate) { worker != null }
        if (hasWorker) closeActiveAsync()
        else if (!stopped && w > 0 && h > 0) start()
    }

    private fun start() {
        val thread: Thread
        synchronized(gate) {
            if (stopped || worker != null) return
            val gen = ++generation
            thread = Thread({ loop(gen) }, "pc-mouse").apply { isDaemon = true }
            worker = thread
        }
        post(watchdog)
        thread.start()
    }

    private fun loop(gen: Int) {
        val alive = { !stopped && gen == generation }
        while (alive()) {
            var stream: AgentLink.UsbStream? = null
            try {
                val size = viewport
                val path = streamPath(size.first, size.second)
                val opened = if (path != null) link.usbStream(path, 4000) else null
                if (opened != null) {
                    val attached = synchronized(gate) {
                        if (!alive() || size != viewport) false
                        else {
                            stream = opened
                            current = opened
                            true
                        }
                    }
                    if (!attached) {
                        runCatching { opened.close() }
                        continue
                    }
                    opened.body.bufferedReader(Charsets.UTF_8).use { reader ->
                        while (alive() && size == viewport) {
                            val line = reader.readLine() ?: break
                            if (line.length > MAX_LINE_LENGTH) break
                            val event = JSONObject(line)
                            lastMessage = SystemClock.elapsedRealtime()
                            if (event.optString("type") != "ping")
                                post { if (alive() && size == viewport) apply(event) }
                        }
                    }
                }
            } catch (_: Exception) {
                // The stream reconnects after USB removal or an agent restart.
            } finally {
                synchronized(gate) { if (current === stream) current = null }
                runCatching { stream?.close() }
                if (alive()) post { if (alive()) release() }
            }
            if (alive()) try { Thread.sleep(1500) } catch (_: InterruptedException) { }
        }
    }

    fun stop() {
        val closing: Closeable?
        val thread: Thread?
        synchronized(gate) {
            stopped = true
            ++generation
            closing = current
            current = null
            thread = worker
            worker = null
        }
        removeCallbacks(watchdog)
        if (closing != null) closeAsync(closing)
        thread?.interrupt()
        // A new activity owns a new PcMouse. onPause stops only foreground input.
        release()
    }

    private fun closeActiveAsync() {
        val closing = synchronized(gate) {
            val active = current
            current = null
            active
        } ?: return
        closeAsync(closing)
    }

    private fun closeAsync(closing: Closeable) {
        // Disconnecting an HttpURLConnection can touch socket state. Never wait for USB I/O on the UI thread.
        Thread({ runCatching { closing.close() } }, "pc-mouse-close").apply { isDaemon = true; start() }
    }

    private fun touch(action: Int) {
        val now = SystemClock.uptimeMillis()
        val event = MotionEvent.obtain(downAt, now, action, xPos, yPos, 0)
        event.source = InputDevice.SOURCE_TOUCHSCREEN
        try { web.dispatchTouchEvent(event) } finally { event.recycle() }
    }

    private fun release() {
        if (downAt != 0L) touch(MotionEvent.ACTION_CANCEL)
        else if (captured) mouse(MotionEvent.ACTION_HOVER_EXIT)
        downAt = 0L
        captured = false
        invalidate()
    }

    private fun apply(event: JSONObject) {
        when (event.optString("type")) {
            "capture" -> {
                release()
                captured = true
                position(event.optDouble("x", width / 2.0).toFloat(),
                    event.optDouble("y", height / 2.0).toFloat(), MotionEvent.ACTION_HOVER_ENTER)
            }
            "release" -> release()
            "move" -> if (captured) {
                position(xPos + clampMoveDelta(event.optDouble("dx", 0.0)),
                    yPos + clampMoveDelta(event.optDouble("dy", 0.0)))
            }
            "position" -> if (captured) {
                position(event.optDouble("x", xPos.toDouble()).toFloat(),
                    event.optDouble("y", yPos.toDouble()).toFloat())
            }
            "down" -> if (captured && downAt == 0L) {
                mouse(MotionEvent.ACTION_HOVER_EXIT)
                downAt = SystemClock.uptimeMillis()
                touch(MotionEvent.ACTION_DOWN)
            }
            "up" -> if (downAt != 0L) {
                touch(MotionEvent.ACTION_UP)
                downAt = 0L
                mouse(MotionEvent.ACTION_HOVER_ENTER)
            }
            "scroll" -> if (captured && downAt == 0L) {
                mouse(MotionEvent.ACTION_SCROLL, scrollAxisDelta(event.optDouble("dy", 0.0)))
            }
            "back" -> if (captured) triggerBack()
        }
        invalidate()
    }

    @Suppress("DEPRECATION")
    private fun triggerBack() {
        activity.onBackPressed()
    }

    private fun position(x: Float, y: Float, hover: Int = MotionEvent.ACTION_HOVER_MOVE) {
        xPos = clampCoordinate(x, width)
        yPos = clampCoordinate(y, height)
        if (downAt != 0L) touch(MotionEvent.ACTION_MOVE) else mouse(hover)
    }

    private fun mouse(action: Int, scroll: Float = 0f) {
        val properties = MotionEvent.PointerProperties().apply {
            id = 0
            toolType = MotionEvent.TOOL_TYPE_MOUSE
        }
        val coordinates = MotionEvent.PointerCoords().apply {
            x = xPos
            y = yPos
            if (scroll != 0f) setAxisValue(MotionEvent.AXIS_VSCROLL, scroll)
        }
        val now = SystemClock.uptimeMillis()
        val event = MotionEvent.obtain(now, now, action, 1,
            arrayOf(properties), arrayOf(coordinates), 0, 0, 1f, 1f, 0, 0,
            InputDevice.SOURCE_MOUSE, 0)
        try { web.dispatchGenericMotionEvent(event) } finally { event.recycle() }
    }

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        if (!captured) return
        val s = cursorScale(resources.displayMetrics.density)
        pointer.reset()
        pointer.moveTo(xPos, yPos)
        pointer.lineTo(xPos + 3f * s, yPos + 23f * s)
        pointer.lineTo(xPos + 9f * s, yPos + 17f * s)
        pointer.lineTo(xPos + 19f * s, yPos + 17f * s)
        pointer.close()
        paint.style = Paint.Style.FILL
        paint.color = Color.WHITE
        canvas.drawPath(pointer, paint)
        paint.style = Paint.Style.STROKE
        paint.strokeWidth = 2f * s
        paint.color = Color.BLACK
        canvas.drawPath(pointer, paint)
    }

    companion object {
        internal const val MAX_LINE_LENGTH = 256
        internal fun cursorScale(density: Float): Float = density.coerceIn(1f, 4f)
        internal fun clampCoordinate(value: Float, size: Int): Float = value.coerceIn(0f, (size - 1).coerceAtLeast(0).toFloat())
        internal fun clampMoveDelta(delta: Double): Float = delta.toFloat().coerceIn(-500f, 500f)
        internal fun scrollAxisDelta(dy: Double): Float = dy.toFloat().coerceIn(-480f, 480f) / 120f
        internal fun streamPath(width: Int, height: Int): String? =
            if (width > 0 && height > 0) "/api/pc-mouse/stream?width=$width&height=$height" else null
    }
}
