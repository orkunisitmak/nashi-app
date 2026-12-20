import XCTest
import AppKit
import PDFKit
@testable import NashiCore

/// Stamps (approval marks, pasted signatures) and ink (handwriting) are
/// annotations, not placed images. Editable Word/Pages must still show them as
/// pictures, as the preserved page picture does, without copying the page
/// content beneath them into the picture or the picture into placed images.
final class PDFAnnotationPicturesTests: XCTestCase {
    private var root: URL!
    override func setUpWithError() throws { root = try OutputFiles.temporaryDirectory() }
    override func tearDownWithError() throws { try? FileManager.default.removeItem(at: root) }

    func testStampsAndInkBecomePicturesInEditableWord() throws {
        let plain = try images(try pdf(stamp: "260 40 360 90")).pictures
        XCTAssertEqual(plain.count, 1)
        XCTAssertTrue(plain.contains { $0.width == 100 && $0.height == 50 && pixels($0, .blue) == 5000 }, "The stamp picture is its whole blue appearance")
        // A /Rotate 90 page is laid out as displayed: the stamp turns with it.
        let signed = try images(try pdf(media: "50 40 450 340", stamp: "310 80 410 130", rotate: 90, ink: true)).pictures
        XCTAssertEqual(signed.count, 2)
        XCTAssertTrue(signed.contains { $0.width == 50 && $0.height == 100 && pixels($0, .blue) == 5000 }, "The stamp picture turns with the page")
        XCTAssertGreaterThan(signed.map { pixels($0, .red) }.reduce(0, +), 300, "The red ink signature is pictured")
        XCTAssertTrue(try images(try pdf(stamp: "260 40 360 90", flags: 2)).pictures.isEmpty, "A hidden stamp is not shown")
    }

    func testTextUnderAStampStaysOutOfItsPicture() throws {
        // An outlined stamp over the signed line: the line shows through the stamp in viewers.
        let output = try images(try pdf(stamp: "15 240 115 290", appearance: "0 0 1 RG 4 w 2 2 96 46 re S"))
        let stamp = try XCTUnwrap(output.pictures.first)
        XCTAssertEqual(output.pictures.count, 1)
        XCTAssertGreaterThan(pixels(stamp, .blue), 500, "The stamp outline is pictured")
        XCTAssertEqual(pixels(stamp, .dark), 0, "The text beneath the stamp is not baked into its picture")
        XCTAssertTrue(output.text.contains("Agreed and signed:"), "The text beneath the stamp stays editable")
    }

    func testStampOverAPlacedImageIsNotBakedIntoIt() throws {
        let pictures = try images(try pdf(stamp: "200 100 300 150", placedImage: "100 0 0 100 150 60")).pictures
        XCTAssertEqual(pictures.count, 2)
        let image = try XCTUnwrap(pictures.first { pixels($0, .green) > 0 })
        XCTAssertEqual(pixels(image, .green), 10000, "The placed image keeps all of its own pixels")
        XCTAssertEqual(pixels(image, .blue), 0, "The overlapping stamp is not drawn into the placed image")
        XCTAssertTrue(pictures.contains { pixels($0, .blue) == 5000 && pixels($0, .green) == 0 }, "The stamp is its own picture")
    }

