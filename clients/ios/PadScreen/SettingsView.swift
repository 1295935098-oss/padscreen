import SwiftUI

// MARK: - 推流设置面板

/// 深色 Sheet：帧率 / 分辨率 / 画质 / 模式 / 显示器，与 Windows 端 settings 协议一致。
/// 初始值来自 `client.captureSettings` 与 `client.monitors`（hello 与本机历史应用结果）。
struct SettingsView: View {
    @Environment(\.padLanguage) private var language
    @ObservedObject var client: StreamClient
    @Environment(\.dismiss) private var dismiss

    @AppStorage(VideoDelivery.preferenceKey) private var preferDirect = true
    @State private var draft: DisplayDraft

    init(client: StreamClient) {
        self.client = client
        _draft = State(initialValue: DisplayDraft(client.captureSettings, monitors: client.monitors))
    }

    private var fps: Binding<Int> {
        Binding(get: { CaptureSettings.nearestFps(draft.settings.fps) },
                set: { value in edit { $0.changeFps(value) } })
    }
    private var quality: Binding<Double> {
        Binding(get: { Double(draft.settings.quality) },
                set: { value in
                    guard value.isFinite, (35...90).contains(value) else { return }
                    edit { $0.changeQuality(Int(value.rounded())) }
                })
    }

