import Foundation
import SwiftUI

enum PadLanguage: String, CaseIterable, Identifiable {
    case system, chinese = "zh", english = "en"
    static let key = "PadScreen.language"
    var id: String { rawValue }

    static func preference(_ stored: String) -> PadLanguage {
        PadLanguage(rawValue: stored) ?? .system
    }

    func resolve(_ preferred: String) -> PadLanguage {
        guard self == .system else { return self }
        let code = preferred.lowercased().split(whereSeparator: { $0 == "-" || $0 == "_" }).first
        return code == "zh" ? .chinese : .english
    }

    private static let englishBundle = Bundle.main.path(forResource: "en", ofType: "lproj")
        .flatMap { Bundle(path: $0) }

    private func lookup(_ key: String) -> String {
        Self.englishBundle?.localizedString(forKey: key, value: key, table: nil) ?? key
    }

    /// The USB server and older Windows builds can supply status text after a language change.
    /// Keep protocol values and user-provided addresses untouched. Translate when presenting.
    func text(_ source: String) -> String {
        guard self == .english, !source.isEmpty else { return source }
        let result = lookup(source)
        if result != source { return result }
        for (prefix, template) in [("网络心跳失败：", "网络心跳失败：%@"), ("连接失败：", "连接失败：%@")] {
            if source.hasPrefix(prefix) {
                return format(template, String(source.dropFirst(prefix.count)))
            }
        }
        if source.hasPrefix("连接已断开（代码 "), source.hasSuffix("）。") {
            return format("连接已断开（代码 %@）。", String(source.dropFirst("连接已断开（代码 ".count).dropLast(2)))
        }
        if source.hasPrefix("连接失败（错误 "), let split = source.range(of: "）：") {
            return format("连接失败（错误 %@）：%@",
                          String(source[..<split.lowerBound].dropFirst("连接失败（错误 ".count)),
                          String(source[split.upperBound...]))
        }
        if source.hasPrefix("正在重连（第 "), source.hasSuffix(" 次）") {
            return format("正在重连（第 %@ 次）", String(source.dropFirst("正在重连（第 ".count).dropLast(3)))
        }
        return source
    }

    func format(_ key: String, _ args: CVarArg...) -> String {
        String(format: self == .english ? lookup(key) : key, arguments: args)
    }

    func monitor(_ title: String) -> String {
        title.components(separatedBy: " · ").enumerated().map { index, part in
            if index == 0 { return part }
            switch part {
            case "Primary", "主屏": return text("主屏")
            case "Virtual", "虚拟": return text("虚拟")
            default: return part
            }
        }.joined(separator: " · ")
    }
}

private struct PadLanguageKey: EnvironmentKey {
    static let defaultValue = PadLanguage.system.resolve(Locale.preferredLanguages.first ?? "en")
}
extension EnvironmentValues {
    var padLanguage: PadLanguage {
        get { self[PadLanguageKey.self] }
        set { self[PadLanguageKey.self] = newValue }
    }
}

struct PadLanguageMenu: View {
    @AppStorage(PadLanguage.key) private var choice = PadLanguage.system.rawValue
    @Environment(\.padLanguage) private var language

    var body: some View {
        Menu {
            Picker(language.text("语言"), selection: $choice) {
                Text(language.text("跟随系统")).tag(PadLanguage.system.rawValue)
                Text(verbatim: "简体中文").tag(PadLanguage.chinese.rawValue)
                Text(verbatim: "English").tag(PadLanguage.english.rawValue)
            }
        } label: {
            HStack(spacing: 5) {
                Image(systemName: "globe")
                Text(language == .english ? "English" : "简体中文")
                Image(systemName: "chevron.down").font(.system(size: 9, weight: .semibold))
            }
            .font(.system(size: 13, weight: .medium))
            .padding(.horizontal, 10)
            .frame(minHeight: 36)
            .background(Capsule().fill(Theme.accent.opacity(0.12)))
            .foregroundStyle(Theme.accent)
        }
        .accessibilityLabel(language.text("语言"))
        .accessibilityValue(choice == PadLanguage.system.rawValue ? language.text("跟随系统") : choice)
    }
}
