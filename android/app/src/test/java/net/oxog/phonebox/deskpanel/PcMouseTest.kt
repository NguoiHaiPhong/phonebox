package net.oxog.phonebox.deskpanel

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

/** Pure geometry and clamping helpers for the foreground PC mouse overlay. */
class PcMouseTest {
    @Test
    fun cursorScalePreservesOneXAndClampsExtremes() {
        assertEquals(1f, PcMouse.cursorScale(0.75f), 0.0001f)
        assertEquals(1f, PcMouse.cursorScale(1f), 0.0001f)
        assertEquals(2.75f, PcMouse.cursorScale(2.75f), 0.0001f)
        assertEquals(4f, PcMouse.cursorScale(5f), 0.0001f)
    }

    @Test
    fun coordinatesAndDeltasStayWithinSafeBounds() {
        assertEquals(0f, PcMouse.clampCoordinate(-10f, 1024), 0.0001f)
        assertEquals(512f, PcMouse.clampCoordinate(512f, 1024), 0.0001f)
        assertEquals(1023f, PcMouse.clampCoordinate(1500f, 1024), 0.0001f)
        assertEquals(0f, PcMouse.clampCoordinate(25f, 0), 0.0001f)

        assertEquals(-500f, PcMouse.clampMoveDelta(-900.0), 0.0001f)
        assertEquals(500f, PcMouse.clampMoveDelta(900.0), 0.0001f)
        assertEquals(12.5f, PcMouse.clampMoveDelta(12.5), 0.0001f)

        assertEquals(-4f, PcMouse.scrollAxisDelta(-1200.0), 0.0001f)
        assertEquals(1f, PcMouse.scrollAxisDelta(120.0), 0.0001f)
        assertEquals(4f, PcMouse.scrollAxisDelta(1200.0), 0.0001f)
    }

    @Test
    fun streamPathRequiresPositiveViewport() {
        assertEquals("/api/pc-mouse/stream?width=1024&height=600", PcMouse.streamPath(1024, 600))
        assertNull(PcMouse.streamPath(0, 600))
        assertNull(PcMouse.streamPath(1024, 0))
        assertNull(PcMouse.streamPath(-1, 600))
    }
}
