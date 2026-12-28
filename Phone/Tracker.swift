import ARKit
import AVFoundation
import CoreBluetooth
import Network
import SwiftUI

final class Tracker: NSObject, ObservableObject, ARSessionDelegate, CBPeripheralManagerDelegate {
    @Published var running = false
    @Published var state = "Готов к запуску"
    @Published var link = ""
    private let session = ARSession()
    private var udp: NWConnection?
    private var radio: CBPeripheralManager?
    private var channel: CBMutableCharacteristic?
    private var subscriber: CBCentral?
    private var sequence: UInt32 = 0
    private var code: UInt32 = 0
    private var last = 0.0
    private var generation = UUID()
    private var serviceID = CBUUID(string: "ED89F222-593C-46DB-A28B-578D8AB7FA60")
    private let valueID = CBUUID(string: "ED89F223-593C-46DB-A28B-578D8AB7FA60")

    func start(_ address: String, _ pin: String, mode: Int, id: UUID) {
        serviceID = CBUUID(nsuuid: id)
        let bluetooth = mode == 2
        guard ARFaceTrackingConfiguration.isSupported,
              AVCaptureDevice.default(.builtInTrueDepthCamera, for: .video, position: .front) != nil else {
            state = "Нужен iPhone с TrueDepth"
            return
        }
        guard let key = UInt32(pin), (100000...999999).contains(key) else {
            state = "Введите шестизначный код с ПК"
            return
        }
        guard mode != 0 || IPv4Address(address) != nil else {
            state = "Проверьте IPv4 компьютера"
            return
        }
        running = true
        state = "Запуск камеры…"
        code = key
        let token = generation
        AVCaptureDevice.requestAccess(for: .video) { allowed in
            DispatchQueue.main.async {
                guard token == self.generation else { return }
                guard allowed else { self.stop("Разрешите камеру в Настройках"); return }
                if mode == 1 {
                    self.usb(id)
                } else if bluetooth {
                    self.link = "Запускаю Bluetooth…"
                    self.radio = CBPeripheralManager(delegate: self, queue: .main)
                } else {
                    let params = NWParameters.udp
                    if mode == 0 { params.requiredInterfaceType = .wifi }
                    let connection = NWConnection(host: NWEndpoint.Host(address), port: 49431, using: params)
                    self.udp = connection
                    connection.stateUpdateHandler = { [weak self] status in
                        guard let self, self.generation == token else { return }
                        switch status {
                        case .ready:
                            self.link = "Жду подтверждения от ПК"
                            self.receiveAck(connection)
                            self.heartbeat(connection, mode)
                        case .waiting(_): self.link = "Проверьте сеть и разрешение локальной сети"
                        case .failed(_): self.link = "Сеть недоступна. Жду Bluetooth"
                        default: break
                        }
                    }
                    connection.start(queue: .main)
                    self.checkRoute(token)
                }
                self.session.delegateQueue = .main
                self.session.delegate = self
                self.session.run(ARFaceTrackingConfiguration(), options: [.resetTracking, .removeExistingAnchors])
            }
        }
    }

    private var usbListener: NWListener?
    private var cable: NWConnection?
    private var sending = false
    private var fallback = false

