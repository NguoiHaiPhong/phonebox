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
import java.io.InputStream

/** Draws inside PhoneBox and dispatches input only into its own WebView, including HTML frames. */
class PcMouse(private val activity: Activity, private val web: WebView, private val link: AgentLink) : View(activity) {
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG)
    private var xPos = 0f
    private var yPos = 0f
    private var downAt = 0L
    private var captured = false
    @Volatile private var stopped = false
    @Volatile private var input: InputStream? = null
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
        if (worker != null) closeStream()
        else if (!stopped && w > 0 && h > 0) start()
    }

    private fun start() {
        if (worker != null) return
        post(watchdog)
        worker = Thread({
            while (!stopped) {
                try {
                    val size = viewport
                    val stream = if (size.first > 0 && size.second > 0)
                        link.usbStream("/api/pc-mouse/stream?width=" + size.first + "&height=" + size.second, 4000)
                    else null
                    if (stream != null) {
                        input = stream
                        stream.bufferedReader(Charsets.UTF_8).use { reader ->
                            while (!stopped && size == viewport) {
                                val line = reader.readLine() ?: break
                                if (line.length > 256) break
                                val event = JSONObject(line)
                                lastMessage = SystemClock.elapsedRealtime()
                                if (event.optString("type") != "ping")
                                    post { if (!stopped && size == viewport) apply(event) }
                            }
                        }
                    }
                } catch (_: Exception) {
                    // The stream reconnects after USB removal or an agent restart.
                } finally {
                    runCatching { input?.close() }
                    input = null
                    post { release() }
                }
                if (!stopped) try { Thread.sleep(1500) } catch (_: InterruptedException) { }
            }
        }, "pc-mouse").apply { isDaemon = true; start() }
    }

    fun stop() {
        stopped = true
        removeCallbacks(watchdog)
        closeStream()
        worker?.interrupt()
        // A new activity owns a new PcMouse. onPause stops only foreground input.
        release()
    }

    private fun closeStream() {
        val closing = input ?: return
        // HttpURLConnection can drain a response while closing. Never wait for USB I/O on the UI thread.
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
                position(xPos + event.optDouble("dx", 0.0).toFloat().coerceIn(-500f, 500f),
                    yPos + event.optDouble("dy", 0.0).toFloat().coerceIn(-500f, 500f))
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
                mouse(MotionEvent.ACTION_SCROLL, event.optDouble("dy", 0.0).toFloat().coerceIn(-480f, 480f) / 120f)
            }
            "back" -> if (captured) activity.onBackPressed()
        }
        invalidate()
    }

    private fun position(x: Float, y: Float, hover: Int = MotionEvent.ACTION_HOVER_MOVE) {
        xPos = x.coerceIn(0f, (width - 1).coerceAtLeast(0).toFloat())
        yPos = y.coerceIn(0f, (height - 1).coerceAtLeast(0).toFloat())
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
        val pointer = Path().apply {
            moveTo(xPos, yPos)
            lineTo(xPos + 3, yPos + 23)
            lineTo(xPos + 9, yPos + 17)
            lineTo(xPos + 19, yPos + 17)
            close()
        }
        paint.style = Paint.Style.FILL
        paint.color = Color.WHITE
        canvas.drawPath(pointer, paint)
        paint.style = Paint.Style.STROKE
        paint.strokeWidth = 2f
        paint.color = Color.BLACK
        canvas.drawPath(pointer, paint)
    }
}
