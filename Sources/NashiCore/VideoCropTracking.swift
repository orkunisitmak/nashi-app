import AVFoundation
import CoreGraphics
import Foundation
import Vision

/// A single timestamped top-left crop origin in source video pixel coordinates.
public struct CropTrackSample: Sendable, Equatable {
    public let time: Double
    public let x: Double
    public let y: Double

    public init(time: Double, x: Double, y: Double) {
        self.time = time
        self.x = x
        self.y = y
    }
}

/// Detects a head/face or person across video frames using Apple Vision and produces
/// a smoothed crop-origin timeline that can be fed to FFmpeg via `sendcmd`.
public enum VideoCropTracker {
    /// Computes smoothed top-left crop positions for a video so the chosen subject stays framed.
    /// Returns an empty array if no subject is detected in any sampled frame (caller should fall back to static crop).
    public static func analyze(
        input: URL,
        duration: Double,
        videoWidth: Int,
        videoHeight: Int,
        cropWidth: Int,
        cropHeight: Int,
        initialOrigin: CGPoint,
        mode: VideoCropTrackingMode,
        anchor: VideoCropFocusAnchor,
        smooth: Bool = true,
        token: CancellationToken = .init(),
        progress: @escaping ProgressHandler = { _, _ in }
    ) throws -> [CropTrackSample] {
        guard mode != .off else { return [] }
        guard duration.isFinite, duration > 0, videoWidth > 0, videoHeight > 0 else { return [] }

        let maxX = Double(max(0, videoWidth - cropWidth))
        let maxY = Double(max(0, videoHeight - cropHeight))
        // Nothing to pan if the crop already covers the entire video frame.
        if maxX < 1 && maxY < 1 { return [] }

        let asset = AVURLAsset(url: input)
        let generator = AVAssetImageGenerator(asset: asset)
        generator.appliesPreferredTrackTransform = true
        generator.maximumSize = CGSize(width: 960, height: 960)
        generator.requestedTimeToleranceBefore = CMTime(seconds: 0.15, preferredTimescale: 600)
        generator.requestedTimeToleranceAfter = CMTime(seconds: 0.15, preferredTimescale: 600)

        let sampleInterval = max(0.2, duration / 300.0)
        var times: [Double] = []
        var t = 0.0
        while t < duration {
            times.append(t)
            t += sampleInterval
        }
        if let last = times.last, duration - last > 0.05 {
            times.append(max(0, duration - 0.05))
        } else if times.isEmpty {
            times.append(0)
        }

        var rawSamples: [(time: Double, point: CGPoint?)] = []
        rawSamples.reserveCapacity(times.count)
        var previousNormalizedCenter: CGPoint?
        var detectionCount = 0

        for (index, timestamp) in times.enumerated() {
            try token.check()
            let fraction = Double(index) / Double(max(1, times.count))
            progress(fraction, mode == .head ? "Tracking head…" : "Tracking person…")

            let cmTime = CMTime(seconds: timestamp, preferredTimescale: 600)
            guard let image = try? generator.copyCGImage(at: cmTime, actualTime: nil) else {
                rawSamples.append((timestamp, nil))
                continue
            }

            let box = detectSubject(
                in: image,
                mode: mode,
                previousCenter: previousNormalizedCenter
            )
            if let box {
                detectionCount += 1
                // Vision bounding boxes use normalized bottom-left origin.
                let midX = box.midX
                let topY = 1.0 - box.maxY
                let midY = 1.0 - box.midY
                previousNormalizedCenter = CGPoint(x: midX, y: midY)

                let origin = cropOrigin(
                    targetNormalizedX: midX,
                    targetNormalizedMidY: midY,
                    targetNormalizedTopY: topY,
                    videoWidth: Double(videoWidth),
                    videoHeight: Double(videoHeight),
                    cropWidth: Double(cropWidth),
                    cropHeight: Double(cropHeight),
                    mode: mode,
                    anchor: anchor
                )
                rawSamples.append((timestamp, origin))
            } else {
                rawSamples.append((timestamp, nil))
            }
        }

        progress(1.0, mode == .head ? "Tracking head…" : "Tracking person…")
        guard detectionCount > 0 else { return [] }

        return smoothSamples(
            rawSamples,
            initialOrigin: initialOrigin,
            maxX: maxX,
            maxY: maxY,
            frameReferenceSize: Double(min(videoWidth, videoHeight)),
            smoothingAlpha: smooth ? 0.28 : 1.0,
            deadzoneRatio: smooth ? 0.015 : 0.0
        )
    }

