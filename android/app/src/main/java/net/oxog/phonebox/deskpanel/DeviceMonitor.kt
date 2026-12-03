package net.oxog.phonebox.deskpanel

import android.app.Activity
import android.app.ActivityManager
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.hardware.Sensor
import android.hardware.SensorEvent
import android.hardware.SensorEventListener
import android.hardware.SensorManager
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.net.TrafficStats
import android.os.BatteryManager
import android.os.Build
import android.os.Environment
import android.os.PowerManager
import android.os.StatFs
import android.os.SystemClock
import android.util.DisplayMetrics
import android.view.WindowManager
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.net.Inet4Address
import java.net.NetworkInterface
import java.util.concurrent.ConcurrentHashMap
import kotlin.math.abs
import kotlin.math.hypot
import kotlin.math.round

/**
 * DevCheck-style native Android hardware and system telemetry collector for the PhoneBox panel.
 * Reads only unprivileged Android APIs and readable /proc or /sys nodes; requires no root and no extra permissions.
 */
internal class DeviceMonitor(private val context: Context) {
    private val appContext = context.applicationContext
    private val sensorManager = appContext.getSystemService(Context.SENSOR_SERVICE) as SensorManager?
    private val activityManager = appContext.getSystemService(Context.ACTIVITY_SERVICE) as ActivityManager?
    private val batteryManager = appContext.getSystemService(Context.BATTERY_SERVICE) as BatteryManager?
    private val powerManager = appContext.getSystemService(Context.POWER_SERVICE) as PowerManager?
    private val connectivityManager = appContext.getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager?

    private val stateLock = Any()
    private var prevCpuTicks: Map<String, CpuTicks>? = null
    private var prevRxBytes: Long = -1L
    private var prevTxBytes: Long = -1L
    private var prevNetAtMs: Long = 0L

    private val sensorLock = Any()
    private var watchingSensors = false
    private val liveSensors = ConcurrentHashMap<String, FloatArray>()
    private val sensorListener = object : SensorEventListener {
        override fun onSensorChanged(event: SensorEvent) {
            val key = sensorKey(event.sensor)
            liveSensors[key] = event.values.copyOf()
        }

        override fun onAccuracyChanged(sensor: Sensor?, accuracy: Int) {}
    }

    private val staticCpuInfo by lazy { parseCpuInfo(readFileOrNull("/proc/cpuinfo") ?: "") }
    private val kernelVersion by lazy { parseKernelVersion(readFileOrNull("/proc/version"), System.getProperty("os.version")) }
    private val glEsVersion by lazy { activityManager?.deviceConfigurationInfo?.glEsVersion ?: "" }
    private val coreCount by lazy { Runtime.getRuntime().availableProcessors().coerceAtLeast(1) }

    fun snapshotJson(activity: Activity? = null): String {
        val now = System.currentTimeMillis()
        val uptimeMs = SystemClock.elapsedRealtime()
        val awakeMs = SystemClock.uptimeMillis()
        val deepSleepMs = (uptimeMs - awakeMs).coerceAtLeast(0L)

        val root = JSONObject()
        root.put("ts", now)
        root.put("device", buildDeviceJson(uptimeMs, awakeMs, deepSleepMs))
        root.put("cpu", buildCpuJson())
        root.put("memory", buildMemoryJson())
        root.put("storage", buildStorageJson())
        val battery = buildBatteryJson()
        root.put("battery", battery)
        root.put("thermal", buildThermalJson(battery))
        root.put("display", buildDisplayJson(activity))
        root.put("network", buildNetworkJson(now))
        root.put("sensors", buildSensorsJson())
        return root.toString()
    }

