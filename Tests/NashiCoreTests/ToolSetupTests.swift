import XCTest
@testable import NashiCore

final class ToolSetupTests:XCTestCase {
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
    func testOfficeDownloadPrefersPermanentArchiveThenStable() {
        XCTAssertEqual(ExternalToolSetup.officeSources.map{$0.host},["downloadarchive.documentfoundation.org","download.documentfoundation.org"])
        XCTAssertTrue(ExternalToolSetup.officeSources.allSatisfy{$0.scheme == "https" && $0.pathExtension == "dmg" && $0.path.contains("/mac/aarch64/")})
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
            try Data("2026.08.19".utf8).write(to:source.appendingPathComponent("_internal/version"))
            try ArchiveCodec.create(from:source,at:zip,format:"zip",token:.init())
            try ExternalToolSetup.unpackFolderTool(zip,into:folder,executable:"yt-dlp_macos",token:.init())
            let result=try ProcessRunner.run(folder.appendingPathComponent("yt-dlp_macos"),[])
            XCTAssertEqual(result.text,"2026.08.19")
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
