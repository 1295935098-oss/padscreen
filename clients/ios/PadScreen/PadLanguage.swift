import Foundation
import SwiftUI

enum PadLanguage: String, CaseIterable, Identifiable {
    case system, chinese = "zh", english = "en"
    static let key = "PadScreen.language"
    case traditionalChinese = "zh-Hant"
    case localeAR = "ar"
    case localeBN = "bn"
    case localeCS = "cs"
    case localeDA = "da"
    case localeDE = "de"
    case localeEL = "el"
    case localeES = "es"
    case localeFA = "fa"
    case localeFI = "fi"
    case localeFR = "fr"
    case localeHE = "he"
    case localeHI = "hi"
    case localeHU = "hu"
    case localeID = "id"
    case localeIT = "it"
    case localeJA = "ja"
    case localeKO = "ko"
    case localeMS = "ms"
    case localeNL = "nl"
    case localePL = "pl"
    case localePT = "pt"
    case brazilianPortuguese = "pt-BR"
    case localeRO = "ro"
    case localeRU = "ru"
    case localeSV = "sv"
    case localeTH = "th"
    case localeFIL = "fil"
    case localeTR = "tr"
    case localeUK = "uk"
    case localeVI = "vi"

    var displayName: String {
        switch self {
        case .system: return text("跟随系统")
        case .chinese: return "简体中文"
        case .english: return "English"
        case .traditionalChinese: return "繁體中文"
        case .localeAR: return "العربية"
        case .localeBN: return "বাংলা"
        case .localeCS: return "Čeština"
        case .localeDA: return "Dansk"
        case .localeDE: return "Deutsch"
        case .localeEL: return "Ελληνικά"
        case .localeES: return "Español"
        case .localeFA: return "فارسی"
        case .localeFI: return "Suomi"
        case .localeFR: return "Français"
        case .localeHE: return "עברית"
        case .localeHI: return "हिन्दी"
        case .localeHU: return "Magyar"
        case .localeID: return "Bahasa Indonesia"
        case .localeIT: return "Italiano"
        case .localeJA: return "日本語"
        case .localeKO: return "한국어"
        case .localeMS: return "Bahasa Melayu"
        case .localeNL: return "Nederlands"
        case .localePL: return "Polski"
        case .localePT: return "Português (Portugal)"
        case .brazilianPortuguese: return "Português (Brasil)"
        case .localeRO: return "Română"
        case .localeRU: return "Русский"
        case .localeSV: return "Svenska"
        case .localeTH: return "ไทย"
        case .localeFIL: return "Filipino"
        case .localeTR: return "Türkçe"
        case .localeUK: return "Українська"
        case .localeVI: return "Tiếng Việt"
        }
    }

    var isRTL: Bool { ["ar", "fa", "he"].contains(rawValue) }
    var id: String { rawValue }

    static func preference(_ stored: String) -> PadLanguage {
        PadLanguage(rawValue: stored) ?? .system
    }

    func resolve(_ preferred: String) -> PadLanguage {
        guard self == .system else { return self }
        let code = preferred.lowercased().split(whereSeparator: { $0 == "-" || $0 == "_" })
        guard let root = code.first else { return .english }
        switch root {
        case "zh":
            if code.contains("hans") { return .chinese }
            return code.contains(where: { ["hant","tw","hk","mo"].contains(String($0)) }) ? .traditionalChinese : .chinese
        case "pt" where code.contains("br"): return .brazilianPortuguese
        case "iw": return .localeHE
        case "in": return .localeID
        case "tl": return .localeFIL
        case "system": return .english
        default: return PadLanguage(rawValue: String(root)) ?? .english
        }
    }

    private static let bundles: [String: Bundle] = {
        var result: [String: Bundle] = [:]
        for code in PadLanguage.allCases where code != .system && code != .chinese {
            if let url = Bundle.main.url(forResource: code.rawValue, withExtension: "lproj") {
                result[code.rawValue] = Bundle(url: url)
            }
        }
        return result
    }()

    private func lookup(_ key: String) -> String {
        let bundle = Self.bundles[rawValue] ?? Self.bundles["en"]
        return bundle?.localizedString(forKey: key, value: key, table: nil) ?? key
    }

    /// The USB server and older Windows builds can supply status text after a language change.
    /// Keep protocol values and user-provided addresses untouched. Translate when presenting.
    func text(_ source: String) -> String {
        guard self != .chinese, !source.isEmpty else { return source }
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
        String(format: self != .chinese ? lookup(key) : key, arguments: args)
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
                ForEach(PadLanguage.allCases.filter { $0 != .system }) { item in
                    Text(verbatim: item.displayName).tag(item.rawValue)
                }
            }
        } label: {
            HStack(spacing: 5) {
                Image(systemName: "globe")
                Text(verbatim: language.displayName).lineLimit(1).minimumScaleFactor(0.76)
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