    /// Pure helper that converts a normalized top-left-based target box into a clamped crop origin.
    public static func cropOrigin(
        targetNormalizedX: Double,
        targetNormalizedMidY: Double,
        targetNormalizedTopY: Double,
        videoWidth: Double,
        videoHeight: Double,
        cropWidth: Double,
        cropHeight: Double,
        mode: VideoCropTrackingMode,
        anchor: VideoCropFocusAnchor
    ) -> CGPoint {
        let maxX = max(0, videoWidth - cropWidth)
        let maxY = max(0, videoHeight - cropHeight)
        let targetX = targetNormalizedX * videoWidth
        let rawX = targetX - cropWidth / 2.0

        let rawY: Double
        switch anchor {
        case .center:
            let targetY = targetNormalizedMidY * videoHeight
            rawY = targetY - cropHeight / 2.0
        case .upperThird:
            switch mode {
            case .head:
                // Place head center around the upper rule-of-thirds line (~33% from top).
                let targetY = targetNormalizedMidY * videoHeight
                rawY = targetY - cropHeight * 0.33
            case .person, .off:
                // Favor upper framing so the person's head stays well inside the vertical frame.
                let targetTopY = targetNormalizedTopY * videoHeight
                rawY = targetTopY - cropHeight * 0.12
            }
        }

        return CGPoint(
            x: min(max(0, rawX), maxX),
            y: min(max(0, rawY), maxY)
        )
    }

    /// Pure helper that fills gaps, suppresses micro-jitter, snaps on large scene cuts,
    /// and applies critically-damped spring / ease-in-out smoothing for a cinematic gimbal pan.
    public static func smoothSamples(
        _ rawSamples: [(time: Double, point: CGPoint?)],
        initialOrigin: CGPoint,
        maxX: Double,
        maxY: Double,
        frameReferenceSize: Double,
        smoothingAlpha: Double = 0.28,
        deadzoneRatio: Double = 0.015,
        cutJumpRatio: Double = 0.35
    ) -> [CropTrackSample] {
        guard !rawSamples.isEmpty else { return [] }

        let clampX: (Double) -> Double = { min(max(0, $0), max(0, maxX)) }
        let clampY: (Double) -> Double = { min(max(0, $0), max(0, maxY)) }

        let firstDetected = rawSamples.compactMap(\.point).first ?? initialOrigin
        let deadzone = max(4.0, frameReferenceSize * deadzoneRatio)
        let cutThreshold = max(40.0, frameReferenceSize * cutJumpRatio)
        let cinematic = smoothingAlpha < 0.99

        // Build gap-filled target sequence.
        var targets: [(time: Double, x: Double, y: Double)] = []
        targets.reserveCapacity(rawSamples.count)
        var lastX = clampX(firstDetected.x)
        var lastY = clampY(firstDetected.y)
        for entry in rawSamples {
            if let detected = entry.point {
                lastX = clampX(detected.x)
                lastY = clampY(detected.y)
            }
            targets.append((max(0, entry.time), lastX, lastY))
        }

        if !cinematic {
            return targets.map {
                CropTrackSample(
                    time: $0.time,
                    x: pixelRounded($0.x, limit: maxX),
                    y: pixelRounded($0.y, limit: maxY)
                )
            }
        }

        // Critically-damped spring (ease-in acceleration + ease-out deceleration, no overshoot)
        // with deadzone hysteresis and hard-cut snapping.
        var posX = targets[0].x
        var posY = targets[0].y
        var velX = 0.0
        var velY = 0.0
        var prevTime = targets[0].time
        let omega = 4.2 // natural frequency (rad/s) for calm, cinematic gimbal inertia

        var output: [CropTrackSample] = []
        output.reserveCapacity(targets.count)

        for (index, target) in targets.enumerated() {
            let dt = index == 0 ? 0.0 : min(max(0.016, target.time - prevTime), 0.5)
            prevTime = target.time

            let dx = target.x - posX
            let dy = target.y - posY
            let distance = hypot(dx, dy)

            if index == 0 {
                posX = target.x
                posY = target.y
                velX = 0
                velY = 0
            } else if distance >= cutThreshold {
                // Hard cut / sudden subject switch: snap immediately rather than panning across empty space.
                posX = target.x
                posY = target.y
                velX = 0
                velY = 0
            } else if distance <= deadzone && hypot(velX, velY) < 6.0 {
                velX = 0
                velY = 0
            } else {
                // Closed-form critically damped spring integration (unconditionally stable).
                let expTerm = exp(-omega * dt)
                let coeffX = velX + omega * (posX - target.x)
                let coeffY = velY + omega * (posY - target.y)
                posX = clampX(target.x + (posX - target.x + coeffX * dt) * expTerm)
                posY = clampY(target.y + (posY - target.y + coeffY * dt) * expTerm)
                velX = (velX - omega * coeffX * dt) * expTerm
                velY = (velY - omega * coeffY * dt) * expTerm
            }

            output.append(CropTrackSample(
                time: target.time,
                x: pixelRounded(posX, limit: maxX),
                y: pixelRounded(posY, limit: maxY)
            ))
        }

        // Zero-phase gentle smoothing pass across consecutive non-cut samples to remove residual velocity kinks.
        guard output.count >= 3 else { return output }
        var polished = output
        for i in 1..<(output.count - 1) {
            let prev = output[i - 1]
            let curr = output[i]
            let next = output[i + 1]
            if hypot(curr.x - prev.x, curr.y - prev.y) >= cutThreshold ||
               hypot(next.x - curr.x, next.y - curr.y) >= cutThreshold {
                continue
            }
            let sx = prev.x * 0.25 + curr.x * 0.5 + next.x * 0.25
            let sy = prev.y * 0.25 + curr.y * 0.5 + next.y * 0.25
            polished[i] = CropTrackSample(
                time: curr.time,
                x: pixelRounded(sx, limit: maxX),
                y: pixelRounded(sy, limit: maxY)
            )
        }
        return polished
    }

