import SwiftUI

@main
struct GazeRelayApp: App {
    @StateObject private var tracker = Tracker()
    @Environment(\.scenePhase) var phase
    @AppStorage("host") var host = ""
    @State private var pin = ""
    @State private var mode = 0
    @FocusState private var editing: Bool
    private let hints = [
        "Подключите оба устройства к одной сети. Введите адрес из окна GazeRelay.",
        "Подключите кабель, включите Режим модема и выберите на ПК адрес адаптера Apple.",
        "Включите Bluetooth на обоих устройствах. На ПК выберите Bluetooth. Подтвердите сопряжение по запросу."
    ]
    var body: some Scene {
        WindowGroup {
            NavigationStack {
                Form {
                    Section {
                        Label(tracker.state, systemImage: tracker.running ? "eye" : "viewfinder")
                            .font(.headline)
                        if !tracker.link.isEmpty { Text(tracker.link).foregroundStyle(.secondary) }
                    }
                    Section {
                        Picker("Подключение", selection: $mode) {
                            Text("Wi-Fi").tag(0)
                            Text("USB").tag(1)
                            Text("Bluetooth").tag(2)
                        }.pickerStyle(.segmented)
                        if mode != 2 {
                            TextField("IPv4 компьютера", text: $host).keyboardType(.decimalPad)
                                .focused($editing).onChange(of: host) { host = $0.replacingOccurrences(of: ",", with: ".") }
                        }
                        TextField("Код с ПК", text: $pin).keyboardType(.numberPad).focused($editing)
                    } header: { Text("Подключение") } footer: { Text(hints[mode]) }
                    .disabled(tracker.running)
                    Section {
                        Button {
                            editing = false
                            if tracker.running { tracker.stop() }
                            else { tracker.start(host, pin, bluetooth: mode == 2) }
                        } label: {
                            Text(tracker.running ? "Остановить" : "Начать передачу")
                                .font(.headline).frame(maxWidth: .infinity, minHeight: 48)
                        }.tint(tracker.running ? .red : .accentColor)
                    } footer: {
                        Text("Поставьте iPhone у монитора камерой к себе. Запустите калибровку на ПК. Передаются только координаты, расстояние, номер кадра и код. Используйте доверенную сеть.")
                    }
                }
                .navigationTitle("GazeRelay")
                .scrollDismissesKeyboard(.immediately)
                .toolbar { ToolbarItemGroup(placement: .keyboard) { Spacer(); Button("Готово") { editing = false } } }
                .onChange(of: tracker.running) { UIApplication.shared.isIdleTimerDisabled = $0 }
                .onChange(of: phase) { if $0 == .background { tracker.stop() } }
            }
        }
    }
}
