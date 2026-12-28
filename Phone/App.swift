import SwiftUI

@main
struct GazeRelayApp: App {
    @StateObject private var tracker = Tracker()
    @Environment(\.scenePhase) var phase
    @State private var scanning = false
    @State private var pairing: Pairing?
    @State private var pending = false

    private func begin() {
        guard let config = pairing else { return }
        tracker.start(config.address, config.code, mode: config.mode, id: config.id)
    }

    var body: some Scene {
        WindowGroup {
            NavigationStack {
                ScrollView {
                    VStack(spacing: 24) {
                        Image(systemName: tracker.running ? "eye" : "qrcode.viewfinder")
                            .font(.system(size: 74, weight: .light)).foregroundStyle(.cyan)
                            .accessibilityHidden(true).padding(.top, 40)
                        Text(tracker.running || tracker.state != "Готов к запуску" ? tracker.state : "Подключение к ПК")
                            .font(.title2.bold())
                        Text(tracker.running ? tracker.link : "Откройте GazeRelay на компьютере и отсканируйте код с монитора.")
                            .foregroundStyle(.secondary)
                        if tracker.running {
                            Button(role: .destructive) { tracker.stop() } label: {
                                Text("Остановить").frame(maxWidth: .infinity, minHeight: 44)
                            }.buttonStyle(.bordered)
                        } else {
                            Button { scanning = true } label: {
                                Label("Сканировать QR-код", systemImage: "qrcode.viewfinder")
                                    .frame(maxWidth: .infinity, minHeight: 44)
                            }.buttonStyle(.borderedProminent)
                            if pairing != nil {
                                Button("Подключиться снова", action: begin).frame(minHeight: 44)
                            }
                        }
                        Text(tracker.running ? "Поставьте iPhone экраном к себе под монитором. Запустите калибровку на ПК." : "Сканируйте код только со своего ПК. Если сеть недоступна, приложение попробует Bluetooth. В локальной сети координаты взгляда передаются без шифрования. Видео остаётся на iPhone.")
                            .font(.footnote).foregroundStyle(.secondary)
                    }.multilineTextAlignment(.center).padding(24)
                }.navigationTitle("GazeRelay")
                .fullScreenCover(isPresented: $scanning, onDismiss: {
                    if pending { pending = false; begin() }
                }) {
                    NavigationStack {
                        Scanner { value in
                            pairing = value
                            pending = true
                            scanning = false
                        }.navigationTitle("Сканирование").navigationBarTitleDisplayMode(.inline)
                            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Отмена") { scanning = false } } }
                    }
                }
                .onChange(of: tracker.running) { UIApplication.shared.isIdleTimerDisabled = $0 }
                .onChange(of: phase) { if $0 == .background { tracker.stop() } }
            }
        }
    }
}