    /// Expands sparse samples using cubic ease-in-out interpolation at the video's native frame cadence
    /// with 1-pixel precision so FFmpeg `sendcmd` pans glide smoothly without stair-stepping.
    public static func interpolateSamples(
        _ samples: [CropTrackSample],
        maxX: Double,
        maxY: Double,
        stepSeconds: Double = 1.0 / 30.0
    ) -> [CropTrackSample] {
        guard samples.count >= 2, stepSeconds > 0 else { return samples }

        var result: [CropTrackSample] = []
        for i in 0..<(samples.count - 1) {
            let a = samples[i]
            let b = samples[i + 1]
            let dt = b.time - a.time
            if dt <= 0 { continue }

            // Avoid interpolating across sudden hard-cut jumps.
            let jump = hypot(b.x - a.x, b.y - a.y)
            let steps = jump > 160 ? 1 : max(1, Int(ceil(dt / stepSeconds)))

            for s in 0..<steps {
                let u = Double(s) / Double(steps)
                // Smoothstep (cubic ease-in-out): gentle acceleration and deceleration between keyframes.
                let eased = u * u * (3.0 - 2.0 * u)
                let t = a.time + dt * u
                let x = pixelRounded(a.x + (b.x - a.x) * eased, limit: maxX)
                let y = pixelRounded(a.y + (b.y - a.y) * eased, limit: maxY)
                if let last = result.last, abs(last.x - x) < 0.5 && abs(last.y - y) < 0.5 {
                    continue
                }
                result.append(CropTrackSample(time: t, x: x, y: y))
            }
        }

        if let lastSample = samples.last {
            if let prev = result.last, abs(prev.x - lastSample.x) < 0.5 && abs(prev.y - lastSample.y) < 0.5 {
                // Already at final position.
            } else {
                result.append(lastSample)
            }
        }
        return result
    }

