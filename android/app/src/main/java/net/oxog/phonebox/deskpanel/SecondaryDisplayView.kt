package net.oxog.phonebox.deskpanel

import android.app.Activity
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Rect
import android.graphics.drawable.GradientDrawable
import android.media.MediaCodec
import android.media.MediaFormat
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.os.VibrationEffect
import android.os.Vibrator
import android.util.Log
import android.view.Gravity
import android.view.MotionEvent
import android.view.Surface
import android.view.SurfaceHolder
import android.view.SurfaceView
import android.view.View
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.TextView
import org.json.JSONObject
import java.io.Closeable
import java.io.EOFException
import java.io.InputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.ArrayDeque
import kotlin.math.abs
import kotlin.math.hypot
import kotlin.math.max
import kotlin.math.roundToInt

/**
 * Full-screen native Windows secondary display viewer rendered above the WebView.
 * Streams length-framed H.264 Annex-B frames (with automatic MJPEG fallback) over the authenticated USB tunnel,
 * decodes H.264 directly onto a [SurfaceView] via hardware [MediaCodec], and forwards single/multi-touch gestures
 * back to Windows.
 */
class SecondaryDisplayView(
    private val activity: Activity,
    private val link: AgentLink,
    private val onVisibilityChanged: (Boolean) -> Unit = {},
) : FrameLayout(activity) {

    private val surfaceView = SurfaceView(activity)
    private val statusText = TextView(activity)
    private val pillHandle = TextView(activity)
    private val toolbar = LinearLayout(activity)
    private val modeBtn = TextView(activity)
    private val touchBtn = TextView(activity)
    private val brightDownBtn = TextView(activity)
    private val brightValBtn = TextView(activity)
    private val brightUpBtn = TextView(activity)
    private val exitBtn = TextView(activity)

    private val uiHandler = Handler(Looper.getMainLooper())
    private val streamGate = Any()
    private val inputGate = Any()
    private val pendingInputs = ArrayDeque<String>()

    @Volatile private var showing = false
    @Volatile private var stopped = false
    @Volatile private var surfaceReady = false
    @Volatile private var generation = 0
    @Volatile private var currentStream: Closeable? = null
    @Volatile private var currentCodec: MediaCodec? = null
    @Volatile private var workerThread: Thread? = null
    @Volatile private var currentMode = "extend"
    @Volatile private var touchEnabledByAgent = true
    @Volatile private var touchMutedLocally = false
    @Volatile private var brightnessLevel: Int? = null
    @Volatile private var systemBrightnessLevel: Int? = null
    @Volatile private var forceMjpeg = false
    @Volatile private var videoWidth = 0
    @Volatile private var videoHeight = 0
    @Volatile private var inputBusy = false

    private val inputExecutor = java.util.concurrent.Executors.newSingleThreadExecutor { r ->
        Thread(r, "sd-input").apply { isDaemon = true }
    }

    private val hideToolbarRunnable = Runnable { setToolbarExpanded(false) }

    val isShowing: Boolean get() = showing

    init {
        setBackgroundColor(Color.BLACK)
        visibility = View.GONE
        isClickable = true
        isFocusable = true

        val dp = resources.displayMetrics.density

        surfaceView.holder.addCallback(object : SurfaceHolder.Callback {
            override fun surfaceCreated(holder: SurfaceHolder) {
                surfaceReady = true
                if (showing && !stopped) startStream()
            }

            override fun surfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) {
                surfaceReady = true
            }

            override fun surfaceDestroyed(holder: SurfaceHolder) {
                surfaceReady = false
                stopStreamAsync()
            }
        })
        addView(surfaceView, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT, Gravity.CENTER))

        statusText.apply {
            setTextColor(0xFFE5E7EB.toInt())
            textSize = 15f
            gravity = Gravity.CENTER
            setPadding((24 * dp).roundToInt(), (12 * dp).roundToInt(), (24 * dp).roundToInt(), (12 * dp).roundToInt())
            background = pillBg(0xB8111827.toInt(), 12 * dp)
            text = "Connecting secondary display…"
        }
        addView(statusText, LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT, Gravity.CENTER))

        pillHandle.apply {
            text = "⊞"
            setTextColor(0xFFFFFFFF.toInt())
            textSize = 15f
            gravity = Gravity.CENTER
            alpha = 0.24f
            background = pillBg(0xCC0F172A.toInt(), 18 * dp)
            setPadding((10 * dp).roundToInt(), (5 * dp).roundToInt(), (10 * dp).roundToInt(), (5 * dp).roundToInt())
            setOnClickListener { setToolbarExpanded(true) }
        }
        addView(pillHandle, LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT, Gravity.TOP or Gravity.END).apply {
            topMargin = (8 * dp).roundToInt()
            rightMargin = (8 * dp).roundToInt()
        })

        toolbar.apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            visibility = View.GONE
            background = pillBg(0xE60F172A.toInt(), 18 * dp)
            val p = (6 * dp).roundToInt()
            setPadding(p, p, p, p)
        }

        exitBtn.apply {
            styleToolButton(this, "← PhoneBox", 0xFFEF4444.toInt(), dp)
            setOnClickListener { requestStop() }
        }
        modeBtn.apply {
            styleToolButton(this, "Extend", 0xFF334155.toInt(), dp)
            setOnClickListener {
                val next = if (currentMode == "mirror") "extend" else "mirror"
                currentMode = next
                updateToolbarLabels()
                scheduleToolbarAutoHide()
                inputExecutor.execute { link.usbPost("/api/secondary-display/start?mode=$next", "") }
            }
        }
        touchBtn.apply {
            styleToolButton(this, "Touch: ON", 0xFF334155.toInt(), dp)
            setOnClickListener {
                touchMutedLocally = !touchMutedLocally
                updateToolbarLabels()
                scheduleToolbarAutoHide()
            }
        }
        brightDownBtn.apply {
            styleToolButton(this, "☀ −", 0xFF334155.toInt(), dp)
            setOnClickListener { stepBrightness(-10) }
        }
        brightValBtn.apply {
            styleToolButton(this, "☀", 0xFF1E293B.toInt(), dp)
            setOnClickListener { cycleBrightness() }
            setOnLongClickListener {
                applyBrightness(null)
                true
            }
        }
        brightUpBtn.apply {
            styleToolButton(this, "+", 0xFF334155.toInt(), dp)
            setOnClickListener { stepBrightness(10) }
        }

        val sep = (6 * dp).roundToInt()
        val tight = (3 * dp).roundToInt()
        toolbar.addView(exitBtn)
        toolbar.addView(modeBtn, LinearLayout.LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT).apply { leftMargin = sep })
        toolbar.addView(touchBtn, LinearLayout.LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT).apply { leftMargin = sep })
        toolbar.addView(brightDownBtn, LinearLayout.LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT).apply { leftMargin = sep })
        toolbar.addView(brightValBtn, LinearLayout.LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT).apply { leftMargin = tight })
        toolbar.addView(brightUpBtn, LinearLayout.LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT).apply { leftMargin = tight })
        addView(toolbar, LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT, Gravity.TOP or Gravity.END).apply {
            topMargin = (8 * dp).roundToInt()
            rightMargin = (8 * dp).roundToInt()
        })

        surfaceView.setOnTouchListener(TouchForwarder())
    }

    private fun styleToolButton(view: TextView, label: String, bgColor: Int, dp: Float) {
        view.text = label
        view.setTextColor(Color.WHITE)
        view.textSize = 12.5f
        view.background = pillBg(bgColor, 14 * dp)
        view.setPadding((12 * dp).roundToInt(), (6 * dp).roundToInt(), (12 * dp).roundToInt(), (6 * dp).roundToInt())
    }

    private fun pillBg(color: Int, radius: Float): GradientDrawable = GradientDrawable().apply {
        setColor(color)
        cornerRadius = radius
        setStroke(1, 0x44FFFFFF)
    }

    private fun setToolbarExpanded(expanded: Boolean) {
        uiHandler.removeCallbacks(hideToolbarRunnable)
        toolbar.visibility = if (expanded) View.VISIBLE else View.GONE
        pillHandle.visibility = if (expanded) View.GONE else View.VISIBLE
        if (expanded) scheduleToolbarAutoHide()
    }

    private fun scheduleToolbarAutoHide() {
        uiHandler.removeCallbacks(hideToolbarRunnable)
        uiHandler.postDelayed(hideToolbarRunnable, 4500)
    }

    private fun updateToolbarLabels() {
        modeBtn.text = if (currentMode == "mirror") "Mirror" else "Extend"
        val touchOn = touchEnabledByAgent && !touchMutedLocally
        touchBtn.text = if (touchOn) "Touch: ON" else "Touch: OFF"
        touchBtn.alpha = if (touchEnabledByAgent) 1f else 0.45f
        val lvl = brightnessLevel
        brightValBtn.text = if (lvl != null) "$lvl%" else (systemBrightnessLevel?.let { "Auto ($it%)" } ?: "Auto")
    }

    /** Called on the UI thread when SSE reports a brightness change from PC or shortcuts. */
    fun syncBrightness(level: Int?, systemLevel: Int?) {
        if (stopped) return
        brightnessLevel = level?.coerceIn(1, 100)
        if (systemLevel != null) systemBrightnessLevel = systemLevel.coerceIn(1, 100)
        updateToolbarLabels()
    }

    private fun stepBrightness(delta: Int) {
        val base = brightnessLevel ?: systemBrightnessLevel ?: 50
        applyBrightness((base + delta).coerceIn(1, 100))
    }

    private fun cycleBrightness() {
        val cur = brightnessLevel ?: systemBrightnessLevel ?: 100
        val next = when {
            cur < 25 -> 50
            cur < 65 -> 80
            cur < 95 -> 100
            else -> 20
        }
        applyBrightness(next)
    }

    private fun applyBrightness(level: Int?) {
        brightnessLevel = level?.coerceIn(1, 100)
        updateToolbarLabels()
        scheduleToolbarAutoHide()
        val lp = activity.window.attributes
        lp.screenBrightness = if (level == null) android.view.WindowManager.LayoutParams.BRIGHTNESS_OVERRIDE_NONE
            else (level.coerceIn(1, 100) / 100f).coerceIn(0.01f, 1f)
        activity.window.attributes = lp
        val q = level?.toString() ?: "auto"
        inputExecutor.execute { link.usbPost("/api/phone/brightness?level=$q", "") }
    }

    /** Called on the UI thread whenever the SSE state payload updates secondaryDisplay state. */
    fun syncFromState(active: Boolean, mode: String, touchInput: Boolean, error: String?) {
        if (stopped) return
        currentMode = if (mode == "mirror") "mirror" else "extend"
        touchEnabledByAgent = touchInput
        updateToolbarLabels()
        if (active && !showing) {
            showing = true
            visibility = View.VISIBLE
            bringToFront()
            statusText.visibility = View.VISIBLE
            statusText.text = error?.takeIf { it.isNotBlank() } ?: "Connecting secondary display…"
            setToolbarExpanded(false)
            onVisibilityChanged(true)
            if (surfaceReady) startStream()
        } else if (!active && showing) {
            hideLocal()
        } else if (active && !error.isNullOrBlank() && statusText.visibility == View.VISIBLE) {
            statusText.text = error
        }
    }

    /** User pressed Back or tapped "← PhoneBox": immediately hides overlay and notifies the PC agent to remove VDD. */
    fun requestStop() {
        hideLocal()
        inputExecutor.execute { link.usbPost("/api/secondary-display/stop", "") }
    }

    private fun hideLocal() {
        if (!showing) return
        showing = false
        uiHandler.removeCallbacks(hideToolbarRunnable)
        stopStreamAsync()
        visibility = View.GONE
        onVisibilityChanged(false)
    }

    fun destroy() {
        stopped = true
        showing = false
        uiHandler.removeCallbacks(hideToolbarRunnable)
        stopStreamAsync()
        inputExecutor.shutdownNow()
    }

    override fun onSizeChanged(w: Int, h: Int, oldw: Int, oldh: Int) {
        super.onSizeChanged(w, h, oldw, oldh)
        if (videoWidth > 0 && videoHeight > 0) applySurfaceAspect(videoWidth, videoHeight)
    }

    private fun applySurfaceAspect(vidW: Int, vidH: Int) {
        if (vidW <= 0 || vidH <= 0 || width <= 0 || height <= 0) return
        val (fitW, fitH) = computeFittedSize(width, height, vidW, vidH)
        val lp = surfaceView.layoutParams as LayoutParams
        if (lp.width != fitW || lp.height != fitH) {
            lp.width = fitW
            lp.height = fitH
            lp.gravity = Gravity.CENTER
            surfaceView.layoutParams = lp
        }
    }

    private fun startStream() {
        val thread: Thread
        synchronized(streamGate) {
            if (!showing || stopped || !surfaceReady) return
            val gen = ++generation
            closeStreamLocked()
            thread = Thread({ streamLoop(gen) }, "sd-stream-$gen").apply { isDaemon = true }
            workerThread = thread
        }
        thread.start()
    }

    private fun stopStreamAsync() {
        val closing: Closeable?
        val thread: Thread?
        synchronized(streamGate) {
            ++generation
            closing = currentStream
            currentStream = null
            thread = workerThread
            workerThread = null
        }
        if (closing != null) {
            Thread({ runCatching { closing.close() } }, "sd-close").apply { isDaemon = true; start() }
        }
        thread?.interrupt()
    }

    private fun closeStreamLocked() {
        val closing = currentStream
        currentStream = null
        if (closing != null) {
            Thread({ runCatching { closing.close() } }, "sd-close").apply { isDaemon = true; start() }
        }
    }

    private fun streamLoop(gen: Int) {
        val alive = { showing && !stopped && surfaceReady && gen == generation }
        while (alive()) {
            var opened: AgentLink.UsbStream? = null
            try {
                val reqW = width.takeIf { it > 0 } ?: resources.displayMetrics.widthPixels
                val reqH = height.takeIf { it > 0 } ?: resources.displayMetrics.heightPixels
                val codecQuery = if (forceMjpeg) "mjpeg" else "auto"
                val path = "/api/secondary-display/stream?width=$reqW&height=$reqH&codec=$codecQuery"
                val stream = link.usbStream(path, 6000)
                if (stream == null) {
                    if (alive()) Thread.sleep(600)
                    continue
                }
                val attached = synchronized(streamGate) {
                    if (!alive()) false
                    else {
                        opened = stream
                        currentStream = stream
                        true
                    }
                }
                if (!attached) {
                    runCatching { stream.close() }
                    break
                }
                consumeStream(stream.body, alive)
            } catch (e: Exception) {
                if (alive()) {
                    Log.w("PhoneBoxSD", "stream loop error: ${e.message}")
                    post { if (alive()) { statusText.visibility = View.VISIBLE; statusText.text = "Reconnecting…" } }
                }
            } finally {
                synchronized(streamGate) { if (currentStream === opened) currentStream = null }
                runCatching { opened?.close() }
            }
            if (alive()) try { Thread.sleep(700) } catch (_: InterruptedException) { break }
        }
    }

    private fun consumeStream(input: InputStream, alive: () -> Boolean) {
        val header = readExact(input, STREAM_HEADER_BYTES) ?: return
        if (header[0] != 'P'.code.toByte() || header[1] != 'B'.code.toByte() ||
            header[2] != 'S'.code.toByte() || header[3] != 'D'.code.toByte()) {
            throw IllegalStateException("Invalid secondary display stream header")
        }
        val bb = ByteBuffer.wrap(header).order(ByteOrder.LITTLE_ENDIAN)
        val wireCodec = header[5].toInt() and 0xFF
        val vidW = bb.getShort(8).toInt() and 0xFFFF
        val vidH = bb.getShort(10).toInt() and 0xFFFF
        videoWidth = vidW
        videoHeight = vidH
        post { if (alive()) applySurfaceAspect(vidW, vidH) }

        if (wireCodec == CODEC_H264) {
            consumeH264(input, vidW, vidH, alive)
        } else {
            consumeMjpeg(input, alive)
        }
    }

    private fun consumeH264(input: InputStream, initW: Int, initH: Int, alive: () -> Boolean) {
        var codec: MediaCodec? = null
        var drainThread: Thread? = null
        val draining = java.util.concurrent.atomic.AtomicBoolean(false)
        var waitingForKey = true
        var renderedFirst = false
        var widthNow = initW
        var heightNow = initH
        val pktHeader = ByteArray(PACKET_HEADER_BYTES)

        fun releaseDecoder() {
            draining.set(false)
            drainThread?.interrupt()
            drainThread = null
            val c = codec
            codec = null
            synchronized(streamGate) { if (currentCodec === c) currentCodec = null }
            if (c != null) {
                runCatching { c.stop() }
                runCatching { c.release() }
            }
        }

        fun configureDecoder(configPayload: ByteArray): Boolean {
            releaseDecoder()
            val surface: Surface = surfaceView.holder.surface
            if (!surface.isValid) return false
            return try {
                val nalus = splitAnnexBNalus(configPayload)
                val sps = nalus.firstOrNull { (it.nalType) == 7 }?.withStartCode ?: configPayload
                val pps = nalus.firstOrNull { (it.nalType) == 8 }?.withStartCode

                val format = MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC, widthNow, heightNow).apply {
                    setByteBuffer("csd-0", ByteBuffer.wrap(sps))
                    if (pps != null) setByteBuffer("csd-1", ByteBuffer.wrap(pps))
                    setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, max(widthNow * heightNow, 512 * 1024))
                }
                val dec = MediaCodec.createDecoderByType(MediaFormat.MIMETYPE_VIDEO_AVC)
                dec.configure(format, surface, null, 0)
                dec.start()
                codec = dec
                synchronized(streamGate) { currentCodec = dec }
                waitingForKey = true
                draining.set(true)
                drainThread = Thread({
                    val info = MediaCodec.BufferInfo()
                    while (draining.get() && alive()) {
                        try {
                            val outIdx = dec.dequeueOutputBuffer(info, 20_000)
                            if (outIdx >= 0) {
                                dec.releaseOutputBuffer(outIdx, true)
                                if (!renderedFirst) {
                                    renderedFirst = true
                                    post { if (alive()) statusText.visibility = View.GONE }
                                }
                            }
                        } catch (_: IllegalStateException) {
                            break
                        } catch (_: Exception) {
                            break
                        }
                    }
                }, "sd-drain").apply { isDaemon = true; start() }
                true
            } catch (e: Exception) {
                Log.w("PhoneBoxSD", "H.264 MediaCodec init failed, falling back to MJPEG", e)
                releaseDecoder()
                forceMjpeg = true
                false
            }
        }

        try {
            while (alive()) {
                if (readExactInto(input, pktHeader) < 0) break
                val pbb = ByteBuffer.wrap(pktHeader).order(ByteOrder.LITTLE_ENDIAN)
                val type = pktHeader[0].toInt() and 0xFF
                val flags = pktHeader[1].toInt() and 0xFF
                val tsUs = pbb.getLong(4)
                val len = pbb.getInt(12)
                if (len < 0 || len > MAX_PACKET_BYTES) throw IllegalStateException("Packet too large: $len")
                val payload = if (len > 0) readExact(input, len) ?: break else EMPTY_BYTES

                when (type) {
                    PKT_PING -> continue
                    PKT_RECONFIGURE -> if (payload.size >= 8) {
                        val rbb = ByteBuffer.wrap(payload).order(ByteOrder.LITTLE_ENDIAN)
                        widthNow = rbb.getShort(0).toInt() and 0xFFFF
                        heightNow = rbb.getShort(2).toInt() and 0xFFFF
                        videoWidth = widthNow
                        videoHeight = heightNow
                        post { if (alive()) applySurfaceAspect(widthNow, heightNow) }
                        releaseDecoder()
                    }
                    PKT_CODEC_CONFIG -> {
                        if (!configureDecoder(payload)) break
                    }
                    PKT_FRAME -> {
                        val dec = codec ?: continue
                        val isKey = (flags and 1) != 0
                        if (waitingForKey) {
                            if (!isKey) continue
                            waitingForKey = false
                        }
                        val inIdx = try { dec.dequeueInputBuffer(30_000) } catch (_: Exception) { -1 }
                        if (inIdx < 0) {
                            if (isKey) waitingForKey = true
                            continue
                        }
                        @Suppress("DEPRECATION")
                        val buf = if (Build.VERSION.SDK_INT >= 21) dec.getInputBuffer(inIdx) else dec.inputBuffers[inIdx]
                        if (buf == null || buf.capacity() < payload.size) {
                            dec.queueInputBuffer(inIdx, 0, 0, tsUs, 0)
                            continue
                        }
                        buf.clear()
                        buf.put(payload)
                        val mcFlags = if (isKey) MediaCodec.BUFFER_FLAG_KEY_FRAME else 0
                        dec.queueInputBuffer(inIdx, 0, payload.size, tsUs, mcFlags)
                    }
                }
            }
        } finally {
            releaseDecoder()
        }
    }

    private fun consumeMjpeg(input: InputStream, alive: () -> Boolean) {
        val pktHeader = ByteArray(PACKET_HEADER_BYTES)
        val paint = Paint(Paint.FILTER_BITMAP_FLAG)
        var renderedFirst = false
        while (alive()) {
            if (readExactInto(input, pktHeader) < 0) break
            val pbb = ByteBuffer.wrap(pktHeader).order(ByteOrder.LITTLE_ENDIAN)
            val type = pktHeader[0].toInt() and 0xFF
            val len = pbb.getInt(12)
            if (len < 0 || len > MAX_PACKET_BYTES) throw IllegalStateException("Packet too large: $len")
            val payload = if (len > 0) readExact(input, len) ?: break else EMPTY_BYTES
            if (type != PKT_FRAME || payload.isEmpty()) continue

            val bmp: Bitmap = BitmapFactory.decodeByteArray(payload, 0, payload.size) ?: continue
            try {
                val holder = surfaceView.holder
                if (!holder.surface.isValid) continue
                val canvas: Canvas? = try { holder.lockCanvas() } catch (_: Exception) { null }
                if (canvas != null) {
                    try {
                        canvas.drawBitmap(bmp, null, Rect(0, 0, canvas.width, canvas.height), paint)
                    } finally {
                        runCatching { holder.unlockCanvasAndPost(canvas) }
                    }
                    if (!renderedFirst) {
                        renderedFirst = true
                        post { if (alive()) statusText.visibility = View.GONE }
                    }
                }
            } finally {
                bmp.recycle()
            }
        }
    }

    private inner class TouchForwarder : OnTouchListener {
        private var startX = 0f
        private var startY = 0f
        private var startTime = 0L
        private var dragging = false
        private var longPressed = false
        private var twoFinger = false
        private var lastTwoX = 0f
        private var lastTwoY = 0f
        private var lastTapX = -1000f
        private var lastTapY = -1000f
        private var lastTapAt = 0L
        private var lastMoveSentAt = 0L

        private val longPressRunnable = Runnable {
            if (!dragging && !twoFinger && showing && canForwardTouch()) {
                longPressed = true
                hapticTick()
                val (nx, ny) = normalize(startX, startY)
                enqueueInput("""{"type":"click","nx":$nx,"ny":$ny,"button":"right"}""")
            }
        }

        private fun canForwardTouch(): Boolean = touchEnabledByAgent && !touchMutedLocally

        private fun normalize(x: Float, y: Float): Pair<Double, Double> {
            val w = max(1, surfaceView.width)
            val h = max(1, surfaceView.height)
            val nx = (x / w.toDouble()).coerceIn(0.0, 1.0)
            val ny = (y / h.toDouble()).coerceIn(0.0, 1.0)
            return nx to ny
        }

        override fun onTouch(v: View, event: MotionEvent): Boolean {
            if (toolbar.visibility == View.VISIBLE) setToolbarExpanded(false)
            if (!canForwardTouch()) return true
            val dp = resources.displayMetrics.density
            val dragSlop = 10f * dp

            when (event.actionMasked) {
                MotionEvent.ACTION_DOWN -> {
                    startX = event.x
                    startY = event.y
                    startTime = SystemClock.uptimeMillis()
                    dragging = false
                    longPressed = false
                    twoFinger = false
                    uiHandler.removeCallbacks(longPressRunnable)
                    uiHandler.postDelayed(longPressRunnable, 450)
                }
                MotionEvent.ACTION_POINTER_DOWN -> {
                    uiHandler.removeCallbacks(longPressRunnable)
                    if (dragging) {
                        val (nx, ny) = normalize(event.x, event.y)
                        enqueueInput("""{"type":"up","nx":$nx,"ny":$ny,"button":"left"}""")
                        dragging = false
                    }
                    if (event.pointerCount >= 2) {
                        twoFinger = true
                        lastTwoX = (event.getX(0) + event.getX(1)) * 0.5f
                        lastTwoY = (event.getY(0) + event.getY(1)) * 0.5f
                    }
                }
                MotionEvent.ACTION_MOVE -> {
                    if (twoFinger && event.pointerCount >= 2) {
                        val cx = (event.getX(0) + event.getX(1)) * 0.5f
                        val cy = (event.getY(0) + event.getY(1)) * 0.5f
                        val dx = cx - lastTwoX
                        val dy = cy - lastTwoY
                        if (abs(dx) >= 3f || abs(dy) >= 3f) {
                            lastTwoX = cx
                            lastTwoY = cy
                            val (nx, ny) = normalize(cx, cy)
                            val wheelY = (dy * 3.0).roundToInt().coerceIn(-480, 480)
                            val wheelX = (-dx * 3.0).roundToInt().coerceIn(-480, 480)
                            enqueueInput("""{"type":"scroll","nx":$nx,"ny":$ny,"dx":$wheelX,"dy":$wheelY}""")
                        }
                    } else if (!twoFinger && !longPressed) {
                        if (!dragging && hypot((event.x - startX).toDouble(), (event.y - startY).toDouble()) >= dragSlop) {
                            uiHandler.removeCallbacks(longPressRunnable)
                            dragging = true
                            val (sx, sy) = normalize(startX, startY)
                            enqueueInput("""{"type":"down","nx":$sx,"ny":$sy,"button":"left"}""")
                        }
                        if (dragging) {
                            val now = SystemClock.uptimeMillis()
                            if (now - lastMoveSentAt >= 16) {
                                lastMoveSentAt = now
                                val (nx, ny) = normalize(event.x, event.y)
                                enqueueInput("""{"type":"move","nx":$nx,"ny":$ny}""")
                            }
                        }
                    }
                }
                MotionEvent.ACTION_UP -> {
                    uiHandler.removeCallbacks(longPressRunnable)
                    if (dragging) {
                        val (nx, ny) = normalize(event.x, event.y)
                        enqueueInput("""{"type":"up","nx":$nx,"ny":$ny,"button":"left"}""")
                        dragging = false
                    } else if (!twoFinger && !longPressed) {
                        val now = SystemClock.uptimeMillis()
                        val (nx, ny) = normalize(event.x, event.y)
                        val isDouble = now - lastTapAt <= 320 &&
                            hypot((event.x - lastTapX).toDouble(), (event.y - lastTapY).toDouble()) <= 28f * dp
                        if (isDouble) {
                            lastTapAt = 0L
                            enqueueInput("""{"type":"dblclick","nx":$nx,"ny":$ny}""")
                        } else {
                            lastTapAt = now
                            lastTapX = event.x
                            lastTapY = event.y
                            enqueueInput("""{"type":"click","nx":$nx,"ny":$ny,"button":"left"}""")
                        }
                    }
                    twoFinger = false
                    longPressed = false
                }
                MotionEvent.ACTION_CANCEL -> {
                    uiHandler.removeCallbacks(longPressRunnable)
                    if (dragging) {
                        val (nx, ny) = normalize(event.x, event.y)
                        enqueueInput("""{"type":"up","nx":$nx,"ny":$ny,"button":"left"}""")
                        dragging = false
                    }
                    twoFinger = false
                    longPressed = false
                }
            }
            return true
        }
    }

    private fun enqueueInput(json: String) {
        synchronized(inputGate) {
            if (pendingInputs.size >= 8 && json.contains("\"type\":\"move\"")) {
                pendingInputs.pollLast()
            }
            pendingInputs.addLast(json)
            if (inputBusy) return
            inputBusy = true
        }
        drainInputs()
    }

    private fun drainInputs() {
        inputExecutor.execute {
            while (true) {
                val next = synchronized(inputGate) {
                    val item = pendingInputs.pollFirst()
                    if (item == null) {
                        inputBusy = false
                        null
                    } else item
                } ?: break
                link.usbPost("/api/secondary-display/input", next)
            }
        }
    }

    @Suppress("DEPRECATION")
    private fun hapticTick() {
        runCatching {
            val v = activity.getSystemService(Activity.VIBRATOR_SERVICE) as? Vibrator ?: return
            if (Build.VERSION.SDK_INT >= 26) v.vibrate(VibrationEffect.createOneShot(20, VibrationEffect.DEFAULT_AMPLITUDE))
            else v.vibrate(20)
        }
    }

    internal data class Nalu(val nalType: Int, val withStartCode: ByteArray)

    companion object {
        private const val STREAM_HEADER_BYTES = 16
        private const val PACKET_HEADER_BYTES = 16
        private const val MAX_PACKET_BYTES = 4 * 1024 * 1024
        private const val CODEC_H264 = 1
        private const val PKT_FRAME = 1
        private const val PKT_CODEC_CONFIG = 2
        private const val PKT_PING = 3
        private const val PKT_RECONFIGURE = 4
        private val EMPTY_BYTES = ByteArray(0)

        internal fun computeFittedSize(containerW: Int, containerH: Int, videoW: Int, videoH: Int): Pair<Int, Int> {
            if (containerW <= 0 || containerH <= 0 || videoW <= 0 || videoH <= 0) return containerW to containerH
            val scale = minOf(containerW.toDouble() / videoW, containerH.toDouble() / videoH)
            val w = (videoW * scale).roundToInt().coerceIn(1, containerW)
            val h = (videoH * scale).roundToInt().coerceIn(1, containerH)
            return w to h
        }

        internal fun splitAnnexBNalus(data: ByteArray): List<Nalu> {
            val starts = mutableListOf<Int>()
            var i = 0
            while (i + 3 < data.size) {
                if (data[i] == 0.toByte() && data[i + 1] == 0.toByte()) {
                    if (data[i + 2] == 1.toByte()) {
                        starts.add(i)
                        i += 3
                        continue
                    } else if (data[i + 2] == 0.toByte() && data[i + 3] == 1.toByte()) {
                        starts.add(i)
                        i += 4
                        continue
                    }
                }
                i++
            }
            if (starts.isEmpty()) return emptyList()
            val out = ArrayList<Nalu>(starts.size)
            for (idx in starts.indices) {
                val start = starts[idx]
                val end = if (idx + 1 < starts.size) starts[idx + 1] else data.size
                val scLen = if (start + 3 < data.size && data[start + 2] == 0.toByte()) 4 else 3
                if (start + scLen >= end) continue
                val nalType = data[start + scLen].toInt() and 0x1F
                out.add(Nalu(nalType, data.copyOfRange(start, end)))
            }
            return out
        }

        private fun readExact(input: InputStream, count: Int): ByteArray? {
            val buf = ByteArray(count)
            return if (readExactInto(input, buf) < 0) null else buf
        }

        private fun readExactInto(input: InputStream, buf: ByteArray): Int {
            var offset = 0
            while (offset < buf.size) {
                val n = input.read(buf, offset, buf.size - offset)
                if (n < 0) {
                    if (offset == 0) return -1
                    throw EOFException("Unexpected EOF inside frame")
                }
                offset += n
            }
            return offset
        }
    }
}
