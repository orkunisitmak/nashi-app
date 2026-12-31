import Foundation

public struct ProcessResult: Sendable {
    public let output: Data
    public let errorOutput: Data
    public var text: String { String(decoding: output, as: UTF8.self) }
}

public enum ProcessRunner {
    private static let protocolWhitelist = ["-protocol_whitelist", "file,pipe,crypto,data"]

    static func withProtocolWhitelist(_ arguments: [String], for toolName: String) -> [String] {
        if toolName == "ffprobe" {
            return arguments.contains("-protocol_whitelist") ? arguments : protocolWhitelist + arguments
        }
        guard toolName == "ffmpeg" else { return arguments }
        var result: [String] = []
        result.reserveCapacity(arguments.count + 4)
        var index = 0
        var whitelisted = false
        while index < arguments.count {
            let argument = arguments[index]
            if argument == "-protocol_whitelist", index + 1 < arguments.count {
                result.append(argument)
                result.append(arguments[index + 1])
                whitelisted = true
                index += 2
            } else if argument == "-i", index + 1 < arguments.count {
                if !whitelisted { result.append(contentsOf: protocolWhitelist) }
                result.append(argument)
                result.append(arguments[index + 1])
                whitelisted = false
                index += 2
            } else {
                result.append(argument)
                index += 1
            }
        }
        return result
    }

    @discardableResult
    public static func run(_ executable: URL, _ arguments: [String], directory: URL? = nil, token: CancellationToken = .init(), environment: [String: String] = [:], onOutput: (@Sendable (Data) -> Void)? = nil) throws -> ProcessResult {
        try token.check()
        let process = Process()
        process.executableURL = executable
        // Conversion inputs stay local even if a media container references an
        // external playlist segment. Local pipes/data/encrypted files still work.
        // ffmpeg applies -protocol_whitelist only to the next -i input, so inject
        // it before every -i that is not already whitelisted.
        process.arguments = withProtocolWhitelist(arguments, for: executable.lastPathComponent)
        process.currentDirectoryURL = directory
        process.environment = ProcessInfo.processInfo.environment.merging(environment) { _, new in new }
        let output = Pipe(), errors = Pipe()
        process.standardOutput = output; process.standardError = errors
        // Drain both streams concurrently: codec diagnostics can exceed a pipe buffer.
        let group = DispatchGroup()
        let captured = Capture()
        group.enter()
        DispatchQueue.global().async {
            defer { group.leave() }
            // availableData returns as soon as bytes arrive; read(upToCount:) can
            // wait for a full buffer and leave a short progress stream stuck at 0%.
            while true {
                let chunk = output.fileHandleForReading.availableData
                guard !chunk.isEmpty else { break }
                captured.output.append(chunk)
                if onOutput != nil && captured.output.count>2_000_000 {
                    captured.output.removeFirst(captured.output.count-2_000_000)
                }
                onOutput?(chunk)
            }
        }
        group.enter()
        DispatchQueue.global().async { captured.errors = errors.fileHandleForReading.readDataToEndOfFile(); group.leave() }
        // Signalled on exit, so a short tool does not cost up to one more polling interval.
        let exited = DispatchSemaphore(value: 0)
        process.terminationHandler = { _ in exited.signal() }
        do { try process.run() } catch {
            try? output.fileHandleForWriting.close(); try? errors.fileHandleForWriting.close()
            group.wait()
            throw error
        }
        running.insert(process); defer { running.remove(process) }
        while process.isRunning {
            if token.isCancelled {
                process.terminate()
                let deadline = Date().addingTimeInterval(2)
                while process.isRunning && Date() < deadline { Thread.sleep(forTimeInterval: 0.02) }
                if process.isRunning { kill(process.processIdentifier, SIGKILL) }
                break
            }
            _ = exited.wait(timeout: .now() + 0.03)
        }
        process.waitUntilExit()
        // A descendant can inherit the pipes after the child exits; keep honouring cancellation.
        while group.wait(timeout: .now() + 0.03) == .timedOut { if token.isCancelled { break } }
        try token.check()
        guard process.terminationStatus == 0 else {
            let diagnostic = String(decoding: captured.errors.suffix(6000), as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
            if executable.lastPathComponent == "ffmpeg", let encoder = missingEncoder(diagnostic) {
                // The override wins over every other build, so installing ffmpeg-full alone would change nothing.
                if let override = Dependencies.override("ffmpeg"), override.path == executable.path {
                    throw NashiError.failed("The FFmpeg build set in \(override.variable) has no \(encoder) encoder. Point it to a full build, such as Homebrew’s ffmpeg-full, then try again.")
                }
                throw NashiError.failed("This FFmpeg build has no \(encoder) encoder. Install the full build with “brew install ffmpeg-full”, then try again.")
            }
            throw NashiError.failed(diagnostic.isEmpty ? "\(executable.lastPathComponent) exited with code \(process.terminationStatus)." : diagnostic)
        }
        return ProcessResult(output: captured.output, errorOutput: captured.errors)
    }
    /// Homebrew's regular ffmpeg leaves out libwebp and libvorbis, so WebP and OGG exports stop here.
    private static func missingEncoder(_ diagnostic: String) -> String? {
        guard let start = diagnostic.range(of: "Unknown encoder '"),
              let end = diagnostic[start.upperBound...].firstIndex(of: "'") else { return nil }
        return String(diagnostic[start.upperBound..<end])
    }
    private final class Capture: @unchecked Sendable { var output=Data(); var errors=Data() }

    /// Stops every child still running, for app termination: a cancelled token is
    /// only observed by the polling thread, which does not outlive the app.
    public static func terminateAll() {
        for process in running.snapshot() where process.isRunning { process.terminate() }
    }
    private static let running = Running()
    private final class Running: @unchecked Sendable {
        private let lock = NSLock()
        private var processes: [ObjectIdentifier: Process] = [:]
        func insert(_ process: Process) { lock.lock(); processes[ObjectIdentifier(process)] = process; lock.unlock() }
        func remove(_ process: Process) { lock.lock(); processes[ObjectIdentifier(process)] = nil; lock.unlock() }
        func snapshot() -> [Process] { lock.lock(); defer { lock.unlock() }; return Array(processes.values) }
    }
}

public enum Dependencies {

