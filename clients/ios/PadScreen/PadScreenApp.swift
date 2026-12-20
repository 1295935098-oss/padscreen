import SwiftUI

@main
struct PadScreenApp: App {
    var body: some Scene {
        WindowGroup {
            RootView()
                .preferredColorScheme(.dark)
        }
    }
}

struct RootView: View {
    @StateObject private var client = StreamClient()
    @State private var isStreaming = false
    @Environment(\.scenePhase) private var scenePhase

    var body: some View {
        ZStack {
            PadScreenBackground()

            if isStreaming {
                StreamView(client: client) {
                    withAnimation(.easeInOut(duration: 0.25)) {
                        isStreaming = false
                    }
                }
                .transition(.opacity)
            } else {
                ConnectView(client: client) {
                    withAnimation(.easeInOut(duration: 0.28)) {
                        isStreaming = true
                    }
                }
                .transition(.opacity)
            }
        }
        .onChange(of: scenePhase) { phase in
            switch phase {
            case .background:
                UIApplication.shared.isIdleTimerDisabled = false
                client.suspendForBackground()
            case .active:
                UIApplication.shared.isIdleTimerDisabled = isStreaming
                client.resumeAfterBackground()
            default: break
            }
        }
        .onReceive(NotificationCenter.default.publisher(for: UIApplication.didReceiveMemoryWarningNotification)) { _ in
            client.memoryWarning()
        }
        .statusBar(hidden: isStreaming)
        .animation(.easeInOut(duration: 0.25), value: isStreaming)
    }
}
