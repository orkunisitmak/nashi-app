import XCTest
import AppKit
@testable import NashiCore

final class CommandLineTests:XCTestCase {
    func testCapabilitiesDescribeSingleAndMultipleFileActionsWithoutFileAccess() throws {
        let image=try XCTUnwrap(NashiCommandLine.capabilities(format:".JPEG"))
        XCTAssertEqual(image["format"] as? String,"jpg")
        XCTAssertEqual(image["multiple"] as? Bool,false)
        XCTAssertTrue((image["destinations"] as? [String] ?? []).contains("png"))
        XCTAssertTrue((image["tools"] as? [String] ?? []).contains(ToolKind.cropImage.rawValue))
        let batch=try XCTUnwrap(NashiCommandLine.capabilities(format:"png",multiple:true))
        XCTAssertEqual(batch["multiple"] as? Bool,true)
        XCTAssertTrue((batch["tools"] as? [String] ?? []).contains(ToolKind.createCollage.rawValue))
        XCTAssertFalse((batch["tools"] as? [String] ?? []).contains(ToolKind.editImage.rawValue))
        XCTAssertNil(NashiCommandLine.capabilities(format:"invalid/format"))
        XCTAssertNil(NashiCommandLine.capabilities(format:"unsupported"))
        XCTAssertNil(NashiCommandLine.capabilities(format:""))
    }
    func testCapabilitiesMatchTheWheelForEveryFormatAndIgnoreTheCurrentDirectory() throws {
        let files=FileManager.default,root=try OutputFiles.temporaryDirectory(),previous=files.currentDirectoryPath
        defer{files.changeCurrentDirectoryPath(previous);try? files.removeItem(at:root)}
        XCTAssertTrue(files.changeCurrentDirectoryPath(root.path))
        // Folders named like a file of the format: a lookup that stats a made-up path would see these.
        for name in ["nashi-capabilities.png","file.png","png",".png"] { try files.createDirectory(at:root.appendingPathComponent(name),withIntermediateDirectories:true) }
        let png=try XCTUnwrap(NashiCommandLine.capabilities(format:"png"))
        XCTAssertTrue((png["destinations"] as? [String] ?? []).contains("jpg"))
        XCTAssertTrue((png["tools"] as? [String] ?? []).contains(ToolKind.readQRCode.rawValue))
        for format in FeatureCatalog.conversionMatrix.keys.sorted() {
            // A path that does not exist is what the wheel sees for a regular file of that format.
            let file=URL(fileURLWithPath:"/nonexistent-nashi-test/input.\(format)",isDirectory:false)
            for multiple in [false,true] {
                let inputs=multiple ? [file,file]:[file],summary=try XCTUnwrap(NashiCommandLine.capabilities(format:format,multiple:multiple),format)
                XCTAssertEqual(summary["destinations"] as? [String],FeatureCatalog.formats(for:inputs),format)
                XCTAssertEqual(summary["tools"] as? [String],FeatureCatalog.tools(for:inputs).map(\.rawValue),format)
            }
        }
    }
    func testCapabilitiesRejectMalformedCommandsAsUsageAndUnknownFormatsAsFailures() throws {
        XCTAssertEqual(NashiCommandLine.run(arguments:["nashi-cli","capabilities","png","--multiple"]),0)
        for arguments in [["capabilities"],["capabilities","png","--many"],["capabilities","png","--multiple","jpg"],["capabilities","--multiple","png"]] {
            XCTAssertEqual(NashiCommandLine.run(arguments:["nashi-cli"]+arguments),64,arguments.joined(separator:" "))
        }
        XCTAssertEqual(NashiCommandLine.run(arguments:["nashi-cli","capabilities","unsupported"]),1)
    }
    func testDependencyDiscoveryReturnsTheExifToolScriptInsteadOfItsDirectory() throws {
        let script=try Dependencies.executable("exiftool")
        XCTAssertTrue(try script.resourceValues(forKeys:[.isRegularFileKey]).isRegularFile == true)
        let result=try ProcessRunner.run(URL(fileURLWithPath:"/usr/bin/perl"),[script.path,"-config","","-ver"])
        XCTAssertEqual(result.text.trimmingCharacters(in:.whitespacesAndNewlines),"13.59")
    }
    func testDependencyReportListsEveryToolAndContinuesPastMissingOnes() throws {
        let report=NashiCommandLine.dependencyReport { $0=="ffmpeg" || $0=="deno" ? nil:URL(fileURLWithPath:"/tools/\($0)") }
        XCTAssertEqual(Set(report.json.keys),["deno","exiftool","ffmpeg","ffprobe","soffice","yt-dlp"])
        XCTAssertEqual(report.missing,["deno","ffmpeg"])
        XCTAssertTrue(report.json["ffmpeg"] is NSNull)
        XCTAssertEqual(report.json["yt-dlp"] as? String,"/tools/yt-dlp")
        let data=try JSONSerialization.data(withJSONObject:report.json,options:.sortedKeys)
        let decoded=try XCTUnwrap(JSONSerialization.jsonObject(with:data) as? [String:Any])
        XCTAssertTrue(decoded["deno"] is NSNull)
        XCTAssertEqual(decoded["soffice"] as? String,"/tools/soffice")
    }
    func testPartialNestedImageOptionsUseDefaultsAndPerformRealEdits() throws {
        let root=try OutputFiles.temporaryDirectory();defer{try? FileManager.default.removeItem(at:root)}
        let input=root.appendingPathComponent("pattern.png"),destination=root.appendingPathComponent("Output")
        try FileManager.default.createDirectory(at:destination,withIntermediateDirectories:true)
        let context=try XCTUnwrap(CGContext(data:nil,width:64,height:64,bitsPerComponent:8,bytesPerRow:256,space:CGColorSpace(name:CGColorSpace.sRGB)!,bitmapInfo:CGImageAlphaInfo.premultipliedLast.rawValue))
        context.setFillColor(CGColor(gray:0,alpha:1));context.fill(CGRect(x:0,y:0,width:64,height:64))
        context.setFillColor(CGColor(gray:1,alpha:1));context.fill(CGRect(x:32,y:0,width:32,height:64))
        try ImageEngine.write(XCTUnwrap(context.makeImage()),to:input)
        let bytes=try Data(contentsOf:input)
        let options=String(decoding:try JSONSerialization.data(withJSONObject:["outputDirectory":destination.path,"imageAdjustments":["blur":2]]),as:UTF8.self)
        XCTAssertEqual(NashiCommandLine.run(arguments:["Nashi","tool","editImage",input.path,"--options",options]),0)
        let edited=try XCTUnwrap(FileManager.default.contentsOfDirectory(at:destination,includingPropertiesForKeys:nil).first)
        var pixels=[UInt8](repeating:0,count:64*64*4)
        try pixels.withUnsafeMutableBytes { buffer in
            let rendered=try XCTUnwrap(CGContext(data:buffer.baseAddress,width:64,height:64,bitsPerComponent:8,bytesPerRow:256,space:CGColorSpace(name:CGColorSpace.sRGB)!,bitmapInfo:CGImageAlphaInfo.premultipliedLast.rawValue))
            rendered.draw(try ImageEngine.load(edited),in:CGRect(x:0,y:0,width:64,height:64))
        }
        XCTAssertGreaterThan(pixels[(32*64+31)*4],10)
        var tags=ImageMetadataOptions();tags.updates=["author":"Private Author"]
        let tagged=try ImageEngine.editMetadata(input,changes:tags)
        let taggedBytes=try Data(contentsOf:tagged)
        let strip=String(decoding:try JSONSerialization.data(withJSONObject:["outputDirectory":destination.path,"imageMetadata":["removeAll":true]]),as:UTF8.self)
        XCTAssertEqual(NashiCommandLine.run(arguments:["Nashi","tool","removeMetadata",tagged.path,"--options",strip]),0)
        let clean=try XCTUnwrap(FileManager.default.contentsOfDirectory(at:destination,includingPropertiesForKeys:nil).first{$0.lastPathComponent.contains("Clean")})
        XCTAssertNil(ImageEngine.metadata(clean)["{TIFF}.Artist"])
        XCTAssertEqual(try Data(contentsOf:input),bytes);XCTAssertEqual(try Data(contentsOf:tagged),taggedBytes)
    }
    func testPlainPathAndFileURLDestinationsPreserveSourceAndExistingFiles() throws {
        let root=try OutputFiles.temporaryDirectory();defer{try? FileManager.default.removeItem(at:root)}
        let input=root.appendingPathComponent("source ' $().srt"),destination=root.appendingPathComponent("Output files")
        try FileManager.default.createDirectory(at:destination,withIntermediateDirectories:true)
        let source=Data("1\n00:00:00,125 --> 00:00:01,250\nMerhaba dünya\n".utf8);try source.write(to:input)
        for path in [destination.path,destination.absoluteString] {
            let options=String(decoding:try JSONSerialization.data(withJSONObject:["outputDirectory":path,"revealInFinder":false]),as:UTF8.self)
            XCTAssertEqual(NashiCommandLine.run(arguments:["Nashi","convert","vtt",input.path,"--options",options,"--json"]),0)
        }
        let outputs=try FileManager.default.contentsOfDirectory(at:destination,includingPropertiesForKeys:nil)
        XCTAssertEqual(outputs.count,2)
        for output in outputs { let text=try String(contentsOf:output,encoding:.utf8);XCTAssertTrue(text.contains("00:00:00.125 --> 00:00:01.250"));XCTAssertTrue(text.contains("Merhaba dünya")) }
        XCTAssertEqual(try Data(contentsOf:input),source)
    }
    func testInspectFailsForMissingFilesOfEveryCategory() throws {
        let root=try OutputFiles.temporaryDirectory();defer{try? FileManager.default.removeItem(at:root)}
        let present=root.appendingPathComponent("present.txt");try Data("hello".utf8).write(to:present)
        XCTAssertEqual(NashiCommandLine.run(arguments:["nashi-cli","inspect",present.path]),0)
        for name in ["absent.txt","absent.docx","absent.zip","absent.bin","absent.png"] {
            XCTAssertNotEqual(NashiCommandLine.run(arguments:["nashi-cli","inspect",root.appendingPathComponent(name).path]),0,name)
        }
    }
    func testUnknownOptionKeysFailWithoutWritingOutput() throws {
        let root=try OutputFiles.temporaryDirectory();defer{try? FileManager.default.removeItem(at:root)}
        let input=root.appendingPathComponent("clip.srt"),destination=root.appendingPathComponent("Out")
        try FileManager.default.createDirectory(at:destination,withIntermediateDirectories:true)
        try Data("1\n00:00:00,125 --> 00:00:01,250\nHi\n".utf8).write(to:input)
        func json(_ object:[String:Any]) throws -> String { String(decoding:try JSONSerialization.data(withJSONObject:object),as:UTF8.self) }
        for options in [["outputDirectry":destination.path],["outputDirectory":destination.path,"imageAdjustments":["blurr":2]]] as [[String:Any]] {
            XCTAssertEqual(NashiCommandLine.run(arguments:["nashi-cli","convert","vtt",input.path,"--options",try json(options)]),1)
        }
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath:root.path).sorted(),["Out","clip.srt"])
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath:destination.path),[])
        XCTAssertEqual(NashiCommandLine.run(arguments:["nashi-cli","convert","vtt",input.path,"--options",try json(["outputDirectory":destination.path,"width":NSNull(),"imageAdjustments":["blur":2]])]),0)
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath:destination.path),["clip.vtt"])
    }
    func testUnknownKeysInsideArrayOptionsFailWithoutWritingOutput() throws {
        let root=try OutputFiles.temporaryDirectory();defer{try? FileManager.default.removeItem(at:root)}
        let input=root.appendingPathComponent("clip.srt"),destination=root.appendingPathComponent("Out")
        try FileManager.default.createDirectory(at:destination,withIntermediateDirectories:true)
        try Data("1\n00:00:00,125 --> 00:00:01,250\nHi\n".utf8).write(to:input)
        func json(_ object:[String:Any]) throws -> String { String(decoding:try JSONSerialization.data(withJSONObject:object),as:UTF8.self) }
        let rect:[String:Any]=["x":1,"y":1,"width":10,"height":10]
        for options in [["imageAnnotations":[["kind":"rectangle","rect":rect,"colour":"#000000"]]],["videoRedactions":[["rect":rect,"start":0,"ende":2]]],["imageAnnotations":[["kind":"freehand","rect":rect,"points":[["x":1,"y":1,"z":3]]]]]] as [[String:Any]] {
            XCTAssertEqual(NashiCommandLine.run(arguments:["nashi-cli","convert","vtt",input.path,"--options",try json(options.merging(["outputDirectory":destination.path]){$1})]),1)
        }
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath:destination.path),[])
        XCTAssertEqual(NashiCommandLine.run(arguments:["nashi-cli","convert","vtt",input.path,"--options",try json(["outputDirectory":destination.path,"imageAnnotations":[["kind":"freehand","rect":rect,"color":"#000000","fillColor":NSNull(),"points":[["x":1,"y":1]]]],"videoRedactions":[["rect":rect,"start":0]]])]),0)
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath:destination.path),["clip.vtt"])
    }
    func testRelativeOutputDirectoryWithColonIsAPath() throws {
        let root=try OutputFiles.temporaryDirectory();defer{try? FileManager.default.removeItem(at:root)}
        let files=FileManager.default,previous=files.currentDirectoryPath
        XCTAssertTrue(files.changeCurrentDirectoryPath(root.path));defer{_=files.changeCurrentDirectoryPath(previous)}
        try Data("1\n00:00:00,125 --> 00:00:01,250\nHi\n".utf8).write(to:root.appendingPathComponent("clip.srt"))
        // Finder shows ':' in a folder name as '/', so "Q3/2024" is stored as "Q3:2024".
        try files.createDirectory(at:root.appendingPathComponent("Q3:2024"),withIntermediateDirectories:true)
        XCTAssertEqual(NashiCommandLine.run(arguments:["nashi-cli","convert","vtt","clip.srt","--options","{\"outputDirectory\":\"Q3:2024\"}"]),0)
        XCTAssertEqual(try files.contentsOfDirectory(atPath:root.appendingPathComponent("Q3:2024").path),["clip.vtt"])
    }
    func testUsageGoesToStandardErrorAndListsEveryCommand() throws {
        let root=try OutputFiles.temporaryDirectory();defer{try? FileManager.default.removeItem(at:root)}
        let out=root.appendingPathComponent("out"),err=root.appendingPathComponent("err")
        fflush(stdout);fflush(stderr)
        let savedOut=dup(1),savedErr=dup(2)
        let o=open(out.path,O_CREAT|O_WRONLY|O_TRUNC,0o600),e=open(err.path,O_CREAT|O_WRONLY|O_TRUNC,0o600)
        dup2(o,1);dup2(e,2);close(o);close(e)
        let code=NashiCommandLine.run(arguments:["nashi-cli"])
        fflush(stdout);fflush(stderr)
        dup2(savedOut,1);dup2(savedErr,2);close(savedOut);close(savedErr)
        XCTAssertEqual(code,64)
        XCTAssertEqual(try Data(contentsOf:out),Data())
        let usage=try String(contentsOf:err,encoding:.utf8)
        for word in ["convert FORMAT","tool TOOL_ID","inspect FILE","catalog","capabilities FORMAT","dependencies","--options JSON","--json"] { XCTAssertTrue(usage.contains(word),word) }
    }
    func testMisspelledCommandOrToolWithFilesIsAUsageError() throws {
        let root=try OutputFiles.temporaryDirectory();defer{try? FileManager.default.removeItem(at:root)}
        let input=root.appendingPathComponent("clip.srt"),err=root.appendingPathComponent("err")
        try "1\n00:00:00,000 --> 00:00:01,000\nHi\n".write(to:input,atomically:true,encoding:.utf8)
        let cases:[([String],String)]=[
            (["covnert","vtt",input.path],"Unknown command: covnert\n"),
            (["tool","removeMetdata",input.path],"Unknown tool: removeMetdata\n"),
            // The command is wrong whatever the options say, so that is what gets reported.
            (["covnert","vtt",input.path,"--options","{"],"Unknown command: covnert\n"),
            // Listed commands with the wrong arguments get the usage alone, not "Unknown command".
            (["inspect",input.path,"--json"],"Usage: "),
            (["catalog","a","b"],"Usage: "),
            (["dependencies","a","b"],"Usage: "),
        ]
        for (arguments,named) in cases {
            fflush(stderr);let savedErr=dup(2),e=open(err.path,O_CREAT|O_WRONLY|O_TRUNC,0o600);dup2(e,2);close(e)
            let code=NashiCommandLine.run(arguments:["nashi-cli"]+arguments)
            fflush(stderr);dup2(savedErr,2);close(savedErr)
            XCTAssertEqual(code,64,arguments.joined(separator:" "))
            let message=try String(contentsOf:err,encoding:.utf8)
            XCTAssertTrue(message.hasPrefix(named),message);XCTAssertTrue(message.contains("tool TOOL_ID"),message)
            XCTAssertFalse(named=="Usage: " && message.contains("Unknown"),message)
        }
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath:root.path).sorted(),["clip.srt","err"])
    }
    func testResultsThatCannotBeWrittenToStandardOutputFailTheRun() throws {
        let root=try OutputFiles.temporaryDirectory();defer{try? FileManager.default.removeItem(at:root)}
        let err=root.appendingPathComponent("err")
        func run(_ arguments:[String],stdoutWritable:Bool)->Int32 {
            fflush(stdout);fflush(stderr)
            let savedOut=dup(1),savedErr=dup(2)
            // A read-only descriptor makes every write fail, like a full disk.
            let o=stdoutWritable ? open("/dev/null",O_WRONLY):open("/dev/null",O_RDONLY),e=open(err.path,O_CREAT|O_WRONLY|O_TRUNC,0o600)
            dup2(o,1);dup2(e,2);close(o);close(e)
            let code=NashiCommandLine.run(arguments:arguments)
            fflush(stdout);fflush(stderr);clearerr(stdout)
            dup2(savedOut,1);dup2(savedErr,2);close(savedOut);close(savedErr)
            return code
        }
        XCTAssertEqual(run(["nashi-cli","catalog"],stdoutWritable:true),0)
        XCTAssertEqual(run(["nashi-cli","catalog"],stdoutWritable:false),1)
        XCTAssertTrue(try String(contentsOf:err,encoding:.utf8).contains("standard output"))
        let input=root.appendingPathComponent("blank.png")
        let context=try XCTUnwrap(CGContext(data:nil,width:8,height:8,bitsPerComponent:8,bytesPerRow:32,space:CGColorSpace(name:CGColorSpace.sRGB)!,bitmapInfo:CGImageAlphaInfo.premultipliedLast.rawValue))
        try ImageEngine.write(XCTUnwrap(context.makeImage()),to:input)
        XCTAssertEqual(run(["nashi-cli","inspect",input.path],stdoutWritable:true),0)
        XCTAssertEqual(run(["nashi-cli","inspect",input.path],stdoutWritable:false),1)
    }
}