    static func systemExecutablePaths(_ name: String, home: URL) -> [String] {
        var paths = ["/opt/homebrew/bin/\(name)", "/usr/local/bin/\(name)", "/opt/local/bin/\(name)", "/usr/bin/\(name)"]
        // Homebrew never links the keg-only ffmpeg-full into bin. Prefer it: the regular ffmpeg lacks libwebp and libvorbis.
        if ["ffmpeg", "ffprobe"].contains(name) {
            paths = ["/opt/homebrew", "/usr/local"].map { "\($0)/opt/ffmpeg-full/bin/\(name)" } + paths
        }
        if name == "deno" {
            paths.append(home.appendingPathComponent(".deno/bin/deno").path)
        }
        return paths
    }
    /// The path an environment variable sets for a tool, and that variable's name.
    static func override(_ name: String) -> (variable: String, path: String)? {
        for variable in ["NASHI_" + name.uppercased(), "TANGERINE_" + name.uppercased()] {
            if let path = ProcessInfo.processInfo.environment[variable] { return (variable, path) }
        }
        return nil
    }
    public static func executable(_ name: String) throws -> URL {
        let fm = FileManager.default
        var paths: [String] = []
        if let override = override(name) { paths.append(override.path) }
        if let resource = Bundle.main.resourceURL {
            paths.append(resource.appendingPathComponent("Tools/\(name)").path)
            if name == "exiftool" { paths.append(resource.appendingPathComponent("Tools/ExifTool/exiftool").path) }
            if name == "soffice" { paths.append(resource.appendingPathComponent("Tools/LibreOffice.app/Contents/MacOS/soffice").path) }
        }
        if let external=ExternalToolSetup.executable(name) { paths.append(external.path) }
        #if DEBUG
        let root = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        paths.append(root.appendingPathComponent("Tools/\(name)").path)
        if name == "exiftool" { paths.append(root.appendingPathComponent("Tools/ExifTool/exiftool").path) }
        if name == "soffice" { paths.append(root.appendingPathComponent("Tools/LibreOffice.app/Contents/MacOS/soffice").path) }
        #endif
        paths += systemExecutablePaths(name, home: fm.homeDirectoryForCurrentUser)
        if name == "soffice" { paths.append("/Applications/LibreOffice.app/Contents/MacOS/soffice") }
        guard let found = paths.first(where: { path in
            // Search permission makes a directory "executable" too. In
            // particular, ExifTool and exiftool collide on the default macOS
            // filesystem; select the actual script inside that directory.
            let resolved=URL(fileURLWithPath:path).resolvingSymlinksInPath()
            let values=try? resolved.resourceValues(forKeys:[.isRegularFileKey,.fileSizeKey])
            return fm.isExecutableFile(atPath:resolved.path) && values?.isRegularFile == true && (values?.fileSize ?? 0)>0
        }) else { throw NashiError.missingDependency(name) }
        return URL(fileURLWithPath: found)
    }
}

public enum OutputFiles {
    /// Re-encoding an already optimized file must not increase its size or lose
    /// quality. Call only when output format and requested geometry are unchanged.
    static func retainSmallerOriginal(_ input:URL,output:URL,target:Int64?) throws {
        guard input.pathExtension.lowercased()==output.pathExtension.lowercased() else { return }
        let manager=FileManager.default
        let source=input.resolvingSymlinksInPath()
        let original=(try manager.attributesOfItem(atPath:source.path)[.size] as? NSNumber)?.int64Value ?? 0
        let encoded=(try manager.attributesOfItem(atPath:output.path)[.size] as? NSNumber)?.int64Value ?? 0
        guard original>0,encoded>original,target == nil || original<=target! else { return }
        try manager.removeItem(at:output);try manager.copyItem(at:source,to:output)
    }
    public static func unique(for input: URL, extension ext: String, suffix: String = "", directory: URL? = nil) -> URL {
        let dir = directory ?? input.deletingLastPathComponent()
        let source = input.deletingPathExtension().lastPathComponent
        let cleanExt = ext.lowercased().trimmingCharacters(in: CharacterSet(charactersIn: "."))
        var candidate: URL, index = 1
        // lstat-based: a dangling link still occupies its name. fileExists would
        // report it free, so moves fail and atomic writes replace the link.
        repeat {
            let tail = suffix + (index == 1 ? "" : " \(index)")
            // macOS limits a name to 255 UTF-16 units of its decomposed form. The
            // source part is shortened so the suffix and extension still fit.
            var stem = source
            while !stem.isEmpty, (stem + tail + (cleanExt.isEmpty ? "" : "." + cleanExt)).decomposedStringWithCanonicalMapping.utf16.count > 255 { stem.removeLast() }
            candidate = dir.appendingPathComponent(stem + tail).appendingPathExtension(cleanExt); index += 1
        } while (try? FileManager.default.attributesOfItem(atPath: candidate.path)) != nil
        return candidate
    }
    /// Moves `source` into `directory` under its own name, or "Name 2", "Name 3"…
    /// when that is taken, and returns where it landed. An existing item is never
    /// replaced, even one another app creates after the name was chosen.
    public static func move(_ source:URL,into directory:URL) throws -> URL {
        try move(source,into:directory,willMove:nil)
    }
    static func move(_ source:URL,into directory:URL,willMove:((URL)->Void)?) throws -> URL {
        // attributesOfItem does not follow links, so a dangling link also takes a name.
        let taken={ (url:URL) in (try? FileManager.default.attributesOfItem(atPath:url.path)) != nil }
        var target=directory.appendingPathComponent(source.lastPathComponent)
        // unique skips taken names and shortens the stem so " 2" still fits in 255 units.
        func next() { target=unique(for:source,extension:source.pathExtension,directory:directory) }
        while true {
            while taken(target) { next() }
            willMove?(target)
            // moveItem checks the destination and then renames, so a file created
            // in between is replaced. RENAME_EXCL checks and renames in one step.
            let code=source.withUnsafeFileSystemRepresentation { from in
                target.withUnsafeFileSystemRepresentation { to in renamex_np(from!,to!,UInt32(RENAME_EXCL))==0 ? 0:errno }
            }
            if code==0 { return target }
            if code==EEXIST { next();continue }
            // Other volumes (EXDEV) and file systems without RENAME_EXCL (exFAT:
            // ENOTSUP) keep the previous behavior, which also reports other errors.
            try FileManager.default.moveItem(at:source,to:target)
            return target
        }
    }
    /// Where `path` lives after the moves in `moved` (old path to new path). A
    /// moved folder carries the paths inside it; only whole components match.
    public static func relocated(_ path:String,moved:[String:String]) -> String {
        if let target=moved[path] { return target }
        // A folder and a folder inside it can both be moved: the longest source is the one that carried the file.
        for (source,target) in moved.sorted(by:{$0.key.count>$1.key.count}) where path.hasPrefix(source+"/") { return target+path.dropFirst(source.count) }
        return path
    }
    public static func temporaryDirectory() throws -> URL {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("Nashi-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }
    public static func validate(_ urls: [URL]) throws {
        guard !urls.isEmpty else { throw NashiError.failed("No output was produced.") }
        for url in urls {
            let values = try url.resourceValues(forKeys: [.isDirectoryKey, .fileSizeKey])
            guard values.isDirectory == true || (values.fileSize ?? 0) > 0 else { throw NashiError.failed("An empty output was produced: \(url.lastPathComponent)") }
        }
    }
}