    fun setSensorsWatch(enabled: Boolean) {
        val sm = sensorManager ?: return
        synchronized(sensorLock) {
            if (enabled == watchingSensors) return
            watchingSensors = enabled
            if (!enabled) {
                runCatching { sm.unregisterListener(sensorListener) }
                liveSensors.clear()
                return
            }
            liveSensors.clear()
            val types = intArrayOf(
                Sensor.TYPE_ACCELEROMETER,
                Sensor.TYPE_GYROSCOPE,
                Sensor.TYPE_MAGNETIC_FIELD,
                Sensor.TYPE_LIGHT,
                Sensor.TYPE_PROXIMITY,
                Sensor.TYPE_GRAVITY,
                Sensor.TYPE_LINEAR_ACCELERATION,
                Sensor.TYPE_PRESSURE,
                Sensor.TYPE_AMBIENT_TEMPERATURE,
                Sensor.TYPE_RELATIVE_HUMIDITY,
                Sensor.TYPE_ROTATION_VECTOR,
                Sensor.TYPE_STEP_COUNTER,
            )
            for (type in types) {
                sm.getDefaultSensor(type)?.let { s ->
                    runCatching { sm.registerListener(sensorListener, s, SensorManager.SENSOR_DELAY_UI) }
                }
            }
        }
    }

    fun stop() = setSensorsWatch(false)

    private fun buildDeviceJson(uptimeMs: Long, awakeMs: Long, deepSleepMs: Long): JSONObject {
        val abis = JSONArray()
        for (abi in Build.SUPPORTED_ABIS) abis.put(abi)
        val soc = if (Build.VERSION.SDK_INT >= 31 && !Build.SOC_MODEL.isNullOrBlank() && Build.SOC_MODEL != Build.UNKNOWN) {
            listOfNotNull(
                Build.SOC_MANUFACTURER.takeIf { !it.isNullOrBlank() && it != Build.UNKNOWN },
                Build.SOC_MODEL
            ).joinToString(" ")
        } else {
            staticCpuInfo.hardware.ifEmpty { staticCpuInfo.modelName.ifEmpty { Build.HARDWARE } }
        }
        val securityPatch = if (Build.VERSION.SDK_INT >= 23) Build.VERSION.SECURITY_PATCH else ""
        return JSONObject()
            .put("model", Build.MODEL ?: "")
            .put("manufacturer", Build.MANUFACTURER ?: "")
            .put("brand", Build.BRAND ?: "")
            .put("product", Build.PRODUCT ?: "")
            .put("device", Build.DEVICE ?: "")
            .put("board", Build.BOARD ?: "")
            .put("hardware", Build.HARDWARE ?: "")
            .put("soc", soc)
            .put("androidVersion", Build.VERSION.RELEASE ?: "")
            .put("sdk", Build.VERSION.SDK_INT)
            .put("securityPatch", securityPatch)
            .put("buildId", Build.DISPLAY ?: Build.ID ?: "")
            .put("kernel", kernelVersion)
            .put("abi", Build.SUPPORTED_ABIS.firstOrNull() ?: "")
            .put("abis", abis)
            .put("glEsVersion", glEsVersion)
            .put("uptimeMs", uptimeMs)
            .put("awakeMs", awakeMs)
            .put("deepSleepMs", deepSleepMs)
    }

