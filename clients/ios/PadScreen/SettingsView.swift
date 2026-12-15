import SwiftUI

// MARK: - 推流设置面板

/// 深色 Sheet：帧率 / 分辨率 / 画质 / 模式 / 显示器，与 Windows 端 settings 协议一致。
/// 初始值来自 `client.captureSettings` 与 `client.monitors`（hello 与本机历史应用结果）。
struct SettingsView: View {
    @ObservedObject var client: StreamClient
    @Environment(\.dismiss) private var dismiss

    @State private var fps: Int
    @State private var maxw: Int
    @State private var quality: Double
    @State private var mode: CaptureMode
    @State private var display: String

    init(client: StreamClient) {
        self.client = client

        let settings = client.captureSettings
        _fps = State(initialValue: CaptureSettings.nearestFps(settings.fps))
        _maxw = State(initialValue: CaptureSettings.nearestMaxw(settings.maxw))
        _quality = State(initialValue: Double(CaptureSettings.clampQuality(settings.quality)))
        _mode = State(initialValue: settings.mode)
        _display = State(initialValue: settings.display)
    }

    var body: some View {
        ZStack {
            Theme.background.ignoresSafeArea()

            VStack(spacing: 0) {
                header
                divider

                ScrollView(showsIndicators: false) {
                    VStack(spacing: 16) {
                        fpsCard
                        resolutionCard
                        qualityCard
                        modeCard
                        displayCard
                        statusCard
                        diagCard
                    }
                    .padding(.horizontal, 22)
                    .padding(.top, 18)
                    .padding(.bottom, 24)
                }

                divider
                footer
            }
        }
        .preferredColorScheme(.dark)
        .statusBar(hidden: true)
        .onAppear {
            // 上一轮应用成功的结果不必带到新面板；失败结果保留，
            // 这样即使 ack 在面板关闭后才回来，下次打开也能看到错误原因。
            if case .succeeded = client.settingsApplyState {
                client.clearSettingsFeedback()
            }
            normalizeDisplay()
        }
        .onChange(of: mode) { _ in
            normalizeDisplay()
        }
        .onChange(of: display) { _ in
            if let m = client.monitors.first(where: { $0.name == display }) {
                let derived: CaptureMode = m.isPrimary ? .mirror : .extend
                if mode != derived { mode = derived }
            }
        }
        .onChange(of: client.monitors) { _ in
            normalizeDisplay()
        }
        .onChange(of: client.captureSettings) { settings in
            // hello / Windows 本地设置变化时刷新面板，避免面板拿着默认值把服务端设置覆盖回去。
            guard !isApplying else { return }
            fps = CaptureSettings.nearestFps(settings.fps)
            maxw = CaptureSettings.nearestMaxw(settings.maxw)
            quality = Double(CaptureSettings.clampQuality(settings.quality))
            mode = settings.mode
            if client.monitors.contains(where: { $0.name == settings.display }) {
                display = settings.display
            }
            normalizeDisplay()
        }
    }

    // MARK: 头部 / 底部

    private var header: some View {
        HStack(alignment: .center, spacing: 12) {
            VStack(alignment: .leading, spacing: 3) {
                Text("推流设置")
                    .font(.system(size: 20, weight: .bold))
                    .foregroundStyle(Color.white)

                Text("与 Windows 端使用同一套推流参数")
                    .font(.system(size: 12))
                    .foregroundStyle(Theme.textSecondary)
            }

            Spacer(minLength: 8)

            Button(action: dismissSheet) {
                Image(systemName: "xmark")
                    .font(.system(size: 13, weight: .bold))
                    .foregroundStyle(Color.white.opacity(0.85))
                    .frame(width: 32, height: 32)
                    .background(Circle().fill(Color.white.opacity(0.10)))
                    .overlay(Circle().stroke(Color.white.opacity(0.10), lineWidth: 1))
            }
            .buttonStyle(.plain)
            .accessibilityLabel("关闭")
        }
        .padding(.horizontal, 22)
        .padding(.top, 20)
        .padding(.bottom, 16)
    }

    private var divider: some View {
        Rectangle()
            .fill(Color.white.opacity(0.08))
            .frame(height: 1)
    }

