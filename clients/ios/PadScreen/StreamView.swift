import Combine
import Foundation
import SwiftUI
import UIKit

/// Keep the statistics view independent of the frame delivery path.
private struct StatsBadge: View {
    @Environment(\.padLanguage) private var language
    @ObservedObject var store: StatsStore

    var body: some View {
        VStack(alignment: .trailing, spacing: 2) {
            if let shown = store.value.presentedFPS {
                Text(String(format: language.text("发送 %.0f · 显示 %.0f FPS"), store.value.fps, shown))
                    .foregroundStyle(Color.white)
                    .minimumScaleFactor(0.8)
            } else {
                Text(String(format: language.text("发送 %.0f FPS"), store.value.fps))
                    .foregroundStyle(Color.white.opacity(0.9))
            }
            Text(String(format: "%@ · %.1f Mbps", store.value.avc ? "H.264" : "JPEG", store.value.mbps))
                .foregroundStyle(Theme.textSecondary)
        }
        .font(.system(size: 10.5, weight: .medium, design: .monospaced))
        .lineLimit(1)
    }
}

/// 单独观察 chrome 可见性，隔离其 3 秒淡出的重绘范围。
private struct ChromeOverlay<Content: View>: View {
    @ObservedObject var chrome: ChromeVisibility
    private let content: () -> Content

    init(chrome: ChromeVisibility, @ViewBuilder content: @escaping () -> Content) {
        self.chrome = chrome
        self.content = content
    }

    var body: some View {
        content()
    }
}

// MARK: - 投屏页

struct StreamView: View {
    @Environment(\.padLanguage) private var language
    @ObservedObject var client: StreamClient
    let onExit: () -> Void

    @AppStorage(VideoDelivery.preferenceKey) private var preferDirect = true
    @StateObject private var chrome = ChromeVisibility()
    @State private var mode: TouchMode = .direct
    @State private var showingSettings = false

    var body: some View {
        ZStack {
            Color.black.ignoresSafeArea()

            FrameImageView(store: client.frames, targetFPS: client.captureSettings.fps, preferDirect: preferDirect)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .clipped()
                .ignoresSafeArea()

            TouchSurface(client: client, videoSize: client.videoSize, mode: $mode)
                .ignoresSafeArea()

            // chrome 的可见性变化只重绘这个容器，不再让整个投屏页跟着 3 秒一次重排。
            ChromeOverlay(chrome: chrome) {
                chromeLayer
                edgeRevealLayer
            }

            if client.state.isBusy || isFailed {
                reconnectOverlay
            }
        }
        .background(Color.black)
        .clipped()
        .statusBar(hidden: true)
        .hideSystemOverlaysIfAvailable()
        .onAppear {
            UIApplication.shared.isIdleTimerDisabled = true
            chrome.autoHide = client.autoHideToolbar
            chrome.poke()
        }
        .onChange(of: client.autoHideToolbar) { enabled in
            chrome.autoHide = enabled
            chrome.poke()
        }
        .onDisappear {
            UIApplication.shared.isIdleTimerDisabled = false
        }
        .onChange(of: client.state) { newState in
            if !newState.isConnected { showingSettings = false }
            if newState.isConnected {
                chrome.poke()
            } else if newState.isBusy {
                chrome.hideImmediately()
            }
        }
        .sheet(isPresented: $showingSettings) {
            SettingsView(client: client)
        }
        .onChange(of: showingSettings) { presented in
            // 关闭设置面板后重新显示工具栏，并重新开始自动淡出计时。
            if !presented {
                chrome.poke()
            }
        }
    }

    // MARK: 工具栏

    private var chromeLayer: some View {
        VStack(spacing: 0) {
            topBar
                .padding(.horizontal, 16)
                .padding(.top, 12)

            Spacer(minLength: 0)

            bottomBar
                .padding(.horizontal, 16)
                .padding(.bottom, 16)
        }
        .opacity(chrome.visible ? 1 : 0)
        .allowsHitTesting(chrome.visible)
    }

