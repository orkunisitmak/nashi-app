import XCTest
@testable import NashiCore

final class ToolSetupTests:XCTestCase {

    func testMacPortsExecutableSearchPaths() {
        let home = URL(fileURLWithPath: "/fixture/home")
        for name in ["ffmpeg", "ffprobe", "yt-dlp", "deno"] {
            let paths = Dependencies.systemExecutablePaths(name, home: home)
            XCTAssertTrue(paths.contains("/opt/local/bin/" + name))
        }
    }

    func testDenoUserInstallationSearchPath() {
        let home = URL(fileURLWithPath: "/fixture/home")
        XCTAssertTrue(Dependencies.systemExecutablePaths("deno", home: home)
            .contains("/fixture/home/.deno/bin/deno"))
        XCTAssertFalse(Dependencies.systemExecutablePaths("ffmpeg", home: home)
            .contains("/fixture/home/.deno/bin/deno"))
    }
    // Homebrew's regular ffmpeg has no libwebp or libvorbis. ffmpeg-full has both but is keg-only,
    // so it is never linked into bin and has to be found before the regular build.
    func testFullHomebrewFFmpegIsFoundBeforeTheRegularBuild() throws {
        let home = URL(fileURLWithPath: "/fixture/home")
        for name in ["ffmpeg", "ffprobe"] {
            let paths = Dependencies.systemExecutablePaths(name, home: home)
            for prefix in ["/opt/homebrew", "/usr/local"] {
                let full = try XCTUnwrap(paths.firstIndex(of: "\(prefix)/opt/ffmpeg-full/bin/\(name)"))
                XCTAssertLessThan(full, try XCTUnwrap(paths.firstIndex(of: "\(prefix)/bin/\(name)")))
            }
        }
        XCTAssertFalse(Dependencies.systemExecutablePaths("deno", home: home).contains { $0.contains("ffmpeg-full") })
    }

