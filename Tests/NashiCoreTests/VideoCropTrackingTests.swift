import CoreGraphics
import Foundation
import XCTest
@testable import NashiCore

final class VideoCropTrackingTests: XCTestCase {
    func testCropOriginHeadCenterAndUpperThird() {
        let centered = VideoCropTracker.cropOrigin(
            targetNormalizedX: 0.75,
            targetNormalizedMidY: 0.50,
            targetNormalizedTopY: 0.40,
            videoWidth: 1920,
            videoHeight: 1080,
            cropWidth: 608,
            cropHeight: 1080,
            mode: .head,
            anchor: .center
        )
        // Target X is 1440; crop origin X should be 1440 - 304 = 1136.
        XCTAssertEqual(centered.x, 1136, accuracy: 0.5)
        XCTAssertEqual(centered.y, 0, accuracy: 0.5)

        let upperThird = VideoCropTracker.cropOrigin(
            targetNormalizedX: 0.50,
            targetNormalizedMidY: 0.50,
            targetNormalizedTopY: 0.40,
            videoWidth: 1920,
            videoHeight: 1080,
            cropWidth: 608,
            cropHeight: 600,
            mode: .head,
            anchor: .upperThird
        )
        // Head at y=540 placed at 33% of 600px crop height -> y = 540 - 198 = 342.
        XCTAssertEqual(upperThird.x, 960 - 304, accuracy: 0.5)
        XCTAssertEqual(upperThird.y, 342, accuracy: 0.5)
    }

    func testSmoothSamplesClampsSuppressesJitterAndSnapsCuts() {
        let raw: [(time: Double, point: CGPoint?)] = [
            (0.0, CGPoint(x: 200, y: 0)),
            (0.25, CGPoint(x: 203, y: 0)), // within deadzone -> stays 200
            (0.5, nil),                     // gap -> holds 200
            (0.75, CGPoint(x: 320, y: 0)),  // smooth pan
            (1.0, CGPoint(x: 1100, y: 0)),  // big jump >= cut threshold -> snaps
            (1.25, CGPoint(x: 2500, y: 0))  // out of bounds -> clamped to maxX
        ]

        let smoothed = VideoCropTracker.smoothSamples(
            raw,
            initialOrigin: .zero,
            maxX: 1312,
            maxY: 0,
            frameReferenceSize: 1080
        )

        XCTAssertEqual(smoothed.count, 6)
        XCTAssertEqual(smoothed[0].x, 200)
        XCTAssertEqual(smoothed[1].x, 200)
        XCTAssertEqual(smoothed[2].x, 200)
        XCTAssertGreaterThan(smoothed[3].x, 200)
        XCTAssertLessThan(smoothed[3].x, 320)
        XCTAssertEqual(smoothed[4].x, 1100)
        XCTAssertEqual(smoothed[5].x, 1312)
    }

    func testSendcmdContentsAndFFmpegFilterEscaping() {
        let samples = [
            CropTrackSample(time: 0.0, x: 400, y: 0),
            CropTrackSample(time: 0.25, x: 400, y: 0), // unchanged -> deduplicated
            CropTrackSample(time: 0.5, x: 440, y: 0)
        ]
        let script = VideoCropTracker.sendcmdContents(for: samples)
        XCTAssertEqual(
            script,
            """
            0.000 [enter] crop@nashi_crop x 400;
            0.000 [enter] crop@nashi_crop y 0;
            0.500 [enter] crop@nashi_crop x 440;

            """
        )

        let escaped = VideoCropTracker.escapeFFmpegFilterPath("/tmp/a:b'c,d[e];f.cmd")
        XCTAssertEqual(escaped, "/tmp/a\\:b\\'c\\,d\\[e\\]\\;f.cmd")
    }

    func testInterpolateSamplesProducesIntegerCoordinatesInRange() {
        let sparse = [
            CropTrackSample(time: 0.0, x: 100, y: 0),
            CropTrackSample(time: 0.4, x: 200, y: 0)
        ]
        let dense = VideoCropTracker.interpolateSamples(sparse, maxX: 1312, maxY: 0, stepSeconds: 0.1)
        XCTAssertGreaterThanOrEqual(dense.count, 4)
        for sample in dense {
            XCTAssertEqual(sample.x, sample.x.rounded())
            XCTAssertGreaterThanOrEqual(sample.x, 100)
            XCTAssertLessThanOrEqual(sample.x, 200)
        }
    }

    func testFFmpegSendcmdDynamicCropEndToEnd() throws {
        let tempDir = try OutputFiles.temporaryDirectory()
        defer { try? FileManager.default.removeItem(at: tempDir) }

        let input = tempDir.appendingPathComponent("input.mp4")
        let output = tempDir.appendingPathComponent("output.mp4")
        let cmdURL = tempDir.appendingPathComponent("crop-track.cmd")

        // Generate a 1s 640x360 test video.
        let ffmpeg = try Dependencies.executable("ffmpeg")
        _ = try ProcessRunner.run(ffmpeg, [
            "-y", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=15:duration=1",
            "-pix_fmt", "yuv420p", "-c:v", "libx264", "-preset", "ultrafast",
            input.path
        ])

        let samples = VideoCropTracker.interpolateSamples([
            CropTrackSample(time: 0.0, x: 0, y: 0),
            CropTrackSample(time: 0.5, x: 100, y: 0),
            CropTrackSample(time: 1.0, x: 200, y: 0)
        ], maxX: 438, maxY: 0)
        try VideoCropTracker.sendcmdContents(for: samples).write(to: cmdURL, atomically: true, encoding: .utf8)

        let escaped = VideoCropTracker.escapeFFmpegFilterPath(cmdURL.path)
        let filter = "sendcmd=f=\(escaped),crop@nashi_crop=202:360:0:0:exact=1,pad=ceil(iw/2)*2:ceil(ih/2)*2"
        _ = try ProcessRunner.run(ffmpeg, [
            "-y", "-i", input.path, "-vf", filter,
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p",
            output.path
        ])

        let info = try MediaEngine.inspect(output)
        XCTAssertEqual(info.video?.width, 202)
        XCTAssertEqual(info.video?.height, 360)
    }
}
