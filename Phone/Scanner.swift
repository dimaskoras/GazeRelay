import SwiftUI
import AVFoundation
import Network

struct Pairing {
    let id: UUID
    let mode: Int
    let address: String
    let code: String

    init?(_ text: String) {
        let parts = text.components(separatedBy: "|")
        guard parts.count == 5, let uuid = UUID(uuidString: parts[4]), parts[0] == "GR2",
              let kind = Int(parts[1]), (0...2).contains(kind),
              let pin = UInt32(parts[3]), (100000...999999).contains(pin) else { return nil }
        if kind == 0 {
            guard let ip = IPv4Address(parts[2]) else { return nil }
            let bytes = Array(ip.rawValue)
            guard bytes[0] == 10 || (bytes[0] == 192 && bytes[1] == 168)
                    || (bytes[0] == 172 && (16...31).contains(bytes[1]))
                    || (bytes[0] == 169 && bytes[1] == 254) else { return nil }
        }
        id = uuid
        mode = kind
        code = parts[3]
        address = parts[2]
    }
}

struct Scanner: UIViewControllerRepresentable {
    let result: (Pairing) -> Void
    func makeUIViewController(context: Context) -> Reader {
        let reader = Reader()
        reader.result = result
        return reader
    }
    func updateUIViewController(_ vc: Reader, context: Context) {}
}

final class Reader: UIViewController, AVCaptureMetadataOutputObjectsDelegate {
    var result: ((Pairing) -> Void)?
    private let capture = AVCaptureSession()
    private let queue = DispatchQueue(label: "GazeRelay.scanner")
    private lazy var preview = AVCaptureVideoPreviewLayer(session: capture)
    private let note = UILabel()
    private var finished = false

    override func viewDidLoad() {
        super.viewDidLoad()
        view.backgroundColor = .black
        preview.videoGravity = .resizeAspectFill
        view.layer.addSublayer(preview)
        note.textColor = .white
        note.backgroundColor = UIColor.black.withAlphaComponent(0.72)
        note.textAlignment = .center
        note.font = .preferredFont(forTextStyle: .headline)
        note.numberOfLines = 0
        note.text = "Наведите камеру на QR-код GazeRelay"
        note.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(note)
        NSLayoutConstraint.activate([
            note.leadingAnchor.constraint(equalTo: view.leadingAnchor),
            note.trailingAnchor.constraint(equalTo: view.trailingAnchor),
            note.bottomAnchor.constraint(equalTo: view.safeAreaLayoutGuide.bottomAnchor),
            note.heightAnchor.constraint(greaterThanOrEqualToConstant: 76)
        ])
        AVCaptureDevice.requestAccess(for: .video) { [weak self] granted in
            DispatchQueue.main.async {
                guard let self, !self.finished else { return }
                guard granted, let cam = AVCaptureDevice.default(.builtInWideAngleCamera, for: .video, position: .back),
                      let input = try? AVCaptureDeviceInput(device: cam), self.capture.canAddInput(input) else {
                    self.note.text = "Разрешите доступ к камере в Настройках"
                    return
                }
                self.capture.addInput(input)
                let output = AVCaptureMetadataOutput()
                guard self.capture.canAddOutput(output) else { self.note.text = "Камера недоступна"; return }
                self.capture.addOutput(output)
                output.setMetadataObjectsDelegate(self, queue: .main)
                output.metadataObjectTypes = [.qr]
                let session = self.capture
                self.queue.async { session.startRunning() }
            }
        }
    }
    override func viewDidLayoutSubviews() {
        super.viewDidLayoutSubviews()
        preview.frame = view.bounds
    }
    override func viewDidDisappear(_ animated: Bool) {
        super.viewDidDisappear(animated)
        finished = true
        let session = capture
        queue.async { session.stopRunning() }
    }
    func metadataOutput(_ output: AVCaptureMetadataOutput, didOutput objects: [AVMetadataObject], from connection: AVCaptureConnection) {
        guard !finished, let text = (objects.first as? AVMetadataMachineReadableCodeObject)?.stringValue else { return }
        guard let pairing = Pairing(text) else { note.text = "Нужен QR-код из окна GazeRelay"; return }
        finished = true
        let session = capture
        queue.async {
            session.stopRunning()
            DispatchQueue.main.async { self.result?(pairing) }
        }
    }
}
