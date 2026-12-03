package net.oxog.phonebox.deskpanel

import android.hardware.Sensor
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

/** Pure parser and normalization tests for [DeviceMonitor]. */
class DeviceMonitorTest {
    @Test
    fun parsesProcStatAndComputesTotalAndPerCoreUsage() {
        val sample1 = """
            cpu  1000 0 500 8500 0 0 0 0 0 0
            cpu0 250 0 150 2100 0 0 0 0 0 0
            cpu1 250 0 100 2150 0 0 0 0 0 0
            intr 12345
        """.trimIndent()
        val sample2 = """
            cpu  1300 0 700 9000 0 0 0 0 0 0
            cpu0 450 0 250 2300 0 0 0 0 0 0
            cpu1 350 0 200 2450 0 0 0 0 0 0
        """.trimIndent()

        val prev = DeviceMonitor.parseProcStat(sample1)
        val cur = DeviceMonitor.parseProcStat(sample2)
        val usage = DeviceMonitor.computeCpuUsage(prev, cur, 2)

        // Total delta: active +500, total +1000 => 50%
        assertEquals(50.0, usage.total!!, 0.01)
        // cpu0: active +300, total +500 => 60%
        assertEquals(60.0, usage.perCore[0]!!, 0.01)
        // cpu1: active +200, total +500 => 40%
        assertEquals(40.0, usage.perCore[1]!!, 0.01)
    }

    @Test
    fun parsesMeminfoBuffersCacheAndSwap() {
        val meminfo = """
            MemTotal:         949380 kB
            MemFree:          168108 kB
            Buffers:           53172 kB
            Cached:           249260 kB
            SwapTotal:        524284 kB
            SwapFree:         412456 kB
        """.trimIndent()
        val parsed = DeviceMonitor.parseProcMeminfo(meminfo)
        assertEquals(53172L, parsed.buffersKb)
        assertEquals(249260L, parsed.cachedKb)
        assertEquals(524284L, parsed.swapTotalKb)
        assertEquals(412456L, parsed.swapFreeKb)
    }

    @Test
    fun parsesX86AndArmCpuInfoFormats() {
        val x86 = """
            processor	: 0
            model name	: Genuine Intel(R) CPU         @ 728
            cache size	: 512 KB
        """.trimIndent()
        val x86Meta = DeviceMonitor.parseCpuInfo(x86)
        assertEquals("Genuine Intel(R) CPU @ 728", x86Meta.modelName)
        assertEquals(512, x86Meta.cacheKb)

        val arm = """
            Processor	: AArch64 Processor rev 4 (aarch64)
            Hardware	: Qualcomm Technologies, Inc SM8550
            cache size	: 4 MB
        """.trimIndent()
        val armMeta = DeviceMonitor.parseCpuInfo(arm)
        assertEquals("AArch64 Processor rev 4 (aarch64)", armMeta.modelName)
        assertEquals("Qualcomm Technologies, Inc SM8550", armMeta.hardware)
        assertEquals(4096, armMeta.cacheKb)
    }

    @Test
    fun normalizesThermalTemperaturesAndRejectsInvalidValues() {
        assertEquals(27.7, DeviceMonitor.normalizeThermalTemp(27700L)!!, 0.01)
        assertEquals(35.2, DeviceMonitor.normalizeThermalTemp(352L)!!, 0.01)
        assertEquals(42.0, DeviceMonitor.normalizeThermalTemp(42L)!!, 0.01)
        assertNull(DeviceMonitor.normalizeThermalTemp(0L))
        assertNull(DeviceMonitor.normalizeThermalTemp(-273000L))
        assertNull(DeviceMonitor.normalizeThermalTemp(999000L))
    }

    @Test
    fun parsesKernelVersionCurrentAndSensorNames() {
        assertEquals(
            "3.14.0",
            DeviceMonitor.parseKernelVersion("Linux version 3.14.0 (android@Pisces) (gcc 4.6.3)", "fallback")
        )
        assertEquals("5.15.0", DeviceMonitor.parseKernelVersion(null, "5.15.0"))

        assertEquals(420.5, DeviceMonitor.formatCurrentMa(420500)!!, 0.1)
        assertEquals(-350.0, DeviceMonitor.formatCurrentMa(-350000)!!, 0.1)
        assertEquals(500.0, DeviceMonitor.formatCurrentMa(500)!!, 0.1)
        assertNull(DeviceMonitor.formatCurrentMa(0))
        assertNull(DeviceMonitor.formatCurrentMa(Int.MIN_VALUE))

        assertEquals("Accelerometer", DeviceMonitor.sensorTypeName(Sensor.TYPE_ACCELEROMETER))
        assertEquals("Gravity", DeviceMonitor.sensorTypeName(Sensor.TYPE_GRAVITY))
        assertEquals("Vendor sensor", DeviceMonitor.sensorTypeName(Sensor.TYPE_DEVICE_PRIVATE_BASE + 1))
    }
}