    /// Generates FFmpeg `sendcmd` file contents targeting a crop filter named `crop@nashi_crop`.
    public static func sendcmdContents(for samples: [CropTrackSample]) -> String {
        var lines: [String] = []
        lines.reserveCapacity(samples.count * 2)
        var lastX: Int?
        var lastY: Int?

        for sample in samples {
            let timeStr = String(format: "%.3f", max(0, sample.time))
            let xInt = Int(sample.x.rounded())
            let yInt = Int(sample.y.rounded())
            if lastX != xInt {
                lines.append("\(timeStr) [enter] crop@nashi_crop x \(xInt);")
                lastX = xInt
            }
            if lastY != yInt {
                lines.append("\(timeStr) [enter] crop@nashi_crop y \(yInt);")
                lastY = yInt
            }
        }
        return lines.joined(separator: "\n") + (lines.isEmpty ? "" : "\n")
    }

    /// Escapes a filesystem path for use inside an FFmpeg filter option value.
    public static func escapeFFmpegFilterPath(_ path: String) -> String {
        path
            .replacingOccurrences(of: "\\", with: "\\\\")
            .replacingOccurrences(of: ":", with: "\\:")
            .replacingOccurrences(of: "'", with: "\\'")
            .replacingOccurrences(of: ",", with: "\\,")
            .replacingOccurrences(of: "[", with: "\\[")
            .replacingOccurrences(of: "]", with: "\\]")
            .replacingOccurrences(of: ";", with: "\\;")
    }

    private static func pixelRounded(_ value: Double, limit: Double) -> Double {
        min(max(0, value.rounded()), max(0, limit))
    }

    // MARK: - Vision Detection

    private static func detectSubject(
        in cgImage: CGImage,
        mode: VideoCropTrackingMode,
        previousCenter: CGPoint?
    ) -> CGRect? {
        switch mode {
        case .off:
            return nil
        case .head:
            let faces = detectFaces(in: cgImage)
            if let best = selectBestBox(from: faces, previousCenter: previousCenter) {
                return best
            }
            // Brief fallback when the speaker turns away from the camera: estimate head from upper body.
            let bodies = detectHumans(in: cgImage, upperBodyOnly: true)
            if let body = selectBestBox(from: bodies, previousCenter: previousCenter) {
                return CGRect(
                    x: body.minX + body.width * 0.25,
                    y: body.maxY - body.height * 0.28,
                    width: body.width * 0.5,
                    height: body.height * 0.28
                )
            }
            return nil
        case .person:
            let humans = detectHumans(in: cgImage, upperBodyOnly: false)
            if let best = selectBestBox(from: humans, previousCenter: previousCenter) {
                return best
            }
            let faces = detectFaces(in: cgImage)
            return selectBestBox(from: faces, previousCenter: previousCenter)
        }
    }

    private static func detectFaces(in cgImage: CGImage) -> [CGRect] {
        let request = VNDetectFaceRectanglesRequest()
        let handler = VNImageRequestHandler(cgImage: cgImage, options: [:])
        do {
            try handler.perform([request])
            return (request.results ?? []).map(\.boundingBox)
        } catch {
            return []
        }
    }

    private static func detectHumans(in cgImage: CGImage, upperBodyOnly: Bool) -> [CGRect] {
        let request = VNDetectHumanRectanglesRequest()
        request.upperBodyOnly = upperBodyOnly
        let handler = VNImageRequestHandler(cgImage: cgImage, options: [:])
        do {
            try handler.perform([request])
            return (request.results ?? []).map(\.boundingBox)
        } catch {
            return []
        }
    }

    private static func selectBestBox(from boxes: [CGRect], previousCenter: CGPoint?) -> CGRect? {
        guard !boxes.isEmpty else { return nil }
        guard let prev = previousCenter else {
            return boxes.max(by: { $0.width * $0.height < $1.width * $1.height })
        }
        return boxes.max { a, b in
            let scoreA = candidateScore(a, previousCenter: prev)
            let scoreB = candidateScore(b, previousCenter: prev)
            return scoreA < scoreB
        }
    }

    private static func candidateScore(_ box: CGRect, previousCenter: CGPoint) -> Double {
        let area = Double(box.width * box.height)
        // Convert Vision bottom-left midY to top-left midY to match stored previousCenter.
        let center = CGPoint(x: box.midX, y: 1.0 - box.midY)
        let dist = hypot(Double(center.x - previousCenter.x), Double(center.y - previousCenter.y))
        // Balance prominence (size) with temporal continuity so tracking doesn't jump between people.
        let continuityWeight = max(0.25, 1.0 - dist * 1.4)
        return area * continuityWeight
    }
}
