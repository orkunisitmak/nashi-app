import Foundation

/// A malformed command line: the caller asked for something the command does
/// not accept. Separated from a failed operation so the process can exit with
/// the usual usage status (64) instead of 1.
struct UsageError: LocalizedError {
    let message: String
    init(_ message: String) { self.message = message }
    var errorDescription: String? { message }
}

public enum NashiCommandLine {
    public static func run(arguments args:[String] = CommandLine.arguments) -> Int32 {
do {
    if args.count==2,args[1]=="catalog" {
        let data=try JSONSerialization.data(withJSONObject:["conversionMatrix":FeatureCatalog.conversionMatrix,"tools":ToolKind.allCases.map(\.rawValue)],options:[.prettyPrinted,.sortedKeys]);print(String(decoding:data,as:UTF8.self));return flushResults()
    }
    if args.count>=2,args[1]=="capabilities" {
        guard args.count==3 || (args.count==4 && args[3]=="--multiple") else { throw UsageError("Usage: nashi-cli capabilities FORMAT [--multiple]") }
        guard let summary=capabilities(format:args[2],multiple:args.count==4) else { throw NashiError.invalidInput("Unknown format. Run nashi-cli catalog for the formats Nashi reads.") }
        print(String(decoding:try JSONSerialization.data(withJSONObject:summary,options:[.prettyPrinted,.sortedKeys]),as:UTF8.self));return flushResults()
    }
    if args.count==3,args[1]=="inspect" {
        let input=URL(fileURLWithPath:args[2]),category=FileCategory.detect(input)
        // Categories without a reader would otherwise report a missing path as success.
        guard FileManager.default.fileExists(atPath:input.path) else { throw NashiError.invalidInput("File not found: \(input.lastPathComponent)") }
        var result:[String:Any]=["category":category.rawValue]
        switch category {
        case .image:let cg=try ImageEngine.load(input);result["width"]=cg.width;result["height"]=cg.height
        case .pdf:let pdf=try PDFEngine.open(input);result["pages"]=pdf.pageCount;result["text"]=pdf.string ?? ""
        case .audio,.video:let info=try MediaEngine.inspect(input);result["duration"]=info.duration;result["hasAudio"]=info.hasAudio;result["hasVideo"]=info.hasVideo;result["width"]=info.video?.width;result["height"]=info.video?.height;result["channels"]=info.audio?.channels
        default:break
        }
        print(String(decoding:try JSONSerialization.data(withJSONObject:result,options:.sortedKeys),as:UTF8.self));return flushResults()
    }
    if args.count==2,args[1]=="dependencies" {
        // Every tool is reported, so one missing tool does not hide where the others are.
        let report=dependencyReport { try? Dependencies.executable($0) }
        print(String(decoding:try JSONSerialization.data(withJSONObject:report.json,options:.sortedKeys),as:UTF8.self))
        let written=flushResults()
        guard report.missing.isEmpty else { fputs("Missing tools: \(report.missing.joined(separator:", ")).\n",stderr);return 1 }
        return written
    }
    if args.count>=3,args[1]=="hash" {
        var algorithm=FileHasher.Algorithm.sha256,algorithmWasGiven=false,paths:[String]=[],verify:String?,jsonOutput=false,index=2
        while index<args.count {
            switch args[index] {
            case "--algorithm":
                guard index+1<args.count,let value=FileHasher.Algorithm(rawValue:args[index+1].lowercased()) else { throw UsageError("Unknown algorithm. Use sha256, sha512 or md5.") }
                algorithm=value;algorithmWasGiven=true;index+=2
            case "--verify":
                guard index+1<args.count else { throw UsageError("--verify needs a checksum file.") }
                guard verify==nil else { throw UsageError("--verify takes one checksum file.") }
                verify=args[index+1];index+=2
            case "--json": jsonOutput=true;index+=1
            default: paths.append(args[index]);index+=1
            }
        }
        if let verify {
            // `--verify` checks the list, so extra file arguments would be ignored silently.
            guard paths.isEmpty else { throw UsageError("hash --verify checks a checksum file, so it takes no other file arguments.") }
            guard !jsonOutput else { throw UsageError("--json is not available with --verify.") }
            let checksumFile=URL(fileURLWithPath:verify)
            guard FileManager.default.fileExists(atPath:checksumFile.path) else { throw NashiError.invalidInput("File not found: \(checksumFile.lastPathComponent)") }
            // Relative paths in a checksum file resolve next to that file, as `shasum -c` does.
            let base=checksumFile.deletingLastPathComponent()
            var entries:[(digest:String,path:String)]=[],damaged:[String]=[]
            // `split(separator:"\n")` sees "\r\n" as one Character and would keep a CRLF list whole.
            for line in try String(contentsOf:checksumFile,encoding:.utf8).split(whereSeparator:\.isNewline) {
                switch FileHasher.parseChecksumLine(String(line)) {
                case .ignored: break
                case .entry(let digest,let path): entries.append((digest,path))
                case .damaged(let text): damaged.append(text)
                }
            }
            var selected=algorithm
            if !algorithmWasGiven,let first=entries.first {
                // `--verify SHA512SUMS` without `--algorithm` should not report corruption.
                guard let inferred=FileHasher.algorithm(forDigestLength:first.digest.count) else {
                    throw UsageError("Cannot tell the algorithm from a \(first.digest.count)-character digest. Pass --algorithm.")
                }
                selected=inferred
            }
            let expected=FileHasher.digestLength(selected)
            var failures=0
            for entry in entries {
                guard entry.digest.count==expected else {
                    print("FAILED \(entry.path) (digest has \(entry.digest.count) characters; \(selected.rawValue) uses \(expected))")
                    failures+=1
                    continue
                }
                let file=entry.path.hasPrefix("/") ? URL(fileURLWithPath:entry.path):base.appendingPathComponent(entry.path)
                let actual=(try? FileHasher.digest(of:file.standardizedFileURL,algorithm:selected))?.lowercased()
                let matches=actual==entry.digest
                if !matches { failures+=1 }
                print("\(matches ? "OK":"FAILED") \(entry.path)")
            }
            for text in damaged {
                let shown=text.count>120 ? String(text.prefix(120))+"…":text
                print("FAILED \(shown) (not a checksum line)")
                failures+=1
            }
            let checked=entries.count+damaged.count
            guard checked>0 else { throw NashiError.invalidInput("No checksum lines found in \(checksumFile.lastPathComponent).") }
            fputs(failures==0 ? "All \(checked) checksums matched.\n":"\(failures) of \(checked) checksums failed.\n",stderr)
            return failures==0 ? flushResults():1
        }
        guard !paths.isEmpty else { throw UsageError("hash needs at least one file.") }
        var files:[[String:String]]=[]
        for path in paths {
            let url=URL(fileURLWithPath:path),digest=try FileHasher.digest(of:url,algorithm:algorithm)
            files.append(["path":url.path,"hash":digest])
            if !jsonOutput { print("\(digest)  \(url.path)") }
        }
        if jsonOutput { print(String(decoding:try JSONSerialization.data(withJSONObject:["algorithm":algorithm.rawValue,"files":files],options:[.sortedKeys]),as:UTF8.self)) }
        return flushResults()
    }
    guard args.count>=4 else { fputs(usage,stderr);return 64 }
    // The command is checked before its options, so a misspelled command or tool id is reported
    // as such, and a listed command given the wrong arguments (`inspect clip.srt --json`) only gets the usage.
    let operation:Operation
    if args[1]=="convert" { operation = .convert(args[2]) }
    else if args[1]=="tool",let kind=ToolKind(rawValue:args[2]) { operation = .tool(kind) }
    else if args[1]=="tool" { fputs("Unknown tool: \(args[2])\n"+usage,stderr);return 64 }
    else if listedCommands.contains(args[1]) { fputs(usage,stderr);return 64 }
    else { fputs("Unknown command: \(args[1])\n"+usage,stderr);return 64 }
    var options=OperationOptions(), paths=Array(args.dropFirst(3))
    let jsonOutput=paths.contains("--json");paths.removeAll{$0=="--json"}
    if let i=paths.firstIndex(of:"--options"),i+1<paths.count {
        // Missing keys keep defaults via a JSON overlay encoded from defaults.
        guard var supplied=try JSONSerialization.jsonObject(with:Data(paths[i+1].utf8)) as? [String:Any] else { throw NashiError.invalidInput("Options must be a JSON object.") }
        // The parser turns a too-large negative number into -infinity, which re-encoding raises on.
        guard JSONSerialization.isValidJSONObject(supplied) else { throw NashiError.invalidInput("Options must contain only finite numbers.") }
        normalizeFileURLs(&supplied)
        var defaults=try JSONSerialization.jsonObject(with:JSONEncoder().encode(options)) as! [String:Any]
        let optionalDefaults:[String:Data]=[
            "imageMetadata":try JSONEncoder().encode(ImageMetadataOptions()),
            "imageFrame":try JSONEncoder().encode(ImageFrameOptions()),
            "imageRedaction":try JSONEncoder().encode(ImageRedactionOptions()),
            "collage":try JSONEncoder().encode(CollageOptions())
        ]
        for (key,data) in optionalDefaults where supplied[key] is [String:Any] { defaults[key]=try JSONSerialization.jsonObject(with:data) }
        options=try JSONDecoder().decode(OperationOptions.self,from:JSONSerialization.data(withJSONObject:mergeDefaults(defaults,with:supplied)));paths.removeSubrange(i...i+1)
        // The decoder drops keys it does not know, so a misspelled option would silently fall back to its default.
        if let key=unknownKey(supplied,in:try JSONSerialization.jsonObject(with:JSONEncoder().encode(options)) as? [String:Any] ?? [:]) { throw NashiError.invalidInput("Unknown option: \(key)") }
    }
    // Ctrl-C, a closed terminal or a supervisor's SIGTERM cancels the job, so its tools are
    // stopped and its hidden staging folder is removed instead of left in the output folder.
    let interruption=Interruption();defer { interruption.stop() }
    let outputs:[URL]
    do { outputs=try ConversionEngine.run(ConversionRequest(inputs:paths.map{URL(fileURLWithPath:$0)},operation:operation,options:options),token:interruption.token) }
    catch where interruption.signal != 0 { fputs("Interrupted. No files were saved.\n",stderr);return 128+interruption.signal }
    if jsonOutput { print(String(decoding:try JSONEncoder().encode(outputs.map(\.path)),as:UTF8.self)) }
    else { for url in outputs { print(url.path) } }
    return flushResults()
} catch let error as UsageError { fputs("\(error.message)\n",stderr);return 64 } catch { fputs("\(error.localizedDescription)\n",stderr);return 1 }

    }

