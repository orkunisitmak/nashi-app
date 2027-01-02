import Foundation
import CryptoKit

/// Public packages keep large upstream runtimes outside the signed app bundle.
/// Setup acquires exact upstream versions, verifies hashes, stages them and only
/// then publishes a complete tool directory. No credential store is involved.
public enum ExternalToolSetup {
    public static var root: URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("Nashi/Tools", isDirectory:true)
    }
    public static func executable(_ name:String)->URL? {
        let relatives:[String]
        switch name {
        case "ffmpeg","ffprobe","deno": relatives=["media-v1/\(name)"]
        case "yt-dlp": relatives=["\(webFolder)/yt-dlp_macos"]
        case "soffice": relatives=officeInstalledVersions.map{"office-\($0)/LibreOffice.app/Contents/MacOS/soffice"}
        default:return nil
        }
        return relatives.map{root.appendingPathComponent($0)}.first(where:usable)
    }
    static let officeVersion="26.8.4"
    /// An office runtime set up before the pin moved keeps working; setup only downloads `officeVersion`.
    static let officeInstalledVersions=[officeVersion,"26.8.1"]
    private static func usable(_ url:URL)->Bool {
        guard let values=try? url.resolvingSymlinksInPath().resourceValues(forKeys:[.isRegularFileKey,.fileSizeKey]) else{return false}
        return FileManager.default.isExecutableFile(atPath:url.path) && values.isRegularFile == true && (values.fileSize ?? 0)>0
    }
    public static var status:ToolSetupStatus { ToolSetupStatus { try? Dependencies.executable($0) } }
    public static var mediaReady:Bool { status.mediaReady }
    public static var officeReady:Bool { status.officeReady }
    /// yt-dlp's folder build. The single-file build unpacks itself into a new
    /// temporary folder on every run, and macOS scans those files again each
    /// time, so every call waited about 15 seconds before doing any work.
    static let webFolder="yt-dlp-2026.10.26"
    static let webPackage=(url:URL(string:"https://github.com/yt-dlp/yt-dlp/releases/download/2026.10.26/yt-dlp_macos.zip")!,
                           digest:"20d98fa608998eff87d1d35a6e9fb65e4b874639a6cc89addc19da3becde3ef1")
    public static func installMedia(token:CancellationToken,progress:@escaping @Sendable (Double?,String)->Void) async throws {
        try token.check();try Task.checkCancellation()
        if mediaReady { progress(1,"Media tools are ready.");return }
        let fm=FileManager.default;try fm.createDirectory(at:root,withIntermediateDirectories:true)
        let missing={ (name:String)->Bool in (try? Dependencies.executable(name)) == nil }
        // An earlier install keeps its media tools; only the missing part is downloaded.
        let base=["ffmpeg","ffprobe","deno"].contains(where:missing),web=missing("yt-dlp")
        let steps=Double((base ? 3:0)+(web ? 1:0))
        if base {
            let stage=root.appendingPathComponent(".media-\(UUID().uuidString)",isDirectory:true)
            try fm.createDirectory(at:stage,withIntermediateDirectories:false)
            defer { try? fm.removeItem(at:stage) }
            let packages:[(String,String,String,String)] = [
                ("ffmpeg","https://www.osxexperts.net/ffmpeg91arm.zip","f3cc9de031a39020b7285a62667b951949a0377483b7cbf708c7126234fda34f","binary"),
                ("ffprobe","https://www.osxexperts.net/ffprobe91arm.zip","a663dbfafcd144f441834bc4af50077ccb969b635775612e5eddb6574f2caed0","binary"),
                ("deno","https://github.com/denoland/deno/releases/download/v2.9.7/deno-aarch64-apple-darwin.zip","5cd46d6268f6f78f5d88bdc7159d20bd44cdaa4b3303474839f87ec6fe7ae25c","archive")
            ]
            var usedHomebrewFFmpeg=false
            for (index,package) in packages.enumerated() {
                try token.check();try Task.checkCancellation()
                if usedHomebrewFFmpeg && index < 2 {
                    progress((Double(index))/steps,"Using Homebrew \(package.0)…")
                    continue
                }
                let archive=stage.appendingPathComponent("download-\(index)")
                do {
                    try await CheckedToolDownload.fetch(URL(string:package.1)!,to:archive,maximum:400*1024*1024,token:token) { fraction in
                        progress(fraction.map{(Double(index)+$0)/steps},"Downloading \(package.0)…")
                    }
                } catch {
                    guard index < 2 else { throw error }
                    try Self.installFFmpegWithHomebrew(stage:stage,token:token) { fraction,message in
                        progress(fraction.map{(Double(index)+$0)/steps},message)
                    }
                    usedHomebrewFFmpeg=true
                    continue
                }
                if package.3 != "binary" { try verify(archive,digest:package.2) }
                let output=stage.appendingPathComponent(package.0)
                let unpack=stage.appendingPathComponent("unpack-\(index)",isDirectory:true)
                try ArchiveCodec.extract(archive,into:unpack,token:token)
                let candidate=unpack.appendingPathComponent(package.0)
                let values=try candidate.resourceValues(forKeys:[.isRegularFileKey,.isSymbolicLinkKey])
                guard values.isRegularFile == true,values.isSymbolicLink != true else { throw NashiError.failed("Upstream package has no regular \(package.0) executable.") }
                if package.3 == "binary" { try verify(candidate,digest:package.2) }
                try fm.moveItem(at:candidate,to:output);try fm.removeItem(at:unpack)
                try fm.setAttributes([.posixPermissions:0o755],ofItemAtPath:output.path)
                if fm.fileExists(atPath:archive.path) { try fm.removeItem(at:archive) }
            }
            try token.check();try Task.checkCancellation()
            let target=root.appendingPathComponent("media-v1",isDirectory:true)
            try ToolInstallation.publish(stage,to:target) { directory in ["ffmpeg","ffprobe","deno"].allSatisfy { usable(directory.appendingPathComponent($0)) } }
        }
        if web {
            try token.check();try Task.checkCancellation()
            let stage=root.appendingPathComponent(".web-\(UUID().uuidString)",isDirectory:true)
            try fm.createDirectory(at:stage,withIntermediateDirectories:false)
            defer { try? fm.removeItem(at:stage) }
            let archive=stage.appendingPathComponent("yt-dlp_macos.zip"),done=steps-1
            try await CheckedToolDownload.fetch(webPackage.url,to:archive,maximum:400*1024*1024,token:token) { fraction in
                progress(fraction.map{(done+$0)/steps},"Downloading yt-dlp…")
            }
            try verify(archive,digest:webPackage.digest)
            let folder=stage.appendingPathComponent("tool",isDirectory:true)
            try unpackFolderTool(archive,into:folder,executable:"yt-dlp_macos",token:token)
            try token.check();try Task.checkCancellation()
            let target=root.appendingPathComponent(webFolder,isDirectory:true)
            try ToolInstallation.publish(folder,to:target) { usable($0.appendingPathComponent("yt-dlp_macos")) }
            // The previous single-file build is no longer used.
            try? fm.removeItem(at:root.appendingPathComponent("media-v1/yt-dlp"))
            // macOS checks new executable files on their first run; do it here, not on the first download.
            progress(nil,"Preparing yt-dlp…")
            let warm=target.appendingPathComponent("yt-dlp_macos")
            _=try? await Task.detached { try ProcessRunner.run(warm,["--version"],token:token) }.value
        }
        try token.check();try Task.checkCancellation()
        progress(1,"Media tools are ready.")
    }
    static func installFFmpegWithHomebrew(stage:URL,token:CancellationToken,progress:(@Sendable (Double?,String)->Void)?=nil) throws {
        let candidates=["/opt/homebrew/bin/brew","/usr/local/bin/brew"].map { URL(fileURLWithPath:$0) }.filter {
            FileManager.default.isExecutableFile(atPath:$0.path)
        }
        guard let brew=candidates.first else {
            throw NashiError.failed("The media download host is unavailable and Homebrew is not installed. Install Homebrew, run `brew install ffmpeg`, then retry setup.")
        }
        progress?(nil,"Installing FFmpeg and FFprobe with Homebrew…")
        _=try ProcessRunner.run(brew,["install","ffmpeg"],token:token)
        progress?(0.75,"Locating Homebrew FFmpeg and FFprobe…")
        let prefix=try ProcessRunner.run(brew,["--prefix"],token:token).text.trimmingCharacters(in:.whitespacesAndNewlines)
        guard !prefix.isEmpty else { throw NashiError.failed("Homebrew did not report an installation prefix.") }
        try linkHomebrewFFmpeg(stage:stage,bin:URL(fileURLWithPath:prefix).appendingPathComponent("bin",isDirectory:true))
        progress?(1,"Homebrew FFmpeg and FFprobe are ready.")
    }
    static func linkHomebrewFFmpeg(stage:URL,bin:URL) throws {
        let fm=FileManager.default
        for name in ["ffmpeg","ffprobe"] {
            let source=bin.appendingPathComponent(name)
            guard usable(source) else { throw NashiError.failed("Homebrew did not install \(name).") }
            let target=stage.appendingPathComponent(name)
            try? fm.removeItem(at:target)
            try fm.createSymbolicLink(at:target,withDestinationURL:source)
        }
    }
    /// Extracts a folder-style tool archive and checks its entry point is a real executable file.
    static func unpackFolderTool(_ archive:URL,into folder:URL,executable:String,token:CancellationToken) throws {
        try ArchiveCodec.extract(archive,into:folder,token:token)
        let entry=folder.appendingPathComponent(executable)
        let values=try? entry.resourceValues(forKeys:[.isRegularFileKey,.isSymbolicLinkKey])
        guard values?.isRegularFile == true,values?.isSymbolicLink != true else { throw NashiError.failed("Upstream package has no regular \(executable) executable.") }
        try FileManager.default.setAttributes([.posixPermissions:0o755],ofItemAtPath:entry.path)
    }
    public static func installOffice(token:CancellationToken,progress:@escaping @Sendable (Double?,String)->Void) async throws {
        try token.check();try Task.checkCancellation()
        if officeReady { progress(1,"Office tools are ready.");return }
        let fm=FileManager.default;try fm.createDirectory(at:root,withIntermediateDirectories:true)
        let stage=root.appendingPathComponent(".office-\(UUID().uuidString)",isDirectory:true)
        try fm.createDirectory(at:stage,withIntermediateDirectories:false);defer { try? fm.removeItem(at:stage) }
        let image=stage.appendingPathComponent("LibreOffice.dmg")
        try await firstAvailable(officeSources,token:token) { source in
            try await CheckedToolDownload.fetch(source,to:image,maximum:400*1024*1024,token:token) { progress($0.map{$0*0.8},"Downloading LibreOffice 26.8.4…") }
            try verify(image,digest:"1629464ee5531ffc20f22a9136ec0161931de99d79ca0013e5cab547117dcf5d")
        }
        try token.check();try Task.checkCancellation();progress(nil,"Verifying and preparing office tools…")
        let mount=stage.appendingPathComponent("mount",isDirectory:true);try fm.createDirectory(at:mount,withIntermediateDirectories:false)
        try ProcessRunner.run(URL(fileURLWithPath:"/usr/bin/hdiutil"),["attach","-nobrowse","-readonly","-mountpoint",mount.path,image.path],token:token)
        defer { _ = try? ProcessRunner.run(URL(fileURLWithPath:"/usr/bin/hdiutil"),["detach",mount.path]) }
        let content=stage.appendingPathComponent("content",isDirectory:true);try fm.createDirectory(at:content,withIntermediateDirectories:false)
        try ProcessRunner.run(URL(fileURLWithPath:"/usr/bin/ditto"),[mount.appendingPathComponent("LibreOffice.app").path,content.appendingPathComponent("LibreOffice.app").path],token:token)
        try token.check();try Task.checkCancellation()
        let target=root.appendingPathComponent("office-\(officeVersion)",isDirectory:true)
        try ToolInstallation.publish(content,to:target) { usable($0.appendingPathComponent("LibreOffice.app/Contents/MacOS/soffice")) }
        progress(1,"Office tools are ready.")
    }
    /// The Document Foundation removes a release from its mirrored `stable/` once
    /// newer ones ship, which then answers 404 at once; its archive keeps the same
    /// DMG permanently but is a single host that can be down for hours. Both must
    /// match the pinned hash.
    static let officeSources=[
        URL(string:"https://download.documentfoundation.org/libreoffice/stable/26.8.4/mac/aarch64/LibreOffice_26.8.4_MacOS_aarch64.dmg")!,
        URL(string:"https://downloadarchive.documentfoundation.org/libreoffice/old/26.8.4.1/mac/aarch64/LibreOffice_26.8.4.1_MacOS_aarch64.dmg")!
    ]
    /// Tries each source in order and stops at the first that succeeds. A
    /// cancellation is never treated as a failed source.
    static func firstAvailable<Source>(_ sources:[Source],token:CancellationToken,attempt:(Source) async throws->Void) async throws {
        var last:Error=NashiError.failed("No upstream download source is configured.")
        for source in sources {
            try token.check();try Task.checkCancellation()
            do { try await attempt(source);return }
            catch {
                try token.check();try Task.checkCancellation()
                if error is CancellationError || (error as? URLError)?.code == .cancelled { throw error }
                if case NashiError.cancelled=error { throw error }
                last=error
            }
        }
        throw last
    }
    /// Upstream mirrors answer bursts of requests with 429 or 503; such answers
    /// get a few spaced retries. A permanent failure such as 404 fails at once.
    static let retryDelays:[Double]=[5,15,40]
    static func retrying(delays:[Double]=retryDelays,token:CancellationToken,attempt:() async throws->Void) async throws {
        var remaining=delays[...]
        while true {
            try token.check();try Task.checkCancellation()
            do { try await attempt();return }
            catch let error as UpstreamDownloadError where error.transient && !remaining.isEmpty {
                try await Task.sleep(nanoseconds:UInt64(remaining.removeFirst()*1_000_000_000))
            }
        }
    }
    private static func verify(_ file:URL,digest:String) throws {
        let input=try FileHandle(forReadingFrom:file);defer{try? input.close()};var hasher=SHA256()
        while let bytes=try input.read(upToCount:1024*1024),!bytes.isEmpty {hasher.update(data:bytes)}
        let actual=hasher.finalize().map{String(format:"%02x",$0)}.joined()
        guard actual == digest else {throw NashiError.failed("The upstream download checksum did not match. Nothing was installed.")}
    }
}

