import AVFoundation
import CoreImage
import PhotosUI
import UIKit

/// Scans the code that the PC shows, with the camera or from a photo.
@MainActor
final class Scanner: UIViewController, AVCaptureMetadataOutputObjectsDelegate, PHPickerViewControllerDelegate {
    private let session = AVCaptureSession()
    private let work = DispatchQueue(label: "scanner")
    private var picture: AVCaptureVideoPreviewLayer?
    private let words = UILabel()
    private var done: ((String?) -> Void)?

    /// What the code says, or nil if the parent closed the scanner.
    static func scan() async -> String? {
        #if DEBUG
        if let code = ProcessInfo.processInfo.environment["SCAN_RESULT"] { return code } // The simulator has no camera.
        #endif
        guard let scene = UIApplication.shared.connectedScenes.compactMap({ $0 as? UIWindowScene }).first, var top = scene.keyWindow?.rootViewController else { return nil }
        while let next = top.presentedViewController { top = next }
        return await withCheckedContinuation { answer in
            let scanner = Scanner()
            scanner.done = { answer.resume(returning: $0) }
            scanner.modalPresentationStyle = .fullScreen
            top.present(scanner, animated: true)
        }
    }

    private func finish(_ value: String?) {
        guard let done else { return }
        self.done = nil
        work.async { [session] in session.stopRunning() }
        dismiss(animated: true) { done(value) }
    }

    override func viewDidLoad() {
        super.viewDidLoad()
        view.backgroundColor = .black
        words.text = "Point the camera at the code on the PC."
        words.textColor = .white
        words.font = .preferredFont(forTextStyle: .headline)
        words.adjustsFontForContentSizeCategory = true
        words.textAlignment = .center
        words.numberOfLines = 0
        let photo = button("Use a photo of the code") { [weak self] in self?.choosePhoto() }
        let cancel = button("Cancel") { [weak self] in self?.finish(nil) }
        let bottom = UIStackView(arrangedSubviews: [photo, cancel])
        bottom.axis = .vertical
        bottom.spacing = 12
        for part in [words, bottom] {
            part.translatesAutoresizingMaskIntoConstraints = false
            view.addSubview(part)
            part.leadingAnchor.constraint(equalTo: view.layoutMarginsGuide.leadingAnchor).isActive = true
            part.trailingAnchor.constraint(equalTo: view.layoutMarginsGuide.trailingAnchor).isActive = true
        }
        words.topAnchor.constraint(equalTo: view.safeAreaLayoutGuide.topAnchor, constant: 24).isActive = true
        bottom.bottomAnchor.constraint(equalTo: view.safeAreaLayoutGuide.bottomAnchor, constant: -16).isActive = true
        Task { await startCamera() }
    }

    private func button(_ title: String, _ act: @escaping () -> Void) -> UIButton {
        var look = UIButton.Configuration.gray()
        look.title = title
        look.baseForegroundColor = .white
        look.baseBackgroundColor = UIColor(white: 0.25, alpha: 0.85)
        look.buttonSize = .large
        look.cornerStyle = .large
        return UIButton(configuration: look, primaryAction: UIAction { _ in act() })
    }

    private func startCamera() async {
        guard await AVCaptureDevice.requestAccess(for: .video), let camera = AVCaptureDevice.default(.builtInWideAngleCamera, for: .video, position: .back),
              let input = try? AVCaptureDeviceInput(device: camera), session.canAddInput(input) else {
            words.text = "The camera isn’t available. Allow it for FocusCollie in the iPhone’s Settings, or take a photo of the code and use that."
            return
        }
        let output = AVCaptureMetadataOutput()
        session.addInput(input)
        guard session.canAddOutput(output) else { return }
        session.addOutput(output)
        output.setMetadataObjectsDelegate(self, queue: .main)
        output.metadataObjectTypes = [.qr]
        let layer = AVCaptureVideoPreviewLayer(session: session)
        layer.videoGravity = .resizeAspectFill
        layer.frame = view.bounds
        view.layer.insertSublayer(layer, at: 0)
        picture = layer
        work.async { [session] in session.startRunning() }
    }

    override func viewDidLayoutSubviews() {
        super.viewDidLayoutSubviews()
        picture?.frame = view.bounds
    }

    nonisolated func metadataOutput(_ output: AVCaptureMetadataOutput, didOutput objects: [AVMetadataObject], from connection: AVCaptureConnection) {
        guard let value = objects.lazy.compactMap({ ($0 as? AVMetadataMachineReadableCodeObject)?.stringValue }).first else { return }
        MainActor.assumeIsolated { finish(value) } // The queue given above.
    }

    private func choosePhoto() {
        var settings = PHPickerConfiguration()
        settings.filter = .images
        let picker = PHPickerViewController(configuration: settings)
        picker.delegate = self
        present(picker, animated: true)
    }

    func picker(_ picker: PHPickerViewController, didFinishPicking results: [PHPickerResult]) {
        picker.dismiss(animated: true)
        guard let photo = results.first?.itemProvider, photo.canLoadObject(ofClass: UIImage.self) else { return }
        photo.loadObject(ofClass: UIImage.self) { image, _ in
            let code = (image as? UIImage).flatMap(Self.read)
            Task { @MainActor in
                if let code { self.finish(code) } else { self.words.text = "No code found in that photo. Try a closer one." }
            }
        }
    }

    nonisolated static func read(_ image: UIImage) -> String? {
        guard let picture = CIImage(image: image) else { return nil }
        let reader = CIDetector(ofType: CIDetectorTypeQRCode, context: nil, options: [CIDetectorAccuracy: CIDetectorAccuracyHigh])
        return reader?.features(in: picture).lazy.compactMap { ($0 as? CIQRCodeFeature)?.messageString }.first
    }
}