    private func usb(_ id: UUID) {
        do {
            let parameters = NWParameters.tcp
            parameters.allowLocalEndpointReuse = true
            let listener = try NWListener(using: parameters, on: 49432)
            usbListener = listener
            link = "Подключите кабель и подтвердите доверие ПК"
            listener.stateUpdateHandler = { [weak self] state in
                guard let self, self.usbListener === listener else { return }
                if case .failed = state { self.stop("USB недоступен. Повторите подключение") }
            }
            listener.newConnectionHandler = { [weak self] conn in
                guard let self, self.usbListener === listener, self.cable == nil else { conn.cancel(); return }
                conn.start(queue: .main)
                DispatchQueue.main.asyncAfter(deadline: .now() + 4) { [weak self] in
                    if self?.cable !== conn { conn.cancel() }
                }
                conn.receive(minimumIncompleteLength: 36, maximumLength: 36) { [weak self] data, _, _, error in
                    guard let self, self.usbListener === listener, self.cable == nil,
                          error == nil, data == Data(id.uuidString.lowercased().utf8) else { conn.cancel(); return }
                    self.cable = conn
                    self.sending = false
                    self.link = "USB подключён · жду взгляд"
                    self.readCable(conn)
                }
            }
            listener.start(queue: .main)
        } catch { stop("Не удалось открыть USB") }
    }
    private func readCable(_ conn: NWConnection) {
        conn.receive(minimumIncompleteLength: 4, maximumLength: 4) { [weak self] data, _, done, error in
            guard let self, self.cable === conn else { return }
            if error != nil || done || data != Data("GAZE".utf8) {
                conn.cancel()
                self.cable = nil
                self.link = "Жду повторного подключения USB"
                return
            }
            self.link = "USB · ПК получает координаты"
            self.readCable(conn)
        }
    }
    private func checkRoute(_ token: UUID) {
        DispatchQueue.main.asyncAfter(deadline: .now() + 5) { [weak self] in
            guard let self, self.generation == token, self.udp != nil else { return }
            if ProcessInfo.processInfo.systemUptime - self.lastAck > 4 && self.radio == nil && !self.fallback {
                self.fallback = true
                self.link = "Нет ответа по сети. Пробую Bluetooth"
                self.radio = CBPeripheralManager(delegate: self, queue: .main)
            }
            self.checkRoute(token)
        }
    }
    private var lastAck: TimeInterval = 0
    private var lastGaze: TimeInterval = 0
    private func receiveAck(_ connection: NWConnection) {
        connection.receiveMessage { [weak self] data, _, _, error in
            guard let self, self.udp === connection else { return }
            if error != nil { self.link = "Ошибка связи. Подключитесь заново"; return }
            if let data, data.count == 8, data.prefix(4) == withUnsafeBytes(of: self.code.littleEndian, { Data($0) }) {
                let now = ProcessInfo.processInfo.systemUptime
                if data.suffix(4) == Data("GAZE".utf8) { self.lastGaze = now }
                if data.suffix(4) == Data("PONG".utf8) || data.suffix(4) == Data("GAZE".utf8) { self.lastAck = now }
                self.link = now - self.lastGaze < 2 ? "ПК получает координаты" : "ПК на связи · жду взгляд"
            }
            self.receiveAck(connection)
        }
    }
    private func heartbeat(_ connection: NWConnection, _ mode: Int) {
        guard udp === connection else { return }
        let ping = withUnsafeBytes(of: code.littleEndian) { Data($0) } + Data("PING".utf8)
        connection.send(content: ping, completion: .idempotent)
        DispatchQueue.main.asyncAfter(deadline: .now() + 1) { [weak self] in
            guard let self, self.udp === connection else { return }
            if ProcessInfo.processInfo.systemUptime - self.lastAck > 3 && self.radio == nil {
                self.link = mode == 0 ? "ПК не отвечает. Проверьте Wi-Fi, VPN и доступ к локальной сети." : "ПК не отвечает. Проверьте USB и режим модема."
            }
            self.heartbeat(connection, mode)
        }
    }

    func stop(_ reason: String = "Остановлено") {
        generation = UUID()
        running = false
        session.pause()
        usbListener?.cancel()
        usbListener = nil
        cable?.cancel()
        cable = nil
        fallback = false
        udp?.cancel()
        udp = nil
        lastAck = 0
        lastGaze = 0
        if radio?.state == .poweredOn {
            radio?.stopAdvertising()
            radio?.removeAllServices()
        }
        radio?.delegate = nil
        radio = nil
        channel = nil
        subscriber = nil
        link = ""
        state = reason
    }

    func session(_ session: ARSession, didFailWithError error: Error) { stop(error.localizedDescription) }
    func sessionWasInterrupted(_ session: ARSession) { stop("Камера занята. Повторите запуск") }