    func testMissingFFmpegEncoderNamesTheBuildThatHasIt() throws {
        try temporary { root in
            func failure(_ tool: String, _ diagnostic: String) throws -> String {
                let file = root.appendingPathComponent(tool)
                try Data("#!/bin/sh\ncat >&2 <<'END'\n\(diagnostic)\nEND\nexit 8\n".utf8).write(to: file)
                try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: file.path)
                do { _ = try ProcessRunner.run(file, []) } catch { return error.localizedDescription }
                XCTFail("\(tool) should have failed"); return ""
            }
            for encoder in ["libwebp", "libvorbis"] {
                let diagnostic = "[vost#0:0 @ 0x1] Unknown encoder '\(encoder)'\nError opening output files: Encoder not found"
                let message = try failure("ffmpeg", diagnostic)
                XCTAssertEqual(message, "This FFmpeg build has no \(encoder) encoder. Install the full build with “brew install ffmpeg-full”, then try again.")
                for language in ["tr", "fr"] {
                    let translated = AppLocalization.text(message, language: language)
                    XCTAssertNotEqual(translated, message)
                    XCTAssertTrue(translated.contains(encoder) && translated.contains("brew install ffmpeg-full"), translated)
                }
                XCTAssertEqual(try failure("other", diagnostic), diagnostic)
            }
            // MediaEngine retries this Vorbis failure by its original text.
            let setup = "[libvorbis @ 0x1] encoder setup failed"
            XCTAssertEqual(try failure("ffmpeg", setup), setup)
        }
    }

    // An FFmpeg set by hand is used before ffmpeg-full, so the message has to name the variable to change.
    func testMissingEncoderInAnOverriddenFFmpegNamesTheVariable() throws {
        let variables = ["NASHI_FFMPEG", "TANGERINE_FFMPEG"]
        let saved = variables.map { ProcessInfo.processInfo.environment[$0] }
        defer { for (name, value) in zip(variables, saved) { if let value { setenv(name, value, 1) } else { unsetenv(name) } } }
        try temporary { root in
            let file = root.appendingPathComponent("ffmpeg")
            try Data("#!/bin/sh\necho \"Unknown encoder 'libwebp'\" >&2\nexit 8\n".utf8).write(to: file)
            try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: file.path)
            func failure() throws -> String {
                do { _ = try ProcessRunner.run(file, []) } catch { return error.localizedDescription }
                XCTFail("ffmpeg should have failed"); return ""
            }
            for variable in variables {
                variables.forEach { unsetenv($0) }
                setenv(variable, file.path, 1)
                XCTAssertEqual(try Dependencies.executable("ffmpeg").path, file.path)
                let message = try failure()
                XCTAssertEqual(message, "The FFmpeg build set in \(variable) has no libwebp encoder. Point it to a full build, such as Homebrew’s ffmpeg-full, then try again.")
                for language in ["tr", "fr"] {
                    let translated = AppLocalization.text(message, language: language)
                    XCTAssertNotEqual(translated, message)
                    XCTAssertTrue(translated.contains(variable) && translated.contains("libwebp"), translated)
                }
                // Another build is in use, so the variable is not to blame.
                setenv(variable, root.appendingPathComponent("other").path, 1)
                XCTAssertTrue(try failure().contains("brew install ffmpeg-full"))
            }
        }
    }

    func testEmptyExecutableCannotReportReady() throws {
        try temporary { root in
            let name="nashi_setup_fixture_"+UUID().uuidString.replacingOccurrences(of:"-",with:""),file=root.appendingPathComponent("tool")
            let variable="NASHI_"+name.uppercased()
            try Data().write(to:file);try FileManager.default.setAttributes([.posixPermissions:0o755],ofItemAtPath:file.path)
            setenv(variable,file.path,1);defer{unsetenv(variable)}
            XCTAssertThrowsError(try Dependencies.executable(name))
            try Data("#!/bin/sh\nexit 0\n".utf8).write(to:file)
            XCTAssertEqual(try Dependencies.executable(name),file)
        }
    }
    func testReadinessRequiresEveryMediaExecutableAndOffice() {
        let names=["ffmpeg","ffprobe","yt-dlp","deno","soffice"]
        for missing in names {
            let status=ToolSetupStatus { $0 == missing ? nil:URL(fileURLWithPath:"/fixture/"+$0) }
            XCTAssertFalse(status.ready)
            XCTAssertEqual(status.missing,missing == "soffice" ? [.office]:[.media])
        }
        XCTAssertEqual(ToolSetupStatus(resolve:{_ in nil}).missing,[.media,.office])
        XCTAssertTrue(ToolSetupStatus(resolve:{URL(fileURLWithPath:"/already-installed/"+$0)}).ready)
    }
    func testRepairPublishesCompleteDirectoryAndKeepsHealthyInstall() throws {
        try temporary { root in
            let target=root.appendingPathComponent("tools"),stage=root.appendingPathComponent("stage")
            try FileManager.default.createDirectory(at:target,withIntermediateDirectories:false)
            try Data("old".utf8).write(to:target.appendingPathComponent("partial"))
            try completeStage(stage,"new")
            try ToolInstallation.publish(stage,to:target,complete:isComplete)
            XCTAssertEqual(try String(contentsOf:target.appendingPathComponent("ready"),encoding:.utf8),"new")
            XCTAssertFalse(FileManager.default.fileExists(atPath:target.appendingPathComponent("partial").path))
            let second=root.appendingPathComponent("second");try completeStage(second,"other")
            try ToolInstallation.publish(second,to:target,complete:isComplete)
            XCTAssertEqual(try String(contentsOf:target.appendingPathComponent("ready"),encoding:.utf8),"new")
            XCTAssertTrue(FileManager.default.fileExists(atPath:second.path))
        }
    }
    func testIncompleteDownloadDoesNotReplaceExistingTools() throws {
        try temporary { root in
            let target=root.appendingPathComponent("tools"),stage=root.appendingPathComponent("stage")
            try completeStage(target,"old")
            try FileManager.default.createDirectory(at:stage,withIntermediateDirectories:false)
            XCTAssertThrowsError(try ToolInstallation.publish(stage,to:target,complete:isComplete))
            XCTAssertEqual(try String(contentsOf:target.appendingPathComponent("ready"),encoding:.utf8),"old")
        }
    }
    func testFailedPublishRollsBackPartialInstallation() throws {
        try temporary { root in
            let target=root.appendingPathComponent("tools"),stage=root.appendingPathComponent("stage")
            try FileManager.default.createDirectory(at:target,withIntermediateDirectories:false)
            try Data("keep".utf8).write(to:target.appendingPathComponent("partial"));try completeStage(stage,"new")
            XCTAssertThrowsError(try ToolInstallation.publish(stage,to:target) { path in
                if path==stage {try? FileManager.default.removeItem(at:stage);return true};return false
            })
            XCTAssertEqual(try String(contentsOf:target.appendingPathComponent("partial"),encoding:.utf8),"keep")
        }
    }
    func testRepairReplacesDanglingToolDirectoryLink() throws {
        try temporary { root in
            let target=root.appendingPathComponent("tools"),stage=root.appendingPathComponent("stage")
            try FileManager.default.createSymbolicLink(atPath:target.path,withDestinationPath:root.appendingPathComponent("unmounted/tools").path)
            try completeStage(stage,"new")
            try ToolInstallation.publish(stage,to:target,complete:isComplete)
            XCTAssertEqual(try String(contentsOf:target.appendingPathComponent("ready"),encoding:.utf8),"new")
            XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath:root.path).filter{$0.hasPrefix(".previous-")},[])
        }
    }
    func testOfficeDownloadPrefersStableThenPermanentArchive() {
        XCTAssertEqual(ExternalToolSetup.officeSources.map{$0.host},["download.documentfoundation.org","downloadarchive.documentfoundation.org"])
        XCTAssertTrue(ExternalToolSetup.officeSources.allSatisfy{$0.scheme == "https" && $0.pathExtension == "dmg" && $0.path.contains("/mac/aarch64/") && $0.lastPathComponent.hasPrefix("LibreOffice_\(ExternalToolSetup.officeVersion)")})
    }
    func testOfficeRuntimeOfEarlierPinStaysUsable() {
        // Moving the pin must not send people who already set up office tools through a new download.
        XCTAssertEqual(ExternalToolSetup.officeInstalledVersions.first,ExternalToolSetup.officeVersion)
        XCTAssertTrue(ExternalToolSetup.officeInstalledVersions.contains("26.8.1"))
    }
    func testDownloadSourcesFallBackInOrderAndStopAtFirstSuccess() async throws {
        var tried:[Int]=[]
        try await ExternalToolSetup.firstAvailable([1,2,3],token:CancellationToken()) { source in
            tried.append(source);if source == 1 { throw NashiError.failed("404") }
        }
        XCTAssertEqual(tried,[1,2])
        tried=[]
        do {
            try await ExternalToolSetup.firstAvailable([1,2],token:CancellationToken()) { tried.append($0);throw NashiError.failed("source \($0)") }
            XCTFail("Every source failed.")
        } catch { XCTAssertEqual(error.localizedDescription,"source 2") }
        XCTAssertEqual(tried,[1,2])
    }
    func testCancelledDownloadDoesNotTryNextSource() async {
        for failure:Error in [CancellationError(),URLError(.cancelled),NashiError.cancelled] {
            var tried:[Int]=[]
            do {
                try await ExternalToolSetup.firstAvailable([1,2],token:CancellationToken()) { tried.append($0);throw failure }
                XCTFail("Cancellation must propagate.")
            } catch {}
            XCTAssertEqual(tried,[1])
        }
        let token=CancellationToken();var tried:[Int]=[]
        do {
            try await ExternalToolSetup.firstAvailable([1,2],token:token) { tried.append($0);token.cancel();throw NashiError.failed("interrupted") }
            XCTFail("Cancellation must propagate.")
        } catch { if case NashiError.cancelled=error {} else { XCTFail("\(error)") } }
        XCTAssertEqual(tried,[1])
    }
    func testWebToolUsesTheFolderBuildOfYtDlp() {
        XCTAssertEqual(ExternalToolSetup.webPackage.url.lastPathComponent,"yt-dlp_macos.zip")
        XCTAssertEqual(ExternalToolSetup.webPackage.digest.count,64)
        XCTAssertTrue(ExternalToolSetup.webFolder.hasPrefix("yt-dlp-"))
    }
    func testFolderToolKeepsItsLibrariesAndRunsFromTheFolder() throws {
        try temporary { root in
            let source=root.appendingPathComponent("source"),zip=root.appendingPathComponent("tool.zip"),folder=root.appendingPathComponent("tool")
            try FileManager.default.createDirectory(at:source.appendingPathComponent("_internal"),withIntermediateDirectories:true)
            try Data("#!/bin/sh\ncat \"$(dirname \"$0\")/_internal/version\"\n".utf8).write(to:source.appendingPathComponent("yt-dlp_macos"))
            try Data("2026.10.26".utf8).write(to:source.appendingPathComponent("_internal/version"))
            try ArchiveCodec.create(from:source,at:zip,format:"zip",token:.init())
            try ExternalToolSetup.unpackFolderTool(zip,into:folder,executable:"yt-dlp_macos",token:.init())
            let result=try ProcessRunner.run(folder.appendingPathComponent("yt-dlp_macos"),[])
            XCTAssertEqual(result.text,"2026.10.26")
        }
    }
    func testFolderToolWithoutARegularEntryPointIsRejected() throws {
        try temporary { root in
            let source=root.appendingPathComponent("source"),zip=root.appendingPathComponent("tool.zip")
            try FileManager.default.createDirectory(at:source.appendingPathComponent("yt-dlp_macos"),withIntermediateDirectories:true)
            try Data("x".utf8).write(to:source.appendingPathComponent("yt-dlp_macos/inner"))
            try ArchiveCodec.create(from:source,at:zip,format:"zip",token:.init())
            XCTAssertThrowsError(try ExternalToolSetup.unpackFolderTool(zip,into:root.appendingPathComponent("tool"),executable:"yt-dlp_macos",token:.init()))
        }
    }
    func testBusyServerIsRetriedButMissingFileFailsAtOnce() async throws {
        var attempts=0
        try await ExternalToolSetup.retrying(delays:[0,0],token:CancellationToken()) {
            attempts+=1;if attempts<3 { throw UpstreamDownloadError(status:attempts == 1 ? 429:503,host:"www.osxexperts.net") }
        }
        XCTAssertEqual(attempts,3)
        attempts=0
        do {
            try await ExternalToolSetup.retrying(delays:[0,0],token:CancellationToken()) { attempts+=1;throw UpstreamDownloadError(status:404,host:"www.osxexperts.net") }
            XCTFail("A 404 must not be retried.")
        } catch { XCTAssertEqual(error as? UpstreamDownloadError,UpstreamDownloadError(status:404,host:"www.osxexperts.net")) }
        XCTAssertEqual(attempts,1)
        attempts=0
        do {
            try await ExternalToolSetup.retrying(delays:[0,0],token:CancellationToken()) { attempts+=1;throw UpstreamDownloadError(status:503,host:"www.osxexperts.net") }
            XCTFail("Retries are limited.")
        } catch { XCTAssertEqual((error as? UpstreamDownloadError)?.status,503) }
        XCTAssertEqual(attempts,3)
    }
    func testRetryStopsWhenSetupIsCancelled() async {
        let token=CancellationToken();var attempts=0
        do {
            try await ExternalToolSetup.retrying(delays:[0,0],token:token) { attempts+=1;token.cancel();throw UpstreamDownloadError(status:429,host:"www.osxexperts.net") }
            XCTFail("Cancellation must propagate.")
        } catch { if case NashiError.cancelled=error {} else { XCTFail("\(error)") } }
        XCTAssertEqual(attempts,1)
    }
    func testFailedDownloadNamesServerAndStatus() {
        for status in [408,425,429,500,503] { XCTAssertTrue(UpstreamDownloadError(status:status,host:"h").transient) }
        for status in [400,403,404,410] { XCTAssertFalse(UpstreamDownloadError(status:status,host:"h").transient) }
        let message=UpstreamDownloadError(status:404,host:"www.osxexperts.net").localizedDescription
        XCTAssertEqual(message,"The upstream server www.osxexperts.net returned HTTP 404.")
        XCTAssertEqual(AppLocalization.text(message,language:"tr"),"Kaynak sunucu www.osxexperts.net, HTTP 404 döndürdü.")
        XCTAssertEqual(AppLocalization.text(message,language:"fr"),"Le serveur amont www.osxexperts.net a renvoyé HTTP 404.")
    }
    func testHomebrewFFmpegLinksArePublishable() throws {
        let root=FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let bin=root.appendingPathComponent("bin",isDirectory:true)
        let stage=root.appendingPathComponent("stage",isDirectory:true)
        try FileManager.default.createDirectory(at:bin,withIntermediateDirectories:true)
        try FileManager.default.createDirectory(at:stage,withIntermediateDirectories:true)
        defer { try? FileManager.default.removeItem(at:root) }
        for name in ["ffmpeg","ffprobe"] {
            let executable=bin.appendingPathComponent(name)
            try Data("#!/bin/sh\nexit 0\n".utf8).write(to:executable)
            try FileManager.default.setAttributes([.posixPermissions:0o755],ofItemAtPath:executable.path)
        }
        try ExternalToolSetup.linkHomebrewFFmpeg(stage:stage,bin:bin)
        for name in ["ffmpeg","ffprobe"] {
            let link=stage.appendingPathComponent(name)
            XCTAssertTrue(FileManager.default.isExecutableFile(atPath:link.path),name)
            XCTAssertEqual(try link.resourceValues(forKeys:[.isSymbolicLinkKey]).isSymbolicLink,true,name)
        }
    }
    private func isComplete(_ directory:URL)->Bool { FileManager.default.fileExists(atPath:directory.appendingPathComponent("ready").path) }
    private func completeStage(_ path:URL,_ content:String)throws {
        try FileManager.default.createDirectory(at:path,withIntermediateDirectories:false)
        try Data(content.utf8).write(to:path.appendingPathComponent("ready"))
    }
    private func temporary(_ run:(URL)throws->Void)throws {
        let root=FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at:root,withIntermediateDirectories:false)
        defer { try? FileManager.default.removeItem(at:root) };try run(root)
    }
}
