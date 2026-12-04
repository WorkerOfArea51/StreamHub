package com.streamhub.app

import com.streamhub.app.data.AdminManager
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class AdminManagerTest {

    @Test
    fun sha256_computesDeterministicDigest() {
        val digestA = AdminManager.sha256("StreamHub_Test_Vector_2026")
        val digestB = AdminManager.sha256("StreamHub_Test_Vector_2026")
        assertEquals(64, digestA.length)
        assertEquals(digestA, digestB)
    }

    @Test
    fun constantTimeEquals_matchesEqualAndRejectsDifferentLengthsOrBytes() {
        assertTrue(AdminManager.constantTimeEquals("abc123", "abc123"))
        assertFalse(AdminManager.constantTimeEquals("abc123", "abc124"))
        assertFalse(AdminManager.constantTimeEquals("abc123", "abc12"))
        assertFalse(AdminManager.constantTimeEquals("", "a"))
    }
}
