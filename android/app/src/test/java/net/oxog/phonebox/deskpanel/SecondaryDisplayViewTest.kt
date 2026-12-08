package net.oxog.phonebox.deskpanel

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Test

class SecondaryDisplayViewTest {

    @Test
    fun computeFittedSizePreservesAspectRatioInsideContainer() {
        assertEquals(1024 to 600, SecondaryDisplayView.computeFittedSize(1024, 600, 1024, 600))
        assertEquals(1024 to 576, SecondaryDisplayView.computeFittedSize(1024, 600, 1280, 720))
        assertEquals(960 to 600, SecondaryDisplayView.computeFittedSize(1024, 600, 1280, 800))
        assertEquals(1024 to 576, SecondaryDisplayView.computeFittedSize(1024, 600, 1920, 1080))
    }

    @Test
    fun splitAnnexBNalusExtractsSpsAndPpsWithBothStartCodeLengths() {
        val sps = byteArrayOf(0x00, 0x00, 0x00, 0x01, 0x67, 0x42, 0xC0.toByte(), 0x1F)
        val pps = byteArrayOf(0x00, 0x00, 0x01, 0x68, 0xCE.toByte(), 0x3C, 0x80.toByte())
        val combined = sps + pps

        val nalus = SecondaryDisplayView.splitAnnexBNalus(combined)
        assertEquals(2, nalus.size)
        assertEquals(7, nalus[0].nalType)
        assertArrayEquals(sps, nalus[0].withStartCode)
        assertEquals(8, nalus[1].nalType)
        assertArrayEquals(pps, nalus[1].withStartCode)
    }
}