    private fun buildCpuJson(): JSONObject {
        val currentTicks = readFileOrNull("/proc/stat")?.let { parseProcStat(it) }
        val usage = synchronized(stateLock) {
            val prev = prevCpuTicks
            if (currentTicks != null && currentTicks.isNotEmpty()) prevCpuTicks = currentTicks
            if (prev != null && currentTicks != null) computeCpuUsage(prev, currentTicks, coreCount) else null
        }

        val freqs = JSONArray()
        val coreUsageArr = JSONArray()
        var onlineCores = 0
        var minFreqMhz: Int? = null
        var maxFreqMhz: Int? = null
        var governor = ""
        for (i in 0 until coreCount) {
            val online = readIntOrNull("/sys/devices/system/cpu/cpu$i/online")
            val isOnline = online == null || online != 0
            if (isOnline) onlineCores++
            val curKhz = if (isOnline) readIntOrNull("/sys/devices/system/cpu/cpu$i/cpufreq/scaling_cur_freq")
                ?: readIntOrNull("/sys/devices/system/cpu/cpu$i/cpufreq/cpuinfo_cur_freq") else null
            freqs.put(if (curKhz != null && curKhz > 0) curKhz / 1000 else JSONObject.NULL)
            val corePct = usage?.perCore?.getOrNull(i)
            coreUsageArr.put(if (corePct != null) round1(corePct) else JSONObject.NULL)
            val cMin = readIntOrNull("/sys/devices/system/cpu/cpu$i/cpufreq/cpuinfo_min_freq")
                ?: readIntOrNull("/sys/devices/system/cpu/cpu$i/cpufreq/scaling_min_freq")
            val cMax = readIntOrNull("/sys/devices/system/cpu/cpu$i/cpufreq/cpuinfo_max_freq")
                ?: readIntOrNull("/sys/devices/system/cpu/cpu$i/cpufreq/scaling_max_freq")
            if (cMin != null && cMin > 0) minFreqMhz = minOf(minFreqMhz ?: Int.MAX_VALUE, cMin / 1000)
            if (cMax != null && cMax > 0) maxFreqMhz = maxOf(maxFreqMhz ?: 0, cMax / 1000)
            if (governor.isEmpty()) governor = readFileOrNull("/sys/devices/system/cpu/cpu$i/cpufreq/scaling_governor")?.trim().orEmpty()
        }
        val loadAvg = readFileOrNull("/proc/loadavg")?.trim()?.split(Regex("\\s+"))
            ?.take(3)?.takeIf { it.size == 3 }?.joinToString("  ")

        return JSONObject()
            .put("cores", coreCount)
            .put("onlineCores", onlineCores)
            .put("usagePct", if (usage?.total != null) round1(usage.total) else JSONObject.NULL)
            .put("coreUsage", coreUsageArr)
            .put("freqsMhz", freqs)
            .put("minFreqMhz", minFreqMhz ?: JSONObject.NULL)
            .put("maxFreqMhz", maxFreqMhz ?: JSONObject.NULL)
            .put("governor", governor)
            .put("loadAvg", loadAvg ?: JSONObject.NULL)
            .put("modelName", staticCpuInfo.modelName)
            .put("cacheKb", staticCpuInfo.cacheKb ?: JSONObject.NULL)
            .put("arch", System.getProperty("os.arch") ?: "")
    }

    private fun buildMemoryJson(): JSONObject {
        val mi = ActivityManager.MemoryInfo()
        activityManager?.getMemoryInfo(mi)
        val totalMb = (mi.totalMem / (1024.0 * 1024.0))
        val availMb = (mi.availMem / (1024.0 * 1024.0))
        val usedMb = (totalMb - availMb).coerceAtLeast(0.0)
        val usedPct = if (totalMb > 0) (usedMb / totalMb * 100.0).coerceIn(0.0, 100.0) else 0.0
        val extras = readFileOrNull("/proc/meminfo")?.let { parseProcMeminfo(it) }
        return JSONObject()
            .put("totalMb", round(totalMb).toInt())
            .put("availMb", round(availMb).toInt())
            .put("usedMb", round(usedMb).toInt())
            .put("usedPct", round1(usedPct))
            .put("lowMemory", mi.lowMemory)
            .put("buffersMb", extras?.buffersKb?.let { it / 1024 } ?: JSONObject.NULL)
            .put("cachedMb", extras?.cachedKb?.let { it / 1024 } ?: JSONObject.NULL)
            .put("swapTotalMb", extras?.swapTotalKb?.let { it / 1024 } ?: JSONObject.NULL)
            .put("swapUsedMb", if (extras?.swapTotalKb != null && extras.swapFreeKb != null)
                ((extras.swapTotalKb - extras.swapFreeKb).coerceAtLeast(0L) / 1024) else JSONObject.NULL)
    }