    private func images(_ input: URL) throws -> (pictures: [CGImage], text: String) {
        let work = root.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: work, withIntermediateDirectories: true)
        var options = OperationOptions(); options.dpi = 72
        let xml = try XMLDocument(xmlString: String(contentsOf: PDFOfficeCodec.prepare(input, to: "docx", at: work, options: options, token: .init()), encoding: .utf8))
        let pictures = try xml.nodes(forXPath: "//*[local-name()='binary-data']").compactMap { node in
            node.stringValue.flatMap { Data(base64Encoded: $0) }.flatMap { NSBitmapImageRep(data: $0)?.cgImage }
        }
        let text = try xml.nodes(forXPath: "//*[local-name()='p']").map { $0.stringValue ?? "" }.filter { $0.count < 200 }.joined()
        return (pictures, text)
    }

    private enum Color { case red, green, blue, dark }

    private func pixels(_ image: CGImage, _ color: Color) -> Int {
        var bytes = [UInt8](repeating: 0, count: image.width * image.height * 4)
        CGContext(data: &bytes, width: image.width, height: image.height, bitsPerComponent: 8, bytesPerRow: image.width * 4, space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
        var total = 0
        for i in stride(from: 0, to: bytes.count, by: 4) where bytes[i + 3] > 128 {
            let (r, g, b) = (Int(bytes[i]), Int(bytes[i + 1]), Int(bytes[i + 2]))
            switch color {
            case .red: if r > 180 && g < 80 && b < 80 { total += 1 }
            case .green: if g > 180 && r < 80 && b < 80 { total += 1 }
            case .blue: if b > 180 && r < 80 && g < 80 { total += 1 }
            case .dark: if r < 80 && g < 80 && b < 80 { total += 1 }
            }
        }
        return total
    }

    private func pdf(media: String = "0 0 400 300", stamp: String, appearance: String = "0 0 1 rg 0 0 100 50 re f", flags: Int = 4, rotate: Int = 0, ink: Bool = false, placedImage: String? = nil) throws -> URL {
        let origin = media.split(separator: " ").prefix(2).compactMap { Double($0) }
        let text = "BT /F1 14 Tf \(origin[0] + 20) \(origin[1] + 250) Td (Agreed and signed:) Tj ET" + (placedImage.map { "\nq \($0) cm /Im1 Do Q" } ?? "")
        let green = "00FF00>"
        let objects = [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /Rotate \(rotate) /MediaBox [\(media)] /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> /XObject << /Im1 7 0 R >> >> /Contents 4 0 R /Annots [5 0 R] >>",
            "<< /Length \(text.utf8.count) >>\nstream\n\(text)\nendstream",
            "<< /Type /Annot /Subtype /Stamp /Rect [\(stamp)] /F \(flags) /AP << /N 6 0 R >> >>",
            "<< /Type /XObject /Subtype /Form /FormType 1 /BBox [0 0 100 50] /Resources << >> /Length \(appearance.utf8.count) >>\nstream\n\(appearance)\nendstream",
            "<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode /Length \(green.utf8.count) >>\nstream\n\(green)\nendstream",
        ]
        var data = Data("%PDF-1.4\n".utf8), offsets: [Int] = []
        for (index, object) in objects.enumerated() { offsets.append(data.count); data += Data("\(index + 1) 0 obj\n\(object)\nendobj\n".utf8) }
        let xref = data.count
        data += Data("xref\n0 \(objects.count + 1)\n0000000000 65535 f \n".utf8)
        for offset in offsets { data += Data(String(format: "%010d 00000 n \n", offset).utf8) }
        data += Data("trailer\n<< /Size \(objects.count + 1) /Root 1 0 R >>\nstartxref\n\(xref)\n%%EOF\n".utf8)
        let source = root.appendingPathComponent(UUID().uuidString + ".pdf")
        try data.write(to: source)
        guard ink else { return source }
        let document = try XCTUnwrap(PDFDocument(url: source)), page = try XCTUnwrap(document.page(at: 0))
        let signature = PDFAnnotation(bounds: CGRect(x: origin[0] + 40, y: origin[1] + 150, width: 200, height: 80), forType: .ink, withProperties: nil)
        let path = NSBezierPath(); path.move(to: CGPoint(x: 10, y: 10)); path.curve(to: CGPoint(x: 190, y: 60), controlPoint1: CGPoint(x: 60, y: 90), controlPoint2: CGPoint(x: 120, y: -20))
        signature.add(path); signature.color = .red; let border = PDFBorder(); border.lineWidth = 4; signature.border = border
        page.addAnnotation(signature)
        let input = root.appendingPathComponent(UUID().uuidString + ".pdf")
        XCTAssertTrue(document.write(to: input))
        return input
    }
}