/// A non-success HTTP answer, named with its server so users can tell which upstream failed.
struct UpstreamDownloadError:LocalizedError,Equatable {
    let status:Int;let host:String
    var transient:Bool { [408,425,429].contains(status) || (500...599).contains(status) }
    var errorDescription:String? { "The upstream server \(host) returned HTTP \(status)." }
}

private final class CheckedToolDownload:NSObject,URLSessionDownloadDelegate,@unchecked Sendable {
    private let target:URL;private let maximum:Int64;private let progress:@Sendable (Double?)->Void
    private var continuation:CheckedContinuation<Void,Error>?;private var failure:Error?
    private init(target:URL,maximum:Int64,progress:@escaping @Sendable (Double?)->Void) { self.target=target;self.maximum=maximum;self.progress=progress }
    static func fetch(_ url:URL,to target:URL,maximum:Int64,token:CancellationToken,progress:@escaping @Sendable (Double?)->Void) async throws {
        try await ExternalToolSetup.retrying(token:token) {
            try? FileManager.default.removeItem(at:target)
            try await fetchOnce(url,to:target,maximum:maximum,progress:progress)
        }
    }
    private static func fetchOnce(_ url:URL,to target:URL,maximum:Int64,progress:@escaping @Sendable (Double?)->Void) async throws {
        let delegate=CheckedToolDownload(target:target,maximum:maximum,progress:progress)
        let session=URLSession(configuration:.ephemeral,delegate:delegate,delegateQueue:nil)
        let task=session.downloadTask(with:url)
        defer{session.finishTasksAndInvalidate()}
        try await withTaskCancellationHandler(operation:{
            try await withCheckedThrowingContinuation { (continuation:CheckedContinuation<Void,Error>) in
                delegate.continuation=continuation
                if Task.isCancelled {continuation.resume(throwing:CancellationError());delegate.continuation=nil;return}
                task.resume()
            }
        },onCancel:{task.cancel()})
    }
    func urlSession(_ session:URLSession,task:URLSessionTask,willPerformHTTPRedirection response:HTTPURLResponse,newRequest request:URLRequest,completionHandler:@escaping (URLRequest?)->Void) { completionHandler(request.url?.scheme == "https" ? request:nil) }
    func urlSession(_ session:URLSession,downloadTask:URLSessionDownloadTask,didWriteData bytesWritten:Int64,totalBytesWritten:Int64,totalBytesExpectedToWrite:Int64) {
        if totalBytesWritten>maximum || totalBytesExpectedToWrite>maximum {failure=NashiError.failed("The upstream download exceeds its size limit.");downloadTask.cancel();return}
        progress(totalBytesExpectedToWrite>0 ? Double(totalBytesWritten)/Double(totalBytesExpectedToWrite):nil)
    }
    func urlSession(_ session:URLSession,downloadTask:URLSessionDownloadTask,didFinishDownloadingTo location:URL) {
        do {
            guard let response=downloadTask.response as? HTTPURLResponse,response.url?.scheme == "https" else {throw NashiError.failed("The upstream server did not return a successful HTTPS download.")}
            guard (200...299).contains(response.statusCode) else {throw UpstreamDownloadError(status:response.statusCode,host:response.url?.host ?? downloadTask.originalRequest?.url?.host ?? "?")}
            let size=try location.resourceValues(forKeys:[.fileSizeKey]).fileSize ?? 0
            guard size>0,size<=maximum else {throw NashiError.failed("The upstream download has an invalid size.")}
            try FileManager.default.moveItem(at:location,to:target)
        }catch{failure=error}
    }
    func urlSession(_ session:URLSession,task:URLSessionTask,didCompleteWithError error:Error?) {
        guard let continuation else{return};self.continuation=nil
        if let failure=failure ?? error {continuation.resume(throwing:failure)}else{continuation.resume()}
    }
}