    var body: some View {
        ZStack {
            Theme.background.ignoresSafeArea()

            VStack(spacing: 0) {
                header
                divider

                ScrollView(showsIndicators: false) {
                    VStack(spacing: 16) {
                        Group {
                            modeCard
                            displayCard
                            if client.isWired { presetCard }
                            resolutionCard
                            fpsCard
                            qualityCard
                        }
                        .disabled(isApplying)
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
            if client.settingsApplyState == .succeeded { client.clearSettingsFeedback() }
            client.refreshDisplays()
        }
        .onChange(of: client.monitors) { monitors in
            draft.synchronize(client.captureSettings, monitors: monitors)
        }
        .onChange(of: client.captureSettings) { settings in
            draft.synchronize(settings, monitors: client.monitors)
        }
        .onChange(of: client.settingsApplyState) { result in
            if result == .succeeded {
                draft = DisplayDraft(client.captureSettings, monitors: client.monitors)
            }
        }
    }

    // MARK: 头部 / 底部

    private var header: some View {
        HStack(alignment: .center, spacing: 12) {
            VStack(alignment: .leading, spacing: 3) {
                Text(language.text("推流设置"))
                    .font(.system(size: 20, weight: .bold))
                    .foregroundStyle(Color.white)

                Text(language.text("当前画面 ") + realFrame)
                    .font(.system(size: 12))
                    .foregroundStyle(Theme.textSecondary)
            }

            Spacer(minLength: 8)

            PadLanguageMenu()
            Button(action: dismissSheet) {
                Image(systemName: "xmark")
                    .font(.system(size: 13, weight: .bold))
                    .foregroundStyle(Color.white.opacity(0.85))
                    .frame(width: 32, height: 32)
                    .background(Circle().fill(Color.white.opacity(0.10)))
                    .overlay(Circle().stroke(Color.white.opacity(0.10), lineWidth: 1))
            }
            .buttonStyle(.plain)
            .accessibilityLabel(language.text("关闭"))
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
                Text(language.text("取消"))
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

                    Text(isApplying ? language.text("正在应用…") : language.text("应用设置"))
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
            .accessibilityLabel(language.text("应用设置"))
        }
        .padding(.horizontal, 22)
        .padding(.top, 14)
        .padding(.bottom, 20)
    }

    // MARK: 设置卡片

    private var presetCard: some View {
        let target = draft.presetSize(in: client.monitors)?.id ?? language.text("宽度上限 2560")
        return card(title: language.text("USB 低延迟预设"), subtitle: target + language.format(" · 60 FPS · 画质 %d", DisplayDraft.presetQuality)) {
            Button {
                edit { $0.lowLatencyPreset(monitors: client.monitors) }
            } label: {
                Label(language.text("填入"), systemImage: "bolt.fill")
                    .font(.system(size: 13, weight: .semibold))
            }
            .buttonStyle(.bordered)
            .tint(Theme.accent)
            .disabled(applyDisabled)
            .accessibilityHint(language.text("填入预设后，轻点应用设置生效"))
        }
    }

    private var fpsCard: some View {
        let source = draft.selected(in: client.monitors)?.hz ?? 0
        let panel = UIScreen.main.maximumFramesPerSecond
        let limit = VideoRefreshPolicy.limit(target: draft.settings.fps, source: source, screen: panel)
        let sourceLabel = source > 0 ? language.format("源屏 %@ Hz · ", String(source)) : ""
        let subtitle = client.isWired ? language.format("%@本机 %@ Hz · 最高 %@ FPS", String(sourceLabel), String(panel), String(limit)) : language.text("实际帧率取决于画面变化和网络速度")
        return card(title: language.text("帧率上限"), subtitle: subtitle) {
            Picker(language.text("帧率"), selection: fps) {
                ForEach(CaptureSettings.fpsOptions, id: \.self) { value in
                    Text("\(value)")
                        .tag(value)
                }
            }
            .pickerStyle(.menu)
            .labelsHidden()
            if client.isWired && limit < draft.settings.fps {
                Text(language.format("已选择 %@ FPS。受屏幕刷新率限制，每秒最多显示 %@ 帧。", String(draft.settings.fps), String(limit)))
                    .font(.system(size: 12))
                    .foregroundStyle(Theme.textSecondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private var qualityCard: some View {
        card(title: language.text("画质"), subtitle: language.text("35 – 90，越高越清晰")) {
            HStack(spacing: 14) {
                Slider(
                    value: quality,
                    in: Double(CaptureSettings.qualityRange.lowerBound)...Double(CaptureSettings.qualityRange.upperBound),
                    step: 1
                )
                .tint(Theme.accent)

                Text("\(draft.settings.quality)")
                    .font(.system(size: 14, weight: .semibold, design: .monospaced))
                    .foregroundStyle(Theme.accent)
                    .monospacedDigit()
                    .frame(width: 34, alignment: .trailing)
            }
        }
    }

    private var selected: MonitorOption? { draft.selected(in: client.monitors) }
    private var isApplying: Bool { client.settingsApplyState == .applying }
    private var applyDisabled: Bool {
        !client.canApply || isApplying || draft.unavailable || selected == nil
    }
    private var realFrame: String {
        let size = client.videoSize
        return size.width > 0 && size.height > 0 ? "\(Int(size.width))×\(Int(size.height))" : language.text("等待画面")
    }
    private var limitLabel: String {
        draft.settings.maxw == 4096 ? language.text("原图") : "\(draft.settings.maxw) px"
    }

    private func edit(_ update: (inout DisplayDraft) -> Void) {
        guard !isApplying else { return }
        var next = draft
        update(&next)
        draft = next
        client.clearSettingsFeedback()
    }

    private var modeCard: some View {
        card(title: language.text("显示模式"), subtitle: language.text(draft.settings.mode.hint)) {
            Picker(language.text("模式"), selection: Binding(
                get: { draft.settings.mode },
                set: { next in edit { $0.changeMode(next, monitors: client.monitors) } }
            )) {
                ForEach(CaptureMode.allCases) { item in
                    Text(language.text(item.title)).tag(item)
                }
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            if draft.settings.mode == .extend && !client.monitors.contains(where: { !$0.isPrimary }) {
                banner(language.text("没有检测到副屏。在 Windows 添加虚拟屏后，轻点下方“刷新”。"),
                       color: Theme.warning, icon: "exclamationmark.triangle.fill")
            }
        }
    }

    private var displayCard: some View {
        card(title: language.text("显示器")) {
            HStack(spacing: 12) {
                Menu {
                    ForEach(client.monitors) { monitor in
                        Button {
                            edit { $0.choose(monitor) }
                        } label: {
                            Label("\(monitor.shortName) · \(language.monitor(monitor.title))", systemImage: monitor.name == selected?.name ? "checkmark" : "display")
                        }
                    }
                } label: {
                    HStack {
                        Image(systemName: "display")
                        Text(selected?.shortName ?? language.text("请选择显示器"))
                        Image(systemName: "chevron.down").font(.caption)
                    }
                    .font(.system(size: 15, weight: .semibold))
                    .padding(.vertical, 8)
                }
                .disabled(client.monitors.isEmpty)
                Spacer()
                Button { client.refreshDisplays(reconnectLegacy: true) } label: {
                    Label(language.text("刷新"), systemImage: "arrow.clockwise")
                        .font(.system(size: 13, weight: .semibold))
                }
                .disabled(!client.canApply)
                .accessibilityLabel(language.text("刷新显示器列表"))
            }
            .foregroundStyle(Theme.accent)
            if let monitor = selected {
                Text(language.monitor(monitor.title))
                    .font(.system(size: 12))
                    .foregroundStyle(Theme.textSecondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if draft.unavailable && !client.monitors.isEmpty {
                banner(language.text("当前选择不可用，请重新选择显示器。"), color: Theme.warning, icon: "display")
            }
        }
    }

    private var resolutionCard: some View {
        card(title: language.text("分辨率")) {
            if let screen = selected, !screen.modes.isEmpty {
                let current = PixelSize(screen.width, screen.height)
                let chosen = draft.virtualSize ?? current
                Menu {
                    ForEach(screen.modes.sorted {
                        if $0.width != $1.width { return $0.width > $1.width }
                        return $0.height > $1.height
                    }) { option in
                        Button {
                            edit { $0.chooseModeSize(option, monitors: client.monitors) }
                        } label: {
                            Label(option.id + (option == current ? language.text(" · 当前") : ""),
                                  systemImage: option == chosen ? "checkmark" : "display")
                        }
                    }
                } label: {
                    HStack {
                        Text(language.text("虚拟屏尺寸"))
                        Spacer()
                        Text(chosen.id).monospacedDigit()
                        Image(systemName: "chevron.down").font(.caption)
                    }
                    .font(.system(size: 15, weight: .semibold))
                    .padding(12)
                    .foregroundStyle(Theme.accent)
                    .background(RoundedRectangle(cornerRadius: 10).fill(Theme.accent.opacity(0.08)))
                }
                let common = screen.modes.filter { [PixelSize(1920,1080), PixelSize(2560,1440), PixelSize(2560,1600)].contains($0) }
                if !common.isEmpty {
                    HStack(spacing: 6) {
                        ForEach(common) { size in
                            Button {
                                edit { $0.chooseModeSize(size, monitors: client.monitors) }
                            } label: {
                                Text(size.id)
                                    .font(.system(size: 12, weight: .semibold, design: .monospaced))
                                    .minimumScaleFactor(0.65).lineLimit(1)
                                    .frame(maxWidth: .infinity).padding(.vertical, 10)
                                    .foregroundStyle(chosen == size ? Color.black : Color.white)
                                    .background(RoundedRectangle(cornerRadius: 9).fill(chosen == size ? Theme.accent : Color.white.opacity(0.08)))
                            }
                            .buttonStyle(.plain)
                        }
                    }
                }
                Text(chosen != current
                     ? language.text("应用后将更改这块虚拟副屏。15 秒内未确认新画面，电脑会尝试恢复原尺寸。")
                     : language.text("选择尺寸并应用即可更改虚拟副屏。主屏分辨率不变。"))
                    .font(.system(size: 12))
                    .foregroundStyle(Theme.textSecondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if draft.virtualSize == nil {
                HStack {
                    Text(language.text("推流宽度上限")).font(.system(size: 13))
                    Spacer()
                    Menu {
                        ForEach(CaptureSettings.maxwOptions, id: \.self) { width in
                            Button {
                                edit { $0.changeLimit(width) }
                            } label: {
                                Label(width == 4096 ? language.text("原图（最高 4096）") : "\(width) px",
                                      systemImage: width == draft.settings.maxw ? "checkmark" : "arrow.left.and.right")
                            }
                        }
                    } label: {
                        HStack {
                            Text(limitLabel).monospacedDigit()
                            Image(systemName: "chevron.down").font(.caption)
                        }
                        .font(.system(size: 14, weight: .semibold))
                        .foregroundStyle(Theme.accent)
                        .padding(.vertical, 8)
                    }
                }
                if let screen = selected, screen.width > 0, screen.width < draft.settings.maxw, draft.settings.maxw != 4096 {
                    banner(language.format("这块屏幕当前宽 %@ 像素。提高推流上限不会放大画面。", String(screen.width)) +
                           (screen.modes.isEmpty ? language.text("请在 Windows 调整屏幕尺寸。") : language.text("要提高实际分辨率，请选择上方的虚拟屏尺寸。")),
                           color: Theme.warning, icon: "info.circle")
                } else if let screen = selected, screen.width > draft.settings.maxw, screen.width <= 4096 {
                    Button(language.text("当前上限会缩小画面。点此使用屏幕原尺寸")) {
                        edit { $0.changeLimit(CaptureSettings.maxwOptions.contains(screen.width) ? screen.width : 4096) }
                    }
                    .font(.system(size: 13, weight: .medium))
                    .foregroundStyle(Theme.accent)
                    .fixedSize(horizontal: false, vertical: true)
                } else {
                    Text(language.text("上限只控制传输宽度，画面不会超过源屏尺寸。"))
                        .font(.system(size: 12))
                        .foregroundStyle(Theme.textSecondary)
                }
            } else {
                Button(language.text("仅调整推流上限，保留当前屏幕尺寸")) {
                    edit { $0.changeLimit(client.captureSettings.maxw) }
                }
                .font(.system(size: 12))
                .foregroundStyle(Theme.accent)
            }
            Divider().background(Color.white.opacity(0.18))
            if let preview = draft.projectedSize(in: client.monitors) {
                HStack {
                    Text(language.text("应用后预计画面"))
                    Spacer()
                    Text(preview.id).monospacedDigit()
                }
                .font(.system(size: 13, weight: .medium))
                .foregroundStyle(Theme.textSecondary)
            }
            HStack {
                Text(language.text("实际收到的画面"))
                Spacer()
                Text(realFrame).monospacedDigit().foregroundStyle(Theme.accent)
            }
            .font(.system(size: 13, weight: .medium))
        }
    }

    private func apply() {
        guard !applyDisabled else { return }
        client.applySettings(draft)
    }

    private func dismissSheet() { dismiss() }

    @ViewBuilder
    private var statusCard: some View {
        switch client.settingsApplyState {
        case .applying:
            banner(client.waitingForPicture ? language.text("正在核对实际收到的画面尺寸…") : language.text("正在等待 Windows 确认…"), color: Theme.accent, icon: "arrow.triangle.2.circlepath")

        case .succeeded:
            banner(language.text("设置已应用。分辨率变化后画面会自动重新适配。"), color: Theme.success, icon: "checkmark.circle.fill")

        case .failed(let message):
            banner(language.text(message), color: Theme.danger, icon: "exclamationmark.triangle.fill")

        case .idle:
            if !client.state.isConnected {
                banner(language.text("当前未连接 Windows，设置暂不可用。"), color: Theme.warning, icon: "wifi.exclamationmark")
            } else if draft.unavailable {
                EmptyView()
            } else {
                banner(language.text("应用后 Windows 端会立即按新参数推流，可随时修改。"), color: Theme.textSecondary, icon: "info.circle")
            }
        }
    }

    private var diagCard: some View {
        card(title: language.text("画面诊断"), subtitle: language.text("解码耗时 / 掉帧 / 重连次数，实时统计")) {
            VStack(alignment: .leading, spacing: 10) {
                LiveDiagnostics(store: client.diagStore)
                    .font(.system(size: 12.5, weight: .medium, design: .monospaced))
                    .foregroundStyle(Theme.accent)

                if client.isWired {
                    Toggle(isOn: $preferDirect) {
                        VStack(alignment: .leading, spacing: 4) {
                            Text(language.text("优先即时显示"))
                                .font(.system(size: 13, weight: .semibold))
                                .foregroundStyle(Color.white)
                            Text(language.text("仅对 USB H.264 生效。关闭后按刷新信号送帧，可随时切换对比。"))
                                .font(.system(size: 12))
                                .foregroundStyle(Theme.textSecondary)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    .toggleStyle(.switch)
                    .tint(Theme.accent)
                }
                Toggle(isOn: $client.autoHideToolbar) {
                    Text(language.text("工具栏 3 秒后自动收起"))
                        .font(.system(size: 12.5))
                        .foregroundStyle(Color.white.opacity(0.85))
                }
                .toggleStyle(.switch)
                .tint(Theme.accent)
            }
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

private struct LiveDiagnostics: View {
    @Environment(\.padLanguage) private var language
    @ObservedObject var store: DiagStore
    var body: some View { Text(store.value(language)) }
}
