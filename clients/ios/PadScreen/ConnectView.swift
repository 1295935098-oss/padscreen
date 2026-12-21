import SwiftUI

struct ConnectView: View {
    @Environment(\.padLanguage) private var language
    @ObservedObject var client: StreamClient
    let onConnected: () -> Void

    @AppStorage("PadScreen.lastHost") private var savedHost = ""
    @AppStorage("PadScreen.lastPin") private var savedPin = ""

    @State private var host = ""
    @State private var pin = ""
    @State private var errorText: String?
    @State private var didLoadSavedValues = false
    @State private var autoConnectWork: DispatchWorkItem?
    @FocusState private var focusedField: Field?

    private enum Field: Hashable {
        case address
        case pin
    }

    var body: some View {
        GeometryReader { geometry in
            ZStack {
                PadScreenBackground()

                ScrollView(showsIndicators: false) {
                    VStack(spacing: 20) {
                        header
                        PadLanguageMenu()
                        usbCard
                        formCard
                        hintCard
                        footer
                    }
                    .frame(maxWidth: 520)
                    .padding(.horizontal, 24)
                    .padding(.vertical, 30)
                    .frame(maxWidth: .infinity)
                    .frame(minHeight: geometry.size.height, alignment: .center)
                }
            }
        }
        .onAppear {
            if client.state.isConnected { onConnected(); return }
            client.startUSB(automatic: true)
            loadSavedValuesIfNeeded()
            autoConnectWork?.cancel()
            if client.canAutoConnect && !savedHost.isEmpty && !savedPin.isEmpty {
                let work = DispatchWorkItem {
                    if client.canAutoConnect && focusedField == nil { connect() }
                }
                autoConnectWork = work
                DispatchQueue.main.asyncAfter(deadline: .now() + 1.2, execute: work)
            }
        }
        .onDisappear {
            autoConnectWork?.cancel()
            autoConnectWork = nil
        }
        .onChange(of: client.state) { newState in
            switch newState {
            case .connected:
                onConnected()
            case .failed(let message):
                errorText = message
            default:
                break
            }
        }
        .toolbar {
            ToolbarItemGroup(placement: .keyboard) {
                Spacer()
                Button(language.text("完成")) {
                    focusedField = nil
                }
            }
        }
    }

    // MARK: 头部

    private var header: some View {
        VStack(spacing: 16) {
            ScreenMark(size: 82)

            VStack(spacing: 8) {
                Text("PadScreen")
                    .font(.system(size: 44, weight: .bold, design: .rounded))
                    .foregroundStyle(Theme.accentGradient)

                Text(verbatim: language == .chinese ? "1.0.16 测试版 · 可能不稳定" : "1.0.16 Beta 1")
                    .font(.system(size: 13, weight: .semibold))
                    .foregroundStyle(.orange)

                Text(language.text("把平板变成 Windows 的第二块屏"))
                    .font(.system(size: 15, weight: .medium))
                    .foregroundStyle(Theme.textSecondary)
                    .multilineTextAlignment(.center)
            }
        }
        .padding(.bottom, 4)
    }

    private var usbCard: some View {
        HStack(spacing: 10) {
            Image(systemName: "link")
                .font(.system(size: 15, weight: .semibold))
                .foregroundStyle(Theme.accent)

            VStack(alignment: .leading, spacing: 3) {
                Text(language.text("USB 数据线直连"))
                    .font(.system(size: 13, weight: .semibold))
                    .foregroundStyle(Color.white)
                Text(language.text(client.usbStatus))
                    .font(.system(size: 11))
                    .foregroundStyle(Theme.textSecondary)
                    .lineLimit(2)
            }

            Spacer(minLength: 0)
        }
        .padding(14)
        .background(
            RoundedRectangle(cornerRadius: 16, style: .continuous)
                .fill(Theme.accent.opacity(0.06))
        )
        .overlay(
            RoundedRectangle(cornerRadius: 16, style: .continuous)
                .stroke(Theme.accent.opacity(0.15), lineWidth: 1)
        )
        .contentShape(Rectangle())
        .onTapGesture { client.startUSB() }
    }

    // MARK: 连接表单

    private var formCard: some View {
        VStack(alignment: .leading, spacing: 12) {
            fieldLabel(language.text("Windows 局域网地址"))

            addressField

            if !savedHost.isEmpty, savedHost != host {
                recentAddressButton
            }

            fieldLabel(language.text("4 位 PIN"))
                .padding(.top, 4)

            pinField

            if let errorText = errorText {
                errorBanner(errorText)
            }

            connectButton
                .padding(.top, 6)
        }
        .glassCard(padding: 20)
    }