    /// The conversion targets and tools the wheel offers for one file of a format, or for several
    /// with `multiple`. Looked up by name only: no path is built or read. Nil for an unknown format.
    public static func capabilities(format raw:String,multiple:Bool=false)->[String:Any]? {
        let format=FeatureCatalog.normalizedExtension(raw.hasPrefix(".") ? String(raw.dropFirst()):raw)
        guard FeatureCatalog.conversionMatrix[format] != nil else { return nil }
        let selection=Array(repeating:format,count:multiple ? 2:1)
        return [
            "format":format,
            "multiple":multiple,
            "destinations":FeatureCatalog.formats(forExtensions:selection),
            "tools":FeatureCatalog.tools(forExtensions:selection).map(\.rawValue),
        ]
    }
    /// The external tools Nashi runs, including the ones its setup downloads.
    static let dependencyNames=["deno","exiftool","ffmpeg","ffprobe","soffice","yt-dlp"]
    /// Maps each tool to its path, or to null when it cannot be found.
    static func dependencyReport(resolve:(String)->URL?)->(json:[String:Any],missing:[String]) {
        var json:[String:Any]=[:],missing:[String]=[]
        for name in dependencyNames {
            if let url=resolve(name) { json[name]=url.path } else { json[name]=NSNull();missing.append(name) }
        }
        return (json,missing)
    }
    private static let usage="Usage: nashi-cli convert FORMAT FILE... [--options JSON] [--json]\n       nashi-cli tool TOOL_ID FILE... [--options JSON] [--json]\n       nashi-cli inspect FILE\n       nashi-cli hash FILE... [--algorithm sha256|sha512|md5] [--json]\n       nashi-cli hash --verify CHECKSUMS [--algorithm sha256|sha512|md5]\n       nashi-cli catalog\n       nashi-cli capabilities FORMAT [--multiple]\n       nashi-cli dependencies\n"
    /// Commands in the usage text besides `convert` and `tool`, which take their own arguments.
    private static let listedCommands:Set<String>=["inspect","hash","catalog","capabilities","dependencies"]
    /// Scripts read results from stdout; a write that failed (full disk, unwritable descriptor) must not exit 0.
    private static func flushResults()->Int32 {
        guard fflush(stdout) != 0 || ferror(stdout) != 0 else { return 0 }
        clearerr(stdout);fputs("The results could not be written to standard output.\n",stderr);return 1
    }
    private static func unknownKey(_ supplied:[String:Any],in decoded:[String:Any],prefix:String="")->String? {
        for (key,value) in supplied.sorted(by:{$0.key<$1.key}) where !(value is NSNull) {
            guard let known=decoded[key] else { return prefix+key }
            if let value=value as? [String:Any],let known=known as? [String:Any],let nested=unknownKey(value,in:known,prefix:prefix+key+".") { return nested }
            // Objects in arrays (annotations, redactions, points) are decoded the same way.
            if let value=value as? [Any],let known=known as? [Any] {
                for (i,(item,decoded)) in zip(value,known).enumerated() {
                    if let item=item as? [String:Any],let decoded=decoded as? [String:Any],let nested=unknownKey(item,in:decoded,prefix:prefix+key+"[\(i)].") { return nested }
                }
            }
        }
        return nil
    }
    /// Turns SIGINT, SIGTERM and SIGHUP into cancellation for one job. A signal the caller
    /// already ignores (a background job of a script, nohup) stays ignored.
    private final class Interruption:@unchecked Sendable {
        let token=CancellationToken()
        private let lock=NSLock()
        private var received:Int32=0
        private var handled:[(Int32,sigaction,DispatchSourceSignal)]=[]
        init() {
            for value in [SIGINT,SIGTERM,SIGHUP] {
                var current=sigaction();sigaction(value,nil,&current)
                guard unsafeBitCast(current.__sigaction_u.__sa_handler,to:Int.self) != unsafeBitCast(SIG_IGN,to:Int.self) else { continue }
                let source=DispatchSource.makeSignalSource(signal:value,queue:.global())
                source.setEventHandler { [self] in
                    lock.lock();if received==0 { received=value };lock.unlock()
                    token.cancel()
                    // Children that do not poll the token stop too, as when the app quits.
                    ProcessRunner.terminateAll()
                }
                source.resume();Darwin.signal(value,SIG_IGN);handled.append((value,current,source))
            }
        }
        var signal:Int32 { lock.lock();defer { lock.unlock() };return received }
        func stop() { for (value,previous,source) in handled { var previous=previous;sigaction(value,&previous,nil);source.cancel() };handled=[] }
    }

    private static func mergeDefaults(_ defaults:[String:Any],with supplied:[String:Any])->[String:Any] {
        defaults.merging(supplied) { old,new in
            if let old=old as? [String:Any],let new=new as? [String:Any] { return mergeDefaults(old,with:new) }
            return new
        }
    }
    private static func normalizeFileURLs(_ options:inout [String:Any]) {
        func fileURL(_ value:Any?)->Any? {
            // Only file URLs pass through; a relative name such as "Q3:2024" is a path, not a URL scheme.
            guard let value=value as? String,URL(string:value)?.isFileURL != true else { return value }
            return URL(fileURLWithPath:(value as NSString).expandingTildeInPath).absoluteString
        }
        for key in ["outputDirectory","visualizationImage"] { if let value=options[key] { options[key]=fileURL(value) } }
        for key in ["imageFrame","collage"] { if var settings=options[key] as? [String:Any],let value=settings["backgroundImage"] { settings["backgroundImage"]=fileURL(value);options[key]=settings } }
        if var annotations=options["imageAnnotations"] as? [[String:Any]] { for i in annotations.indices { if let value=annotations[i]["imageURL"] { annotations[i]["imageURL"]=fileURL(value) } };options["imageAnnotations"]=annotations }
    }
}
