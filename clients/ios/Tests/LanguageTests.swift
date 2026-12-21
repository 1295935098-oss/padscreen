import XCTest
@testable import PadScreen

final class LanguageTests: XCTestCase {
    func testSystemUsesPreferredLanguageAndManualChoiceTakesPriority() {
        XCTAssertEqual(PadLanguage.system.resolve("zh-Hant-HK").rawValue, "zh-Hant")
        XCTAssertEqual(PadLanguage.system.resolve("en-US"), .english)
        XCTAssertEqual(PadLanguage.system.resolve("de-DE").rawValue, "de")
        XCTAssertEqual(PadLanguage.system.resolve("pt_BR").rawValue, "pt-BR")
        XCTAssertEqual(PadLanguage.system.resolve("xx-ZZ"), .english)
        XCTAssertEqual(PadLanguage.system.resolve("ja-JP").text("完成"), "完了")
        XCTAssertEqual(PadLanguage.chinese.resolve("en"), .chinese)
        XCTAssertEqual(PadLanguage.english.resolve("zh-Hans"), .english)
    }

    func testInFlightMessagesFollowViewerWithoutRewritingDeviceNames() {
        let status = "USB 已连接"
        XCTAssertEqual(PadLanguage.chinese.text(status), status)
        XCTAssertEqual(PadLanguage.english.text(status), "USB connected")
        XCTAssertEqual(PadLanguage.english.text("设计电脑 A"), "设计电脑 A")
        XCTAssertEqual(PadLanguage.english.text("驱动拒绝了分辨率切换，原有设置已保留。"),
                       "The driver rejected the change. Your previous settings were kept.")
        XCTAssertTrue(PadLanguage.english.text("网络心跳失败：code 300").contains("code 300"))
        XCTAssertFalse(PadLanguage.english.text("网络心跳失败：code 300").contains("失败"))
        XCTAssertEqual(PadLanguage.english.monitor("Studio 2 · 主屏 · 虚拟"), "Studio 2 · Primary · Virtual")
    }

    func testLanguagePreferenceDoesNotReplaceConnectionSettings() {
        let name = "PadScreen.tests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: name)!
        defer { defaults.removePersistentDomain(forName: name) }
        defaults.set("1234", forKey: "PadScreen.lastPin")
        defaults.set("unsupported", forKey: PadLanguage.key)
        XCTAssertEqual(PadLanguage.preference(defaults.string(forKey: PadLanguage.key) ?? ""), .system)
        defaults.set(PadLanguage.english.rawValue, forKey: PadLanguage.key)
        XCTAssertEqual(PadLanguage.preference(defaults.string(forKey: PadLanguage.key) ?? ""), .english)
        XCTAssertEqual(defaults.string(forKey: "PadScreen.lastPin"), "1234")
    }
}
