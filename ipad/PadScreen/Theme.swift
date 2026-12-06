import Combine
import SwiftUI

// MARK: - 设计令牌

enum Theme {
    static let background = Color(red: 0.031, green: 0.047, blue: 0.071)
    static let surface = Color(red: 0.067, green: 0.094, blue: 0.137)
    static let surfaceRaised = Color(red: 0.094, green: 0.129, blue: 0.184)

    static let accent = Color(red: 0.133, green: 0.827, blue: 0.933)      // #22D3EE
    static let accentBlue = Color(red: 0.231, green: 0.510, blue: 0.965)  // #3B82F6

    static let textPrimary = Color.white
    static let textSecondary = Color(red: 0.604, green: 0.655, blue: 0.722)
    static let textTertiary = Color(red: 0.420, green: 0.467, blue: 0.529)

    static let success = Color(red: 0.204, green: 0.827, blue: 0.600)
    static let warning = Color(red: 0.984, green: 0.749, blue: 0.141)
    static let danger = Color(red: 0.973, green: 0.443, blue: 0.443)

    static let accentGradient = LinearGradient(
        colors: [accent, accentBlue],
        startPoint: .topLeading,
        endPoint: .bottomTrailing
    )

    static let cornerRadius: CGFloat = 22
}

// MARK: - 背景

struct PadScreenBackground: View {
    var body: some View {
        ZStack {
            Theme.background

            RadialGradient(
                colors: [Theme.accent.opacity(0.18), Color.clear],
                center: .topLeading,
                startRadius: 20,
                endRadius: 660
            )

            RadialGradient(
                colors: [Theme.accentBlue.opacity(0.16), Color.clear],
                center: .bottomTrailing,
                startRadius: 20,
                endRadius: 780
            )

            LinearGradient(
                colors: [Color.white.opacity(0.025), Color.clear],
                startPoint: .top,
                endPoint: .center
            )
        }
        .ignoresSafeArea()
    }
}

// MARK: - Logo / 小部件

struct ScreenMark: View {
    var size: CGFloat = 88

    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: size * 0.27, style: .continuous)
                .fill(Color.white.opacity(0.055))

            RoundedRectangle(cornerRadius: size * 0.27, style: .continuous)
                .stroke(Color.white.opacity(0.12), lineWidth: 1)

            RoundedRectangle(cornerRadius: size * 0.13, style: .continuous)
                .fill(Theme.accentGradient)
                .frame(width: size * 0.60, height: size * 0.42)
                .overlay(
                    RoundedRectangle(cornerRadius: size * 0.13, style: .continuous)
                        .stroke(Color.white.opacity(0.32), lineWidth: 1)
                )
                .shadow(color: Theme.accent.opacity(0.55), radius: size * 0.16, x: 0, y: size * 0.04)

            Capsule()
                .fill(Color.white.opacity(0.55))
                .frame(width: size * 0.15, height: max(2, size * 0.018))
                .offset(y: size * 0.14)
        }
        .frame(width: size, height: size)
    }
}

struct StatusDot: View {
    let color: Color
    var diameter: CGFloat = 9

    var body: some View {
        Circle()
            .fill(color)
            .frame(width: diameter, height: diameter)
            .shadow(color: color.opacity(0.85), radius: 5, x: 0, y: 0)
    }
}

struct GlassCardModifier: ViewModifier {
    var padding: CGFloat = 18

    func body(content: Content) -> some View {
        content
            .padding(padding)
            .background(
                RoundedRectangle(cornerRadius: Theme.cornerRadius, style: .continuous)
                    .fill(Theme.surface.opacity(0.94))
            )
            .overlay(
                RoundedRectangle(cornerRadius: Theme.cornerRadius, style: .continuous)
                    .stroke(Color.white.opacity(0.08), lineWidth: 1)
            )
    }
}

extension View {
    func glassCard(padding: CGFloat = 18) -> some View {
        modifier(GlassCardModifier(padding: padding))
    }

    /// iOS 16+ 隐藏 Home Indicator 等系统浮层；iOS 15 上保持原样。
    @ViewBuilder
    func hideSystemOverlaysIfAvailable() -> some View {
        if #available(iOS 16.0, *) {
            self.persistentSystemOverlays(.hidden)
        } else {
            self
        }
    }
}

// MARK: - 工具栏自动淡出

final class ChromeVisibility: ObservableObject {
    @Published private(set) var visible = true
    private var hideWork: DispatchWorkItem?

    /// 显示工具栏，并在 3 秒无操作后淡出。
    func poke() {
        hideWork?.cancel()
        if !visible {
            withAnimation(.easeOut(duration: 0.18)) {
                visible = true
            }
        }
        let work = DispatchWorkItem { [weak self] in
            withAnimation(.easeIn(duration: 0.35)) {
                guard let self = self else { return }
                self.visible = false
            }
        }
        hideWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 3.0, execute: work)
    }

    func hideImmediately() {
        hideWork?.cancel()
        hideWork = nil
        withAnimation(.easeIn(duration: 0.2)) {
            visible = false
        }
    }

    deinit {
        hideWork?.cancel()
    }
}