    private var footer: some View {
        HStack(spacing: 12) {
            Button(action: dismissSheet) {
                Text("取消")
                    .font(.system(size: 15, weight: .semibold))
                    .foregroundStyle(Color.white)
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 13)
                    .background(
                        RoundedRectangle(cornerRadius: 14, style: .continuous)
                            .fill(Color.white.opacity(0.08))
                    )
                    .overlay(
                        RoundedRectangle(cornerRadius: 14, style: .continuous)
                            .stroke(Color.white.opacity(0.12), lineWidth: 1)
                    )
            }
            .buttonStyle(.plain)

            Button(action: apply) {
                HStack(spacing: 8) {
                    if isApplying {
                        ProgressView()
                            .progressViewStyle(.circular)
                            .tint(Color.black.opacity(0.8))
                    }

                    Text(isApplying ? "正在应用…" : "应用设置")
                        .font(.system(size: 15, weight: .bold))
                }
                .foregroundStyle(Color.black.opacity(0.9))
                .frame(maxWidth: .infinity)
                .padding(.vertical, 13)
                .background(
                    RoundedRectangle(cornerRadius: 14, style: .continuous)
                        .fill(Theme.accentGradient)
                )
                .opacity(applyDisabled ? 0.45 : 1)
            }
            .buttonStyle(.plain)
            .disabled(applyDisabled)
            .accessibilityLabel("应用设置")
        }
        .padding(.horizontal, 22)
        .padding(.top, 14)
        .padding(.bottom, 20)
    }

    // MARK: 设置卡片

    private var fpsCard: some View {
        card(title: "帧率", subtitle: "越高越流畅，也更占带宽") {
            Picker("帧率", selection: $fps) {
                ForEach(CaptureSettings.fpsOptions, id: \.self) { value in
                    Text("\(value)")
                        .tag(value)
                }
            }
            .pickerStyle(.menu)
            .labelsHidden()
        }
    }

    private var resolutionCard: some View {
        card(title: "分辨率", subtitle: "推流画面的最大宽度（像素）") {
            Picker("分辨率", selection: $maxw) {
                ForEach(CaptureSettings.maxwOptions, id: \.self) { value in
                    Text(value == 4096 ? "原图" : "\(value)")
                        .tag(value)
                }
            }
            .pickerStyle(.segmented)
            .labelsHidden()
        }
    }

    private var qualityCard: some View {
        card(title: "画质", subtitle: "35 – 90，越高越清晰") {
            HStack(spacing: 14) {
                Slider(
                    value: $quality,
                    in: Double(CaptureSettings.qualityRange.lowerBound)...Double(CaptureSettings.qualityRange.upperBound),
                    step: 1
                )
                .tint(Theme.accent)

                Text("\(Int(quality.rounded()))")
                    .font(.system(size: 14, weight: .semibold, design: .monospaced))
                    .foregroundStyle(Theme.accent)
                    .monospacedDigit()
                    .frame(width: 34, alignment: .trailing)
            }
        }
    }

    private var modeCard: some View {
        card(title: "模式", subtitle: mode.hint) {
            Picker("模式", selection: $mode) {
                ForEach(CaptureMode.allCases) { item in
                    Text(item.title)
                        .tag(item)
                }
            }
            .pickerStyle(.segmented)
            .labelsHidden()

            if extendUnavailable {
                banner(
                    "未检测到第二块屏。扩展模式需要先在 Windows 端安装并添加虚拟屏，然后重新连接或重新打开本面板。",
                    color: Theme.warning,
                    icon: "exclamationmark.triangle.fill"
                )
            }
        }
    }

    private var displayCard: some View {
        card(title: "显示器", subtitle: displaySubtitle) {
            if client.monitors.isEmpty {
                HStack(spacing: 10) {
                    Image(systemName: "display")
                        .font(.system(size: 14, weight: .semibold))
                        .foregroundStyle(Theme.textSecondary)
                        .frame(width: 20)

                    Text(displayFallbackText)
                        .font(.system(size: 13, weight: .medium))
                        .foregroundStyle(Theme.textSecondary)
                        .lineLimit(2)

                    Spacer(minLength: 0)
                }
                .padding(.horizontal, 12)
                .padding(.vertical, 10)
                .background(
                    RoundedRectangle(cornerRadius: 12, style: .continuous)
                        .fill(Color.black.opacity(0.28))
                )
            } else {
                HStack(spacing: 10) {
                    Image(systemName: "display")
                        .font(.system(size: 14, weight: .semibold))
                        .foregroundStyle(Theme.accent)
                        .frame(width: 20)

                    Picker("显示器", selection: $display) {
                        ForEach(client.monitors) { monitor in
                            Text(monitor.title)
                                .tag(monitor.name)
                        }
                    }
                    .pickerStyle(.menu)
                    .labelsHidden()

                    Spacer(minLength: 0)
                }
                .padding(.horizontal, 12)
                .padding(.vertical, 6)
                .background(
                    RoundedRectangle(cornerRadius: 12, style: .continuous)
                        .fill(Color.black.opacity(0.28))
                )
                .overlay(
                    RoundedRectangle(cornerRadius: 12, style: .continuous)
                        .stroke(Color.white.opacity(0.08), lineWidth: 1)
                )
                // display 是唯一真相：选主屏=镜像，选非主屏=扩展，不再因为切模式把选择器禁用。
                .opacity(1)
            }
        }
    }

    @ViewBuilder
    private var statusCard: some View {
        switch client.settingsApplyState {
        case .applying:
            banner("正在等待 Windows 端确认…", color: Theme.accent, icon: "arrow.triangle.2.circlepath")

        case .succeeded:
            banner("设置已应用。分辨率变化后画面会自动重新适配。", color: Theme.success, icon: "checkmark.circle.fill")

        case .failed(let message):
            banner(message, color: Theme.danger, icon: "exclamationmark.triangle.fill")

        case .idle:
            if !client.state.isConnected {
                banner("当前未连接 Windows，设置暂不可用。", color: Theme.warning, icon: "wifi.exclamationmark")
            } else if mode == .extend && extendUnavailable {
                EmptyView()
            } else {
                banner("应用后 Windows 端会立即按新参数推流，可随时修改。", color: Theme.textSecondary, icon: "info.circle")
            }
        }
    }

    private var diagCard: some View {
        card(title: "诊断（USB 卡顿定位）", subtitle: "解码耗时 / 掉帧 / 重连次数，实时统计") {
            VStack(alignment: .leading, spacing: 10) {
                Text(client.diagStore.value)
                    .font(.system(size: 12.5, weight: .medium, design: .monospaced))
                    .foregroundStyle(Theme.accent)

                Toggle(isOn: $client.autoHideToolbar) {
                    Text("工具栏 3 秒自动收起（关闭可排查周期性卡顿）")
                        .font(.system(size: 12.5))
                        .foregroundStyle(Color.white.opacity(0.85))
                }
                .toggleStyle(.switch)
                .tint(Theme.accent)
            }
        }
    }

    // MARK: 逻辑

    private var isApplying: Bool {
        client.settingsApplyState == .applying
    }

    private var hasExtendTarget: Bool {
        client.monitors.contains(where: { !$0.isPrimary })
    }

    private var extendUnavailable: Bool {
        mode == .extend && !hasExtendTarget
    }

    private var applyDisabled: Bool {
        if !client.state.isConnected { return true }
        if isApplying { return true }
        if extendUnavailable { return true }
        return false
    }

    private var displaySubtitle: String {
        if mode == .extend {
            return "扩展模式会自动使用虚拟显示器"
        }
        return "Windows 端上报的显示器（display name）"
    }

    private var displayFallbackText: String {
        if !display.isEmpty {
            return display.replacingOccurrences(of: "\\\\.\\", with: "")
        }
        return "Windows 端尚未上报显示器列表"
    }

    private func apply() {
        guard !applyDisabled else { return }

        let resolvedDisplay: String
        if mode == .extend {
            // 优先保留用户当前选中的非主屏；没有选中时才回退到任意非主屏。
            if let chosen = client.monitors.first(where: { $0.name == display && !$0.isPrimary }) {
                resolvedDisplay = chosen.name
            } else {
                resolvedDisplay = client.monitors.first(where: { !$0.isPrimary })?.name ?? display
            }
        } else {
            resolvedDisplay = display
        }

        client.applySettings(
            fps: fps,
            maxw: maxw,
            quality: Int(quality.rounded()),
            mode: mode,
            display: resolvedDisplay
        )
    }

    private func dismissSheet() {
        dismiss()
    }

    /// 让当前选中的 display 始终落在 monitors 里：
    /// 扩展模式自动指向虚拟屏，镜像模式缺省指向主屏。
    private func normalizeDisplay() {
        guard !client.monitors.isEmpty else { return }

        if mode == .extend {
            let target = client.monitors.first(where: { $0.name == display && !$0.isPrimary })
                ?? client.monitors.first(where: { $0.isVirtual })
                ?? client.monitors.first(where: { !$0.isPrimary })
            if let target { display = target.name }
            return
        }

        if client.monitors.contains(where: { $0.name == display }) {
            return
        }
        if let fallback = client.monitors.first(where: { $0.isPrimary }) ?? client.monitors.first {
            display = fallback.name
        }
    }

    // MARK: 小部件

    private func card<Content: View>(
        title: String,
        subtitle: String? = nil,
        @ViewBuilder content: () -> Content
    ) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            VStack(alignment: .leading, spacing: 2) {
                Text(title)
                    .font(.system(size: 13, weight: .semibold))
                    .foregroundStyle(Color.white)

                if let subtitle = subtitle {
                    Text(subtitle)
                        .font(.system(size: 11))
                        .foregroundStyle(Theme.textSecondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }

            content()
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(16)
        .background(
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .fill(Theme.surface)
        )
        .overlay(
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .stroke(Color.white.opacity(0.08), lineWidth: 1)
        )
    }

    private func banner(_ text: String, color: Color, icon: String) -> some View {
        HStack(alignment: .top, spacing: 8) {
            Image(systemName: icon)
                .font(.system(size: 12, weight: .semibold))
                .padding(.top, 1)

            Text(text)
                .font(.system(size: 12, weight: .medium))
                .fixedSize(horizontal: false, vertical: true)

            Spacer(minLength: 0)
        }
        .foregroundStyle(color)
        .padding(12)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .fill(color.opacity(0.10))
        )
        .overlay(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .stroke(color.opacity(0.22), lineWidth: 1)
        )
    }
}
