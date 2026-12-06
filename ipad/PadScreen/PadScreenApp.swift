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
        .statusBar(hidden: isStreaming)
        .animation(.easeInOut(duration: 0.25), value: isStreaming)
    }
}