    func session(_ session: ARSession, didUpdate frame: ARFrame) {
        guard running, frame.timestamp - last >= 0.029 else { return }
        last = frame.timestamp
        guard let face = frame.anchors.compactMap({ $0 as? ARFaceAnchor }).first, face.isTracked else {
            state = "Посмотрите в сторону экрана"
            return
        }
        guard (face.blendShapes[.eyeBlinkLeft]?.floatValue ?? 0) < 0.55,
              (face.blendShapes[.eyeBlinkRight]?.floatValue ?? 0) < 0.55 else { return }
        let matrix = simd_inverse(frame.camera.transform) * face.transform
        let center = (face.leftEyeTransform.columns.3 + face.rightEyeTransform.columns.3) * Float(0.5)
        let origin = matrix * center
        let target = matrix * SIMD4<Float>(face.lookAtPoint, 1)
        let ray = target - origin
        guard abs(ray.z) > 0.001 else { return }
        // Intersect the binocular ray with the camera plane. Calibration learns screen axes.
        let hit = origin - ray * (origin.z / ray.z)
        let distance = abs(origin.z)
        guard distance.isFinite, distance < 2, abs(hit.x) < 3, abs(hit.y) < 3 else { return }
        let label = "Глаза в кадре · " + String(Int(distance * 100)) + " см"
        if state != label { state = label }
        sequence &+= 1
        let words: [UInt32] = [code, sequence, hit.x.bitPattern, hit.y.bitPattern, distance.bitPattern]
        let packet = words.withUnsafeBytes { Data($0) }
        if let cable, !sending {
            sending = true
            cable.send(content: packet, completion: .contentProcessed { [weak self] error in
                guard let self, self.cable === cable else { return }
                self.sending = false
                if error != nil { cable.cancel(); self.cable = nil; self.link = "Жду USB" }
            })
        }
        udp?.send(content: packet, completion: .idempotent)
        if let channel, let subscriber {
            radio?.updateValue(packet, for: channel, onSubscribedCentrals: [subscriber])
        }
    }

    func peripheralManager(_ peripheral: CBPeripheralManager, didReceiveWrite requests: [CBATTRequest]) {
        guard let request = requests.first else { return }
        if request.central == subscriber && request.value == Data("GAZE".utf8) {
            link = "Bluetooth · ПК получает координаты"
            peripheral.respond(to: request, withResult: .success)
        } else { peripheral.respond(to: request, withResult: .unlikelyError) }
    }
    func peripheralManagerDidUpdateState(_ peripheral: CBPeripheralManager) {
        guard peripheral === radio else { return }
        switch peripheral.state {
        case .poweredOn:
            let service = CBMutableService(type: serviceID, primary: true)
            let value = CBMutableCharacteristic(type: valueID, properties: [.notify, .notifyEncryptionRequired, .write], value: nil, permissions: [.writeEncryptionRequired])
            channel = value
            service.characteristics = [value]
            peripheral.add(service)
        case .unknown, .resetting: break
        default:
            if fallback { link = "Нет ответа. Включите Bluetooth или выберите USB на ПК" }
            else { stop("Проверьте Bluetooth и разрешение приложения") }
        }
    }
    func peripheralManager(_ peripheral: CBPeripheralManager, didAdd service: CBService, error: Error?) {
        guard error == nil else { stop("Ошибка службы Bluetooth"); return }
        peripheral.startAdvertising([CBAdvertisementDataServiceUUIDsKey: [serviceID]])
        link = "Жду подключения Windows"
    }
    func peripheralManagerDidStartAdvertising(_ peripheral: CBPeripheralManager, error: Error?) {
        if error != nil { stop("Не удалось включить передачу") }
    }
    func peripheralManager(_ peripheral: CBPeripheralManager, central: CBCentral, didSubscribeTo characteristic: CBCharacteristic) {
        guard subscriber == nil else { return }
        udp?.cancel()
        udp = nil
        subscriber = central
        link = "Bluetooth подключён · проверьте приём на ПК"
    }
    func peripheralManager(_ peripheral: CBPeripheralManager, central: CBCentral, didUnsubscribeFrom characteristic: CBCharacteristic) {
        if central == subscriber { subscriber = nil; link = "Жду подключения Windows" }
    }
}