    private var topBar: some View {
        HStack(spacing: 12) {
            Button(action: exitStream) {
                HStack(spacing: 6) {
                    Image(systemName: "chevron.left")
                        .font(.system(size: 13, weight: .bold))
                    Text(language.text("断开")).lineLimit(1).minimumScaleFactor(0.78)
                        .font(.system(size: 14, weight: .semibold))
                }
                .foregroundStyle(Color.white)
                .padding(.horizontal, 14)
                .padding(.vertical, 10)
                .background(Capsule().fill(Color.white.opacity(0.12)))
            }
            .buttonStyle(.plain)

            VStack(alignment: .leading, spacing: 2) {
                Text(client.serverName.isEmpty ? "Windows" : client.serverName)
                    .font(.system(size: 15, weight: .semibold))
                    .foregroundStyle(Color.white)
                    .lineLimit(1)
                    .truncationMode(.middle)

                Text(subtitle)
                    .font(.system(size: 10.5, weight: .medium, design: .monospaced))
                    .foregroundStyle(Theme.textSecondary)
                    .lineLimit(1)
            }
            .frame(maxWidth: .infinity, alignment: .leading)

            StatsBadge(store: client.statsStore)

            Button(action: openSettings) {
                Image(systemName: "gearshape.fill")
                    .font(.system(size: 13, weight: .semibold))
                    .foregroundStyle(Color.white.opacity(0.9))
                    .frame(width: 34, height: 34)
                    .background(Circle().fill(Color.white.opacity(0.12)))
                    .overlay(Circle().stroke(Color.white.opacity(0.10), lineWidth: 1))
            }
            .buttonStyle(.plain)
            .accessibilityLabel(language.text("推流设置"))

            StatusDot(color: statusColor)
                .accessibilityLabel(language.text(client.state.shortLabel))
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 9)
        .background(
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .fill(Color.black.opacity(0.62))
        )
        .overlay(
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .stroke(Color.white.opacity(0.10), lineWidth: 1)
        )
    }

    private var bottomBar: some View {
        VStack(spacing: 6) {
            HStack(spacing: 4) {
                ForEach(TouchMode.allCases) { item in
                    Button {
                        mode = item
                        chrome.poke()
                    } label: {
                        HStack(spacing: 6) {
                            Image(systemName: item.iconName)
                                .font(.system(size: 12, weight: .semibold))
                            Text(language.text(item.title))
                                .font(.system(size: 13, weight: .semibold))
                        }
                        .foregroundStyle(mode == item ? Color.black.opacity(0.88) : Color.white.opacity(0.85))
                        .padding(.horizontal, 14)
                        .padding(.vertical, 8)
                        .background(
                            Capsule().fill(mode == item ? Theme.accent : Color.clear)
                        )
                    }
                    .buttonStyle(.plain)
                }
            }
            .padding(4)
            .background(Capsule().fill(Color.black.opacity(0.62)))
            .overlay(Capsule().stroke(Color.white.opacity(0.10), lineWidth: 1))

            Text(language.text(mode.hint))
                .font(.system(size: 10, weight: .medium))
                .foregroundStyle(Color.white.opacity(0.62))
                .padding(.horizontal, 10)
                .padding(.vertical, 4)
                .background(Capsule().fill(Color.black.opacity(0.45)))
                .lineLimit(1)
                .minimumScaleFactor(0.7)
        }
    }

    // MARK: 边缘唤出

    private var edgeRevealLayer: some View {
        Group {
            if !chrome.visible {
                ZStack {
                    VStack(spacing: 0) {
                        revealZone(height: 30)
                        Spacer(minLength: 0)
                        revealZone(height: 24)
                    }

                    HStack(spacing: 0) {
                        revealZone(width: 28)
                        Spacer(minLength: 0)
                        revealZone(width: 28)
                    }
                }
            }
        }
    }

    private func revealZone(width: CGFloat? = nil, height: CGFloat? = nil) -> some View {
        Rectangle()
            .fill(Color.white.opacity(0.001))
            .frame(width: width, height: height)
            .contentShape(Rectangle())
            .onTapGesture {
                chrome.poke()
            }
    }