    private var addressField: some View {
        HStack(spacing: 10) {
            Image(systemName: "desktopcomputer")
                .font(.system(size: 15, weight: .semibold))
                .foregroundStyle(Theme.accent)
                .frame(width: 22)

            TextField("192.168.1.8", text: $host)
                .keyboardType(.URL)
                .textContentType(.URL)
                .autocapitalization(.none)
                .disableAutocorrection(true)
                .font(.system(size: 16, weight: .medium, design: .monospaced))
                .foregroundStyle(Color.white)
                .focused($focusedField, equals: .address)
                .submitLabel(.next)
                .onSubmit {
                    focusedField = .pin
                }
                .onChange(of: host) { _ in
                    clearError()
                }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 13)
        .background(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .fill(Color.black.opacity(0.32))
        )
        .overlay(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .stroke(
                    focusedField == .address ? Theme.accent.opacity(0.65) : Color.white.opacity(0.08),
                    lineWidth: 1
                )
        )
    }

    private var pinField: some View {
        HStack(spacing: 10) {
            Image(systemName: "lock.fill")
                .font(.system(size: 15, weight: .semibold))
                .foregroundStyle(Theme.accent)
                .frame(width: 22)

            TextField(language.text("Windows 窗口里显示的 4 位数字"), text: $pin)
                .keyboardType(.numberPad)
                .font(.system(size: 18, weight: .semibold, design: .monospaced))
                .foregroundStyle(Color.white)
                .focused($focusedField, equals: .pin)
                .onChange(of: pin) { newValue in
                    let filtered = String(newValue.filter { $0.isNumber }.prefix(4))
                    if filtered != newValue {
                        pin = filtered
                    }
                    clearError()
                }

            if pin.count == 4 {
                Image(systemName: "checkmark.circle.fill")
                    .font(.system(size: 15, weight: .semibold))
                    .foregroundStyle(Theme.success)
            }

            if focusedField == .pin {
                Button {
                    focusedField = nil
                } label: {
                    Text(language.text("完成"))
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundStyle(Theme.accent)
                }
                .buttonStyle(.plain)
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 13)
        .background(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .fill(Color.black.opacity(0.32))
        )
        .overlay(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .stroke(pinBorderColor, lineWidth: 1)
        )
    }

    private var pinBorderColor: Color {
        if focusedField == .pin {
            return Theme.accent.opacity(0.65)
        }
        if pin.count == 4 {
            return Theme.success.opacity(0.45)
        }
        return Color.white.opacity(0.08)
    }

    private var recentAddressButton: some View {
        Button {
            host = savedHost
            pin = savedPin
            clearError()
            focusedField = nil
        } label: {
            HStack(spacing: 6) {
                Image(systemName: "clock.arrow.circlepath")
                    .font(.system(size: 11, weight: .semibold))

                Text(language.format("上次使用：%@", String(savedHost)))
                    .lineLimit(1)
                    .truncationMode(.middle)

                Spacer(minLength: 6)

                Text(language.text("填入"))
                    .foregroundStyle(Theme.accent)
            }
            .font(.system(size: 12, weight: .medium))
            .foregroundStyle(Theme.textSecondary)
            .padding(.horizontal, 4)
        }
        .buttonStyle(.plain)
    }

    private func errorBanner(_ message: String) -> some View {
        HStack(alignment: .top, spacing: 8) {
            Image(systemName: "exclamationmark.triangle.fill")
                .font(.system(size: 13, weight: .semibold))

            Text(language.text(message))
                .font(.system(size: 13, weight: .medium))
                .fixedSize(horizontal: false, vertical: true)

            Spacer(minLength: 0)
        }
        .foregroundStyle(Theme.danger)
        .padding(12)
        .background(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .fill(Theme.danger.opacity(0.10))
        )
        .overlay(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .stroke(Theme.danger.opacity(0.22), lineWidth: 1)
        )
        .transition(.opacity)
    }

    private var connectButton: some View {
        Button(action: connect) {
            HStack(spacing: 10) {
                if isConnecting {
                    ProgressView()
                        .progressViewStyle(.circular)
                        .tint(Color.black.opacity(0.8))
                } else {
                    Image(systemName: "bolt.horizontal.fill")
                        .font(.system(size: 14, weight: .bold))
                }

                Text(isConnecting ? language.text("正在连接…") : language.text("连接 Windows"))
                    .font(.system(size: 17, weight: .bold))
            }
            .foregroundStyle(Color.black.opacity(0.9))
            .frame(maxWidth: .infinity)
            .padding(.vertical, 15)
            .background(
                RoundedRectangle(cornerRadius: 16, style: .continuous)
                    .fill(Theme.accentGradient)
            )
            .shadow(color: Theme.accent.opacity(0.28), radius: 18, x: 0, y: 8)
        }
        .buttonStyle(.plain)
        .disabled(isConnecting)
        .opacity(isConnecting ? 0.9 : 1)
    }

    // MARK: 提示

    private var hintCard: some View {
        HStack(alignment: .top, spacing: 12) {
            Image(systemName: "lightbulb.fill")
                .font(.system(size: 14, weight: .semibold))
                .foregroundStyle(Theme.warning)
                .padding(.top, 2)

            VStack(alignment: .leading, spacing: 6) {
                Text(language.text("在 Windows 上打开 PadScreen，地址和 PIN 会显示在窗口里。"))
                    .font(.system(size: 13, weight: .semibold))
                    .foregroundStyle(Color.white)
                    .fixedSize(horizontal: false, vertical: true)

                Text(language.text("无线：平板/手机与电脑连接同一个 Wi-Fi。"))
                    .font(.system(size: 12))
                    .foregroundStyle(Theme.textSecondary)
                    .fixedSize(horizontal: false, vertical: true)

                Text(language.text("有线：用 USB-C 以太网/USB 网络共享接入（不是数据线直连），设备设置里会多一个以太网接口；在 Windows 窗口切换到「有线」并填写它显示的地址。"))
                    .font(.system(size: 12))
                    .foregroundStyle(Theme.textSecondary)
                    .fixedSize(horizontal: false, vertical: true)

                Text(language.text("默认端口 8765；首次连接请允许「本地网络」。"))
                    .font(.system(size: 12))
                    .foregroundStyle(Theme.textSecondary)
                    .fixedSize(horizontal: false, vertical: true)
            }

            Spacer(minLength: 0)
        }
        .padding(16)
        .background(
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .fill(Theme.accent.opacity(0.06))
        )
        .overlay(
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .stroke(Theme.accent.opacity(0.14), lineWidth: 1)
        )
    }

    private static let appVersion = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? ""

    private var footer: some View {
        VStack(spacing: 5) {
            HStack(spacing: 5) {
                Image(systemName: "lock.shield.fill")
                    .font(.system(size: 10, weight: .semibold))
                Text(language.text("局域网直连 · 画面与输入不经过云端"))
            }
            .font(.system(size: 11, weight: .medium))
            .foregroundStyle(Theme.textTertiary)

            Text("PadScreen for iOS / iPadOS \(Self.appVersion)")
                .font(.system(size: 10, weight: .regular))
                .foregroundStyle(Theme.textTertiary.opacity(0.8))
        }
        .padding(.top, 2)
    }

    // MARK: 逻辑

    private var isConnecting: Bool {
        if case .connecting = client.state {
            return true
        }
        return false
    }

    private func fieldLabel(_ text: String) -> some View {
        Text(text)
            .font(.system(size: 12, weight: .semibold))
            .foregroundStyle(Theme.textSecondary)
            .textCase(.uppercase)
    }

    private func loadSavedValuesIfNeeded() {
        guard !didLoadSavedValues else { return }
        didLoadSavedValues = true

        if host.isEmpty {
            host = savedHost
        }
        if pin.isEmpty {
            pin = savedPin
        }
    }

    private func clearError() {
        if errorText != nil {
            errorText = nil
        }
    }

    private func connect() {
        guard !isConnecting else { return }

        errorText = nil

        guard let address = StreamClient.parseAddress(host) else {
            errorText = language.text("地址无效：请输入类似 192.168.1.8 或 http://192.168.1.8:8765 的局域网地址。")
            return
        }

        let digits = pin.filter { $0.isNumber }
        guard digits.count == 4 else {
            errorText = language.text("请输入 Windows 窗口里显示的 4 位数字 PIN。")
            return
        }

        focusedField = nil
        host = address.display
        pin = digits
        savedHost = address.display
        savedPin = digits

        client.connect(address: address, pin: digits)
    }
}
