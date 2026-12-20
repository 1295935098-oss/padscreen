package com.padscreen.android

import org.junit.Assert.assertEquals
import org.junit.Test

class LanguageTest {
    @Test fun displayLabelsFollowViewerAndRetainDeviceName() {
        val display = MonitorInfo("DISPLAY3", "我的电脑 · 2560×1600 · 虚拟", 2560, 1600, false, true)
        assertEquals("我的电脑 · 2560×1600 · Virtual", display.title("Primary", "Virtual"))
        assertEquals("我的电脑 · 2560×1600 · 虚拟", display.title("主屏", "虚拟"))
        assertEquals("DISPLAY3", display.name)
        assertEquals("DISPLAY3 · 2560×1600 · Virtual",
            display.copy(label = "").title("Primary", "Virtual"))
    }

    @Test fun parserReportsSpecificLocalizableFailures() {
        fun issue(host: String) = (AddressParser.parse(host, "") as AddressParser.Result.Invalid).problem
        assertEquals(AddressParser.Problem.EMPTY, issue(""))
        assertEquals(AddressParser.Problem.MISSING_PORT, issue("192.168.1.9:"))
        assertEquals(AddressParser.Problem.IPV6, issue("fe80::1"))
        assertEquals(AddressParser.Problem.PORT, issue("192.168.1.9:80000"))
    }
}