    // MARK: 断线重连遮罩

    private var reconnectOverlay: some View {
        ZStack {
            Color.black.opacity(0.68)
                .ignoresSafeArea()

            VStack(spacing: 16) {
                ProgressView()
                    .progressViewStyle(.circular)
                    .tint(Theme.accent)
                    .scaleEffect(1.3)

                Text(overlayTitle)
                    .font(.system(size: 20, weight: .semibold))
                    .foregroundStyle(Color.white)

                Text(overlayDetail)
                    .font(.system(size: 13))
                    .foregroundStyle(Theme.textSecondary)
                    .multilineTextAlignment(.center)
                    .fixedSize(horizontal: false, vertical: true)

                if isFailed {
                    Button(language.text("重新连接")) { client.retryStream() }
                        .font(.system(size: 16, weight: .semibold))
                        .foregroundStyle(Theme.accent)
                }
                Button(action: exitStream) {
                    Text(language.text("返回连接页"))
                        .font(.system(size: 15, weight: .semibold))
                        .foregroundStyle(Color.white)
                        .padding(.horizontal, 26)
                        .padding(.vertical, 11)
                        .background(Capsule().fill(Color.white.opacity(0.12)))
                        .overlay(Capsule().stroke(Color.white.opacity(0.16), lineWidth: 1))
                }
                .buttonStyle(.plain)
                .padding(.top, 4)
            }
            .padding(.horizontal, 30)
            .padding(.vertical, 28)
            .frame(maxWidth: 380)
            .background(
                RoundedRectangle(cornerRadius: 26, style: .continuous)
                    .fill(Theme.surface)
            )
            .overlay(
                RoundedRectangle(cornerRadius: 26, style: .continuous)
                    .stroke(Color.white.opacity(0.10), lineWidth: 1)
            )
            .shadow(color: Color.black.opacity(0.5), radius: 30, x: 0, y: 16)
        }
        .transition(.opacity)
    }

    private var overlayTitle: String {
        switch client.state {
        case .reconnecting(let attempt, _):
            return language.format("正在重连…（第 %@ 次）", String(attempt))
        case .connecting:
            return language.text("正在连接…")
        default:
            return language.text("连接中断")
        }
    }

    private var overlayDetail: String {
        switch client.state {
        case .reconnecting(_, let delay):
            if delay > 0 {
                var text = language.format("%@ 秒后自动重试", String(Int(delay)))
                if !client.reconnectReason.isEmpty {
                    text += "\n\(language.text(client.reconnectReason))"
                }
                return text
            }
            return language.text("正在重新建立连接…")
        case .connecting:
            return language.text("正在连接 Windows，请稍候。")
        case .failed(let message):
            return language.text(message)
        default:
            return ""
        }
    }

    private var isFailed: Bool {
        if case .failed = client.state { return true }
        return false
    }

    // MARK: 辅助

    private var subtitle: String {
        var parts: [String] = []

        if !client.linkLabel.isEmpty {
            parts.append(language.text(client.linkLabel))
        }
        if !client.monitorName.isEmpty {
            parts.append(client.monitorName)
        }
        if client.videoSize.width > 0, client.videoSize.height > 0 {
            parts.append("\(Int(client.videoSize.width))×\(Int(client.videoSize.height))")
        }
        if let address = client.address, parts.count < 2 {
            parts.append(address.display)
        }

        return parts.isEmpty ? language.text("局域网直连") : parts.joined(separator: " · ")
    }

    private var statusColor: Color {
        switch client.state {
        case .connected:
            return Theme.success
        case .connecting, .reconnecting(_, _):
            return Theme.warning
        case .failed:
            return Theme.danger
        case .idle:
            return Theme.textTertiary
        }
    }

    private func openSettings() {
        chrome.poke()
        showingSettings = true
    }

    private func exitStream() {
        client.disconnect()
        onExit()
    }
}
