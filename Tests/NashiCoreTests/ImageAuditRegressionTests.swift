import XCTest
import CoreGraphics
import ImageIO
@testable import NashiCore

final class ImageAuditRegressionTests: XCTestCase {
    /// Four distinct quadrants catch a reversed rotation that size checks cannot.
    private func quadrants() throws -> CGImage {
        let width = 80, height = 40
        var pixels = [UInt8](repeating: 255, count: width * height * 4)
        for y in 0..<height {
            for x in 0..<width {
                let rgb: [UInt8] = y < height / 2
                    ? (x < width / 2 ? [255, 0, 0] : [0, 255, 0])
                    : (x < width / 2 ? [0, 0, 255] : [255, 255, 0])
                let offset = (y * width + x) * 4
                pixels.replaceSubrange(offset..<(offset + 3), with: rgb)
            }
        }
        let provider = try XCTUnwrap(CGDataProvider(data: Data(pixels) as CFData))
        return try XCTUnwrap(CGImage(width: width, height: height, bitsPerComponent: 8,
                                     bitsPerPixel: 32, bytesPerRow: width * 4,
                                     space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                     bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedLast.rawValue),
                                     provider: provider, decode: nil, shouldInterpolate: false,
                                     intent: .defaultIntent))
    }

    private func pixel(_ image: CGImage, x: Int, y: Int) throws -> [UInt8] {
        let sample = try XCTUnwrap(image.cropping(to: CGRect(x: x, y: y, width: 1, height: 1)))
        var rgba = [UInt8](repeating: 0, count: 4)
        try rgba.withUnsafeMutableBytes { buffer in
            let context = try XCTUnwrap(CGContext(data: buffer.baseAddress, width: 1, height: 1,
                                                bitsPerComponent: 8, bytesPerRow: 4,
                                                space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                                bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
            context.draw(sample, in: CGRect(x: 0, y: 0, width: 1, height: 1))
        }
        return Array(rgba.prefix(3))
    }

    func testEditorQuarterTurnsRotateInTheLabelledDirection() throws {
        let input = try quadrants()
        XCTAssertEqual(try pixel(input, x: 5, y: 5), [255, 0, 0])
        for (angle, topLeft, topRight, bottomLeft, bottomRight) in [
            (90, [0, 0, 255], [255, 0, 0], [255, 255, 0], [0, 255, 0]),
            (-90, [0, 255, 0], [255, 255, 0], [255, 0, 0], [0, 0, 255]),
            (270, [0, 255, 0], [255, 255, 0], [255, 0, 0], [0, 0, 255])
        ] {
            var options = OperationOptions(); options.rotation = angle
            let output = try ImageEngine.editedImage(input, options: options)
            XCTAssertEqual(output.width, 40)
            XCTAssertEqual(output.height, 80)
            XCTAssertEqual(try pixel(output, x: 5, y: 5), topLeft.map(UInt8.init), "\(angle)°")
            XCTAssertEqual(try pixel(output, x: 35, y: 5), topRight.map(UInt8.init), "\(angle)°")
            XCTAssertEqual(try pixel(output, x: 5, y: 75), bottomLeft.map(UInt8.init), "\(angle)°")
            XCTAssertEqual(try pixel(output, x: 35, y: 75), bottomRight.map(UInt8.init), "\(angle)°")
        }
    }

    func testArbitraryPositiveAngleUsesTheSameClockwiseConvention() throws {
        var options = OperationOptions(); options.rotation = 45
        let output = try ImageEngine.editedImage(quadrants(), options: options)
        let center = (Double(output.width) / 2, Double(output.height) / 2)
        let c = sqrt(0.5)
        // Centers of the four source quadrants after a clockwise screen rotation.
        for (x, y, expected) in [(20.0, 10.0, [255, 0, 0]), (60, 10, [0, 255, 0]),
                                 (20, 30, [0, 0, 255]), (60, 30, [255, 255, 0])] {
            let dx = x - 40, dy = y - 20
            let actual = try pixel(output, x: Int(center.0 + c * dx - c * dy),
                                   y: Int(center.1 + c * dx + c * dy))
            XCTAssertEqual(actual, expected.map(UInt8.init))
        }
    }

    /// Display P3 red lies outside sRGB; an sRGB canvas would clip it to P3 [234, 51, 35].
    func testImageToolsKeepDisplayP3ColorsInsteadOfClippingToSRGB() throws {
        let p3 = try XCTUnwrap(CGColorSpace(name: CGColorSpace.displayP3))
        let source = try XCTUnwrap(CGContext(data: nil, width: 40, height: 40, bitsPerComponent: 8, bytesPerRow: 0,
                                             space: p3, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
        source.setFillColor(try XCTUnwrap(CGColor(colorSpace: p3, components: [1, 0, 0, 1])))
        source.fill(CGRect(x: 0, y: 0, width: 40, height: 40))
        let input = try XCTUnwrap(source.makeImage())
        var options = OperationOptions()
        options.redactions = [EditRect(x: 0, y: 0, width: 2, height: 2)]; options.redactionMode = "black"
        var mark = ImageAnnotation(kind: .rectangle, rect: EditRect(x: 0, y: 0, width: 3, height: 3)); mark.color = "#000000"
        options.imageAnnotations = [mark]
        var frame = ImageFrameOptions(); frame.padding = 2; frame.shadowRadius = 0; frame.cornerRadius = 0
        options.imageFrame = frame
        var rotated = options; rotated.rotation = 90
        for (name, output) in [("edit", try ImageEngine.editedImage(input, options: rotated)),
                               ("resize", try ImageEngine.resized(input, width: 30, height: 30)),
                               ("redact", try ImageEngine.redactedImage(input, options: options)),
                               ("annotate", try ImageEngine.annotatedImage(input, options: options)),
                               ("frame", try ImageEngine.framedImage(input, options: options))] {
            XCTAssertEqual(output.colorSpace?.name, CGColorSpace.displayP3, name)
            var rgba = [UInt8](repeating: 0, count: 4)
            let context = try XCTUnwrap(CGContext(data: &rgba, width: 1, height: 1, bitsPerComponent: 8, bytesPerRow: 4,
                                                  space: p3, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
            context.draw(output, in: CGRect(x: -(output.width / 2), y: -(output.height / 2), width: output.width, height: output.height))
            XCTAssertEqual(rgba, [255, 0, 0, 255], name)
        }
    }

    private func image(_ space: CGColorSpace, components: [CGFloat], size: Int = 40) throws -> CGImage {
        let source = try XCTUnwrap(CGContext(data: nil, width: size, height: size, bitsPerComponent: 8, bytesPerRow: 0,
                                             space: space, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
        source.setFillColor(try XCTUnwrap(CGColor(colorSpace: space, components: components)))
        source.fill(CGRect(x: 0, y: 0, width: size, height: size))
        return try XCTUnwrap(source.makeImage())
    }

    /// Every pixel of `image` as 8-bit RGBA in `space`.
    private func rgba(_ image: CGImage, in space: CGColorSpace) throws -> [UInt8] {
        var bytes = [UInt8](repeating: 0, count: image.width * image.height * 4)
        try bytes.withUnsafeMutableBytes { buffer in
            let context = try XCTUnwrap(CGContext(data: buffer.baseAddress, width: image.width, height: image.height,
                                                  bitsPerComponent: 8, bytesPerRow: image.width * 4, space: space,
                                                  bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
            context.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
        }
        return bytes
    }

    private func everyTool(_ input: CGImage) throws -> [(String, CGImage)] {
        var options = OperationOptions()
        options.redactions = [EditRect(x: 0, y: 0, width: 2, height: 2)]; options.redactionMode = "black"
        var mark = ImageAnnotation(kind: .rectangle, rect: EditRect(x: 0, y: 0, width: 3, height: 3)); mark.color = "#000000"
        options.imageAnnotations = [mark]
        var frame = ImageFrameOptions(); frame.padding = 2; frame.shadowRadius = 0; frame.cornerRadius = 0
        options.imageFrame = frame
        var rotated = options; rotated.rotation = 90
        return [("edit", try ImageEngine.editedImage(input, options: rotated)),
                ("resize", try ImageEngine.resized(input, width: input.width, height: input.height)),
                ("redact", try ImageEngine.redactedImage(input, options: options)),
                ("annotate", try ImageEngine.annotatedImage(input, options: options)),
                ("frame", try ImageEngine.framedImage(input, options: options))]
    }

    /// The canvases are 8-bit. A linear canvas keeps about 4 of a dark ramp's levels where sRGB keeps about 26,
    /// and PQ, HLG or unnamed spaces gain nothing there either, so all of them render in sRGB as before.
    func testLinearHDRAndUnnamedSourcesStillRenderInSRGB() throws {
        let width = 256, height = 4
        var samples = [UInt16](repeating: 0, count: width * height * 4)
        for y in 0..<height {
            for x in 0..<width {
                let level = UInt16(x * 655 / (width - 1)), offset = (y * width + x) * 4
                samples.replaceSubrange(offset..<(offset + 4), with: [level, level, level, 65535])
            }
        }
        let provider = try XCTUnwrap(CGDataProvider(data: Data(bytes: samples, count: samples.count * 2) as CFData))
        let linear = try XCTUnwrap(CGColorSpace(name: CGColorSpace.linearSRGB))
        let ramp = try XCTUnwrap(CGImage(width: width, height: height, bitsPerComponent: 16, bitsPerPixel: 64,
                                         bytesPerRow: width * 8, space: linear,
                                         bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedLast.rawValue | CGBitmapInfo.byteOrder16Little.rawValue),
                                         provider: provider, decode: nil, shouldInterpolate: false, intent: .defaultIntent))
        let sRGB = try XCTUnwrap(CGColorSpace(name: CGColorSpace.sRGB))
        for (name, output) in try everyTool(ramp) {
            XCTAssertEqual(output.colorSpace?.name, CGColorSpace.sRGB, name)
            let levels = Set(try rgba(output, in: sRGB).enumerated().filter { $0.offset % 4 == 0 }.map(\.element))
            XCTAssertGreaterThan(levels.count, 20, name)
        }
        let unnamed = try XCTUnwrap(CGColorSpace(calibratedRGBWhitePoint: [0.9505, 1, 1.089], blackPoint: nil, gamma: [1.8, 1.8, 1.8],
                                                 matrix: [0.4124, 0.2126, 0.0193, 0.3576, 0.7152, 0.1192, 0.1805, 0.0722, 0.9505]))
        XCTAssertNil(unnamed.name)
        for space in [try XCTUnwrap(CGColorSpace(name: CGColorSpace.itur_2100_PQ)), try XCTUnwrap(CGColorSpace(name: CGColorSpace.itur_2100_HLG)), unnamed] {
            let input = try image(space, components: [0.5, 0.25, 0.75, 1])
            for (name, output) in try everyTool(input) {
                XCTAssertEqual(output.colorSpace?.name, CGColorSpace.sRGB, "\(name) \(String(describing: space.name))")
            }
        }
        let adobe = try XCTUnwrap(CGColorSpace(name: CGColorSpace.adobeRGB1998))
        for (name, output) in try everyTool(try image(adobe, components: [0, 1, 0, 1])) {
            XCTAssertEqual(output.colorSpace?.name, CGColorSpace.adobeRGB1998, name)
        }
    }

    /// The blurred background image is drawn onto the P3 canvas; rendered in sRGB it would arrive clipped.
    func testFrameBlurredBackdropKeepsDisplayP3Colors() throws {
        let p3 = try XCTUnwrap(CGColorSpace(name: CGColorSpace.displayP3))
        let directory = try OutputFiles.temporaryDirectory(); defer { try? FileManager.default.removeItem(at: directory) }
        let background = directory.appendingPathComponent("Background.png")
        try ImageEngine.write(try image(p3, components: [1, 0, 0, 1]), to: background)
        var frame = ImageFrameOptions(); frame.backdrop = .image; frame.backgroundImage = background; frame.backgroundBlur = 4
        frame.padding = 10; frame.shadowRadius = 0; frame.cornerRadius = 0
        var options = OperationOptions(); options.imageFrame = frame
        let output = try ImageEngine.framedImage(try image(p3, components: [0, 0, 1, 1], size: 20), options: options)
        XCTAssertEqual(output.colorSpace?.name, CGColorSpace.displayP3)
        XCTAssertEqual(Array(try rgba(output, in: p3).prefix(4)), [255, 0, 0, 255])
    }

    /// FFmpeg's WebP drops the ICC profile, so the file must carry the colors as sRGB.
    func testDisplayP3SourceSavedAsWebPKeepsItsColors() throws {
        try XCTSkipIf((CGImageDestinationCopyTypeIdentifiers() as! [String]).contains("org.webmproject.webp"), "ImageIO encodes WebP here; the FFmpeg fallback is not used.")
        let p3 = try XCTUnwrap(CGColorSpace(name: CGColorSpace.displayP3)), sRGB = try XCTUnwrap(CGColorSpace(name: CGColorSpace.sRGB))
        let input = try image(p3, components: [0.8, 0.3, 0.2, 1], size: 16)
        let expected = Array(try rgba(input, in: sRGB).prefix(3))
        let directory = try OutputFiles.temporaryDirectory(); defer { try? FileManager.default.removeItem(at: directory) }
        let output = directory.appendingPathComponent("Photo.webp")
        try ImageEngine.write(input, to: output, quality: 1)
        let actual = Array(try rgba(try ImageEngine.load(output), in: sRGB).prefix(3))
        for (a, e) in zip(actual, expected) { XCTAssertLessThanOrEqual(abs(Int(a) - Int(e)), 3, "\(actual) vs \(expected)") }
    }
}