    private fun buildStorageJson(): JSONObject {
        return try {
            val stat = StatFs(Environment.getDataDirectory().path)
            val total = stat.totalBytes.toDouble()
            val free = stat.availableBytes.toDouble()
            val used = (total - free).coerceAtLeast(0.0)
            val gb = 1024.0 * 1024.0 * 1024.0
            val usedPct = if (total > 0) (used / total * 100.0).coerceIn(0.0, 100.0) else 0.0
            JSONObject()
                .put("totalGb", round2(total / gb))
                .put("freeGb", round2(free / gb))
                .put("usedGb", round2(used / gb))
                .put("usedPct", round1(usedPct))
        } catch (_: Exception) {
            JSONObject()
        }
    }

    private fun buildBatteryJson(): JSONObject {
        val intent = runCatching { appContext.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED)) }.getOrNull()
        val levelRaw = intent?.getIntExtra(BatteryManager.EXTRA_LEVEL, -1) ?: -1
        val scale = (intent?.getIntExtra(BatteryManager.EXTRA_SCALE, 100) ?: 100).coerceAtLeast(1)
        val level = if (levelRaw >= 0) levelRaw * 100 / scale else -1
        val statusCode = intent?.getIntExtra(BatteryManager.EXTRA_STATUS, BatteryManager.BATTERY_STATUS_UNKNOWN)
            ?: BatteryManager.BATTERY_STATUS_UNKNOWN
        val status = when (statusCode) {
            BatteryManager.BATTERY_STATUS_CHARGING -> "charging"
            BatteryManager.BATTERY_STATUS_DISCHARGING -> "discharging"
            BatteryManager.BATTERY_STATUS_FULL -> "full"
            BatteryManager.BATTERY_STATUS_NOT_CHARGING -> "not-charging"
            else -> "unknown"
        }
        val healthCode = intent?.getIntExtra(BatteryManager.EXTRA_HEALTH, BatteryManager.BATTERY_HEALTH_UNKNOWN)
            ?: BatteryManager.BATTERY_HEALTH_UNKNOWN
        val health = when (healthCode) {
            BatteryManager.BATTERY_HEALTH_GOOD -> "good"
            BatteryManager.BATTERY_HEALTH_OVERHEAT -> "overheat"
            BatteryManager.BATTERY_HEALTH_DEAD -> "dead"
            BatteryManager.BATTERY_HEALTH_OVER_VOLTAGE -> "over-voltage"
            BatteryManager.BATTERY_HEALTH_COLD -> "cold"
            else -> "unknown"
        }
        val plugged = intent?.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0) ?: 0
        val source = when (plugged) {
            BatteryManager.BATTERY_PLUGGED_USB -> "usb"
            BatteryManager.BATTERY_PLUGGED_AC -> "ac"
            BatteryManager.BATTERY_PLUGGED_WIRELESS -> "wireless"
            else -> "battery"
        }
        val tempRaw = intent?.getIntExtra(BatteryManager.EXTRA_TEMPERATURE, Int.MIN_VALUE) ?: Int.MIN_VALUE
        val tempC = if (tempRaw != Int.MIN_VALUE && tempRaw != 0) round1(tempRaw / 10.0) else null
        val voltageMv = intent?.getIntExtra(BatteryManager.EXTRA_VOLTAGE, -1)?.takeIf { it > 0 }
        val tech = intent?.getStringExtra(BatteryManager.EXTRA_TECHNOLOGY).orEmpty()

        val rawCurrent = runCatching { batteryManager?.getIntProperty(BatteryManager.BATTERY_PROPERTY_CURRENT_NOW) }.getOrNull()
        val currentMa = if (rawCurrent != null) formatCurrentMa(rawCurrent) else null
        val powerW = if (currentMa != null && voltageMv != null) round2(abs(currentMa) * voltageMv / 1_000_000.0) else null
        val rawCharge = runCatching { batteryManager?.getIntProperty(BatteryManager.BATTERY_PROPERTY_CHARGE_COUNTER) }.getOrNull()
        val chargeMah = if (rawCharge != null && rawCharge > 0 && rawCharge != Int.MIN_VALUE) rawCharge / 1000 else null

        return JSONObject()
            .put("level", level)
            .put("status", status)
            .put("health", health)
            .put("plugged", plugged != 0)
            .put("source", source)
            .put("tempC", tempC ?: JSONObject.NULL)
            .put("voltageMv", voltageMv ?: JSONObject.NULL)
            .put("technology", tech)
            .put("currentMa", currentMa ?: JSONObject.NULL)
            .put("powerW", powerW ?: JSONObject.NULL)
            .put("chargeMah", chargeMah ?: JSONObject.NULL)
    }

    private fun buildThermalJson(battery: JSONObject): JSONObject {
        val zones = JSONArray()
        if (!battery.isNull("tempC")) {
            zones.put(JSONObject().put("name", "Battery").put("tempC", battery.getDouble("tempC")))
        }
        val thermalDir = File("/sys/class/thermal")
        val entries = runCatching { thermalDir.listFiles()?.filter { it.name.startsWith("thermal_zone") }?.sortedBy { it.name } }.getOrNull()
        if (entries != null) {
            for (dir in entries) {
                val raw = readLongOrNull(File(dir, "temp").path) ?: continue
                val c = normalizeThermalTemp(raw) ?: continue
                val label = readFileOrNull(File(dir, "type").path)?.trim().takeUnless { it.isNullOrEmpty() } ?: dir.name
                zones.put(JSONObject().put("name", label).put("tempC", round1(c)))
                if (zones.length() >= 16) break
            }
        }
        val status = if (Build.VERSION.SDK_INT >= 29) {
            runCatching {
                when (powerManager?.currentThermalStatus) {
                    PowerManager.THERMAL_STATUS_NONE -> "none"
                    PowerManager.THERMAL_STATUS_LIGHT -> "light"
                    PowerManager.THERMAL_STATUS_MODERATE -> "moderate"
                    PowerManager.THERMAL_STATUS_SEVERE -> "severe"
                    PowerManager.THERMAL_STATUS_CRITICAL -> "critical"
                    PowerManager.THERMAL_STATUS_EMERGENCY, PowerManager.THERMAL_STATUS_SHUTDOWN -> "emergency"
                    else -> null
                }
            }.getOrNull()
        } else null
        return JSONObject()
            .put("status", status ?: JSONObject.NULL)
            .put("zones", zones)
    }

    @Suppress("DEPRECATION")
    private fun buildDisplayJson(activity: Activity?): JSONObject {
        val dm = DisplayMetrics()
        val wm = (activity ?: appContext).getSystemService(Context.WINDOW_SERVICE) as WindowManager?
        var refreshHz = 60f
        if (Build.VERSION.SDK_INT >= 30) {
            val metrics = wm?.currentWindowMetrics
            val bounds = metrics?.bounds
            val resDm = (activity ?: appContext).resources.displayMetrics
            dm.setTo(resDm)
            if (bounds != null) {
                dm.widthPixels = bounds.width()
                dm.heightPixels = bounds.height()
            }
            refreshHz = activity?.display?.refreshRate ?: 60f
        } else {
            val display = wm?.defaultDisplay
            if (display != null) {
                display.getRealMetrics(dm)
                refreshHz = display.refreshRate
            } else {
                dm.setTo((activity ?: appContext).resources.displayMetrics)
            }
        }
        val density = dm.density.coerceAtLeast(0.5f)
        val xdpi = if (dm.xdpi > 20f) dm.xdpi else dm.densityDpi.toFloat().coerceAtLeast(120f)
        val ydpi = if (dm.ydpi > 20f) dm.ydpi else dm.densityDpi.toFloat().coerceAtLeast(120f)
        val inches = hypot(dm.widthPixels / xdpi.toDouble(), dm.heightPixels / ydpi.toDouble())
        return JSONObject()
            .put("widthPx", dm.widthPixels)
            .put("heightPx", dm.heightPixels)
            .put("widthDp", round(dm.widthPixels / density).toInt())
            .put("heightDp", round(dm.heightPixels / density).toInt())
            .put("density", round2(density.toDouble()))
            .put("densityDpi", dm.densityDpi)
            .put("refreshHz", round1(refreshHz.toDouble()))
            .put("sizeInches", round1(inches))
    }

    @Suppress("DEPRECATION")
    private fun buildNetworkJson(nowMs: Long): JSONObject {
        var connected = false
        var type = "none"
        val cm = connectivityManager
        if (cm != null) {
            runCatching {
                if (Build.VERSION.SDK_INT >= 23) {
                    val net = cm.activeNetwork
                    val caps = if (net != null) cm.getNetworkCapabilities(net) else null
                    if (caps != null) {
                        connected = caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET) ||
                            caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) ||
                            caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET) ||
                            caps.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR)
                        type = when {
                            caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) -> "wifi"
                            caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET) -> "ethernet"
                            caps.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR) -> "cellular"
                            caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN) -> "vpn"
                            else -> "other"
                        }
                    }
                } else {
                    val info = cm.activeNetworkInfo
                    if (info != null && info.isConnected) {
                        connected = true
                        type = when (info.type) {
                            ConnectivityManager.TYPE_WIFI -> "wifi"
                            ConnectivityManager.TYPE_ETHERNET -> "ethernet"
                            ConnectivityManager.TYPE_MOBILE -> "cellular"
                            ConnectivityManager.TYPE_VPN -> "vpn"
                            else -> "other"
                        }
                    }
                }
            }
        }

        val ip = findLocalIpv4()
        val rx = TrafficStats.getTotalRxBytes()
        val tx = TrafficStats.getTotalTxBytes()
        var rxKbps = 0.0
        var txKbps = 0.0
        synchronized(stateLock) {
            if (rx >= 0 && tx >= 0 && prevRxBytes >= 0 && prevTxBytes >= 0 && nowMs > prevNetAtMs) {
                val sec = (nowMs - prevNetAtMs) / 1000.0
                if (sec > 0.05) {
                    rxKbps = ((rx - prevRxBytes).coerceAtLeast(0L) / 1024.0) / sec
                    txKbps = ((tx - prevTxBytes).coerceAtLeast(0L) / 1024.0) / sec
                }
            }
            if (rx >= 0 && tx >= 0) {
                prevRxBytes = rx
                prevTxBytes = tx
                prevNetAtMs = nowMs
            }
        }

        return JSONObject()
            .put("connected", connected)
            .put("type", type)
            .put("ip", ip ?: JSONObject.NULL)
            .put("rxKbps", round1(rxKbps))
            .put("txKbps", round1(txKbps))
            .put("totalRxMb", if (rx >= 0) round1(rx / (1024.0 * 1024.0)) else JSONObject.NULL)
            .put("totalTxMb", if (tx >= 0) round1(tx / (1024.0 * 1024.0)) else JSONObject.NULL)
    }

    private fun buildSensorsJson(): JSONArray {
        val arr = JSONArray()
        val list = runCatching { sensorManager?.getSensorList(Sensor.TYPE_ALL) }.getOrNull() ?: return arr
        for (s in list) {
            val obj = JSONObject()
                .put("name", s.name ?: "")
                .put("vendor", s.vendor ?: "")
                .put("type", s.type)
                .put("typeName", sensorTypeName(s.type))
                .put("powerMa", round2(s.power.toDouble()))
                .put("maxRange", round2(s.maximumRange.toDouble()))
            val live = liveSensors[sensorKey(s)]
            if (live != null && live.isNotEmpty()) {
                val vals = JSONArray()
                for (v in live.take(4)) vals.put(if (v.isFinite()) round2(v.toDouble()) else 0.0)
                obj.put("values", vals)
            }
            arr.put(obj)
        }
        return arr
    }

    private fun findLocalIpv4(): String? = runCatching {
        val ifaces = NetworkInterface.getNetworkInterfaces() ?: return null
        while (ifaces.hasMoreElements()) {
            val iface = ifaces.nextElement()
            if (!iface.isUp || iface.isLoopback) continue
            val addrs = iface.inetAddresses
            while (addrs.hasMoreElements()) {
                val addr = addrs.nextElement()
                if (addr is Inet4Address && !addr.isLoopbackAddress) return addr.hostAddress
            }
        }
        null
    }.getOrNull()

    private fun sensorKey(s: Sensor): String = "${s.type}:${s.name}"

    private fun readFileOrNull(path: String): String? = try {
        File(path).readText(Charsets.UTF_8)
    } catch (_: Exception) {
        null
    }

    private fun readIntOrNull(path: String): Int? = readFileOrNull(path)?.trim()?.toIntOrNull()
    private fun readLongOrNull(path: String): Long? = readFileOrNull(path)?.trim()?.toLongOrNull()

    internal data class CpuTicks(val active: Long, val total: Long)
    internal data class CpuUsage(val total: Double?, val perCore: List<Double?>)
    internal data class MemInfoExtras(val buffersKb: Long?, val cachedKb: Long?, val swapTotalKb: Long?, val swapFreeKb: Long?)
    internal data class CpuInfoMeta(val modelName: String, val hardware: String, val cacheKb: Int?)

    companion object {
        private fun round1(v: Double): Double = round(v * 10.0) / 10.0
        private fun round2(v: Double): Double = round(v * 100.0) / 100.0

        internal fun parseProcStat(text: String): Map<String, CpuTicks> {
            val out = LinkedHashMap<String, CpuTicks>()
            for (line in text.lineSequence()) {
                if (!line.startsWith("cpu")) continue
                val parts = line.trim().split(Regex("\\s+"))
                if (parts.size < 5) continue
                val name = parts[0]
                if (name != "cpu" && !name.drop(3).all { it.isDigit() }) continue
                val nums = parts.drop(1).mapNotNull { it.toLongOrNull() }
                if (nums.size < 4) continue
                val idle = nums[3] + (nums.getOrNull(4) ?: 0L)
                val total = nums.sum()
                val active = (total - idle).coerceAtLeast(0L)
                out[name] = CpuTicks(active, total)
            }
            return out
        }

        internal fun computeCpuUsage(prev: Map<String, CpuTicks>, cur: Map<String, CpuTicks>, cores: Int): CpuUsage {
            fun pct(key: String): Double? {
                val p = prev[key] ?: return null
                val c = cur[key] ?: return null
                val dt = c.total - p.total
                if (dt <= 0L) return null
                val da = (c.active - p.active).coerceIn(0L, dt)
                return da.toDouble() / dt.toDouble() * 100.0
            }
            val total = pct("cpu")
            val perCore = (0 until cores.coerceAtLeast(1)).map { pct("cpu$it") }
            return CpuUsage(total, perCore)
        }

        internal fun parseProcMeminfo(text: String): MemInfoExtras {
            var buffers: Long? = null
            var cached: Long? = null
            var swapTotal: Long? = null
            var swapFree: Long? = null
            for (line in text.lineSequence()) {
                val colon = line.indexOf(':')
                if (colon <= 0) continue
                val key = line.substring(0, colon).trim()
                val value = line.substring(colon + 1).trim().split(Regex("\\s+")).firstOrNull()?.toLongOrNull() ?: continue
                when (key) {
                    "Buffers" -> buffers = value
                    "Cached" -> cached = value
                    "SwapTotal" -> swapTotal = value
                    "SwapFree" -> swapFree = value
                }
            }
            return MemInfoExtras(buffers, cached, swapTotal, swapFree)
        }

        internal fun parseCpuInfo(text: String): CpuInfoMeta {
            var model = ""
            var hardware = ""
            var cacheKb: Int? = null
            for (line in text.lineSequence()) {
                val colon = line.indexOf(':')
                if (colon <= 0) continue
                val key = line.substring(0, colon).trim().lowercase()
                val value = line.substring(colon + 1).trim()
                if (value.isEmpty()) continue
                when (key) {
                    "model name", "processor" -> if (model.isEmpty() && !value.all { it.isDigit() }) model = value.replace(Regex("\\s+"), " ")
                    "hardware" -> if (hardware.isEmpty()) hardware = value.replace(Regex("\\s+"), " ")
                    "cache size" -> if (cacheKb == null) {
                        val parts = value.split(Regex("\\s+"))
                        val n = parts.firstOrNull()?.toIntOrNull()
                        if (n != null && n > 0) cacheKb = if (parts.getOrNull(1)?.equals("MB", true) == true) n * 1024 else n
                    }
                }
            }
            return CpuInfoMeta(model, hardware, cacheKb)
        }

        internal fun normalizeThermalTemp(raw: Long): Double? {
            if (raw == 0L) return null
            val c = when {
                abs(raw) >= 1000L -> raw / 1000.0
                abs(raw) >= 200L -> raw / 10.0
                else -> raw.toDouble()
            }
            return if (c in -20.0..140.0) c else null
        }

        internal fun parseKernelVersion(procVersion: String?, fallback: String?): String {
            if (!procVersion.isNullOrBlank()) {
                val match = Regex("Linux version (\\S+)").find(procVersion)
                if (match != null) return match.groupValues[1]
            }
            return fallback?.trim().orEmpty()
        }

        internal fun formatCurrentMa(rawMicroAmps: Int): Double? {
            if (rawMicroAmps == 0 || rawMicroAmps == Int.MIN_VALUE || rawMicroAmps == Int.MAX_VALUE) return null
            // Standard Android BatteryManager reports microamperes; some older OEM HALs report milliamperes directly.
            val ma = if (abs(rawMicroAmps) >= 10_000) rawMicroAmps / 1000.0 else rawMicroAmps.toDouble()
            return if (abs(ma) in 1.0..20_000.0) round1(ma) else null
        }

        internal fun sensorTypeName(type: Int): String = when (type) {
            Sensor.TYPE_ACCELEROMETER -> "Accelerometer"
            Sensor.TYPE_MAGNETIC_FIELD -> "Magnetometer"
            Sensor.TYPE_GYROSCOPE -> "Gyroscope"
            Sensor.TYPE_LIGHT -> "Light"
            Sensor.TYPE_PRESSURE -> "Barometer"
            Sensor.TYPE_PROXIMITY -> "Proximity"
            Sensor.TYPE_GRAVITY -> "Gravity"
            Sensor.TYPE_LINEAR_ACCELERATION -> "Linear acceleration"
            Sensor.TYPE_ROTATION_VECTOR -> "Rotation vector"
            Sensor.TYPE_RELATIVE_HUMIDITY -> "Humidity"
            Sensor.TYPE_AMBIENT_TEMPERATURE -> "Ambient temperature"
            Sensor.TYPE_GAME_ROTATION_VECTOR -> "Game rotation"
            Sensor.TYPE_STEP_DETECTOR -> "Step detector"
            Sensor.TYPE_STEP_COUNTER -> "Step counter"
            Sensor.TYPE_SIGNIFICANT_MOTION -> "Significant motion"
            Sensor.TYPE_GEOMAGNETIC_ROTATION_VECTOR -> "Geomagnetic rotation"
            else -> if (type >= Sensor.TYPE_DEVICE_PRIVATE_BASE) "Vendor sensor" else "Sensor #$type"
        }
    }
}
