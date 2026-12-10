import Foundation

/// Reads a video's transcript in the language it is spoken in, as plain text.
/// Uploaded subtitles come first, then the site's automatic captions of the
/// original audio. Translated tracks are never used: they are machine
/// translations and the first ones a site rate-limits.
public enum WebTranscript {
    public struct Track:Equatable,Sendable {
        public let language:String
        public let automatic:Bool
        public init(language:String,automatic:Bool) { self.language=language;self.automatic=automatic }
    }

    static let missing="This video has no subtitles or automatic captions in its own language."

    /// Picks the track in the video's own language from yt-dlp metadata.
    public static func chooseTrack(language:String?,subtitles:[String],automatic:[String])->Track? {
        let manual=subtitles.filter{$0 != "live_chat"}
        func primary(_ code:String)->String { String(code.lowercased().split(separator:"-").first ?? "") }
        if let language=language?.trimmingCharacters(in:.whitespaces),!language.isEmpty {
            let base=primary(language)
            if let exact=manual.first(where:{$0.lowercased()==language.lowercased()}) { return Track(language:exact,automatic:false) }
            if let regional=manual.first(where:{primary($0)==base}) { return Track(language:regional,automatic:false) }
            for key in ["\(language)-orig","\(base)-orig",language,base] {
                if let found=automatic.first(where:{$0.lowercased()==key.lowercased()}) { return Track(language:found,automatic:true) }
            }
            // A known language with no track of its own: any other track would be another language.
            return nil
        }
        // Without a declared language, the original-audio captions still name it.
        if let original=automatic.first(where:{$0.hasSuffix("-orig")}) { return Track(language:original,automatic:true) }
        if manual.count==1 { return Track(language:manual[0],automatic:false) }
        return nil
    }

    static func chooseTrack(metadata data:Data)throws->Track? { try choose(metadata:data)?.track }

    /// The chosen track and the caption files the site lists for it.
    static func choose(metadata data:Data)throws->(track:Track,files:[[String:Any]])? {
        guard let root=try JSONSerialization.jsonObject(with:data) as? [String:Any] else { throw NashiError.failed("The site did not return readable media details.") }
        if root["is_live"] as? Bool==true || ["is_live","is_upcoming"].contains(root["live_status"] as? String ?? "") { throw NashiError.unsupported("This is a live or upcoming stream. Use a finished video link.") }
        let subtitles=root["subtitles"] as? [String:Any] ?? [:],automatic=root["automatic_captions"] as? [String:Any] ?? [:]
        guard let track=chooseTrack(language:root["language"] as? String,subtitles:subtitles.keys.sorted(),automatic:automatic.keys.sorted()) else { return nil }
        return (track,((track.automatic ? automatic:subtitles)[track.language] as? [[String:Any]]) ?? [])
    }

    /// The caption file to read directly, json3 first. Only YouTube's own HTTPS hosts are fetched.
    static func directCaptionURL(_ files:[[String:Any]])->(url:URL,ext:String)? {
        for ext in ["json3","vtt","srt"] {
            for file in files where file["ext"] as? String==ext {
                guard let text=file["url"] as? String,let url=URL(string:text),url.scheme=="https",
                      let host=url.host?.lowercased(),host=="youtube.com" || host.hasSuffix(".youtube.com") else { continue }
                return (url,ext)
            }
        }
        return nil
    }

    static func text(_ data:Data,ext:String)throws->String {
        ext=="json3" ? try text(fromJSON3:data):text(fromCaptions:String(decoding:data,as:UTF8.self))
    }

    /// YouTube's json3 captions: one event per cue, words in segments.
    /// A pause of two seconds or more between uploaded cues starts a new paragraph.
    public static func text(fromJSON3 data:Data)throws->String {
        guard let root=try JSONSerialization.jsonObject(with:data) as? [String:Any],let events=root["events"] as? [[String:Any]] else { throw NashiError.failed("The transcript could not be read.") }
        var paragraphs:[String]=[],current:[String]=[],previousEnd:Int?
        for event in events {
            guard let segments=event["segs"] as? [[String:Any]] else { continue }
            let piece=clean(segments.compactMap{$0["utf8"] as? String}.joined())
            guard !piece.isEmpty else { continue }
            let start=(event["tStartMs"] as? NSNumber)?.intValue ?? 0,duration=(event["dDurationMs"] as? NSNumber)?.intValue ?? 0
            if let previousEnd,start-previousEnd>=2000,!current.isEmpty { paragraphs.append(current.joined(separator:" "));current=[] }
            appendCue(piece,to:&current);previousEnd=max(previousEnd ?? 0,start+duration)
        }
        if !current.isEmpty { paragraphs.append(current.joined(separator:" ")) }
        return paragraphs.joined(separator:"\n\n")
    }

    /// WebVTT or SRT: drops headers, comment and style blocks, cue identifiers, timings,
    /// tags and the rolling repeats of automatic captions, where each cue starts with the previous line.
    public static func text(fromCaptions source:String)->String {
        let lines=source.replacingOccurrences(of:"\r\n",with:"\n").replacingOccurrences(of:"\r",with:"\n").components(separatedBy:"\n")
        var output:[String]=[],skippingBlock=lines.first?.hasPrefix("WEBVTT")==true
        for (index,raw) in lines.enumerated() {
            let line=raw.trimmingCharacters(in:.whitespaces)
            if line.isEmpty { skippingBlock=false;continue }
            if skippingBlock { continue }
            let startsBlock=index==0 || lines[index-1].trimmingCharacters(in:.whitespaces).isEmpty
            if startsBlock,let keyword=line.split(separator:" ",maxSplits:1).first,["NOTE","STYLE","REGION"].contains(String(keyword)) { skippingBlock=true;continue }
            if line.contains("-->") { continue }
            // The line directly above a timing line names the cue (SRT numbers, any WebVTT identifier); text follows the timing line.
            if index+1<lines.count,lines[index+1].contains("-->") { continue }
            let text=clean(line.replacingOccurrences(of:"<[^>]*>",with:"",options:.regularExpression))
            if !text.isEmpty { appendCue(text,to:&output) }
        }
        return output.joined(separator:" ")
    }

    /// Adds a cue's text unless it repeats the previous one. A cue that only extends the
    /// previous one ("Hello world", then "Hello world again") replaces it.
    static func appendCue(_ text:String,to output:inout [String]) {
        if let last=output.last {
            if text==last { return }
            if text.hasPrefix(last+" ") { output[output.count-1]=text;return }
        }
        output.append(text)
    }

    private static func clean(_ text:String)->String {
        let decoded=text.replacingOccurrences(of:"&nbsp;",with:" ").replacingOccurrences(of:"&lt;",with:"<").replacingOccurrences(of:"&gt;",with:">")
            .replacingOccurrences(of:"&quot;",with:"\"").replacingOccurrences(of:"&#39;",with:"'").replacingOccurrences(of:"&amp;",with:"&")
        return decoded.split(whereSeparator:{$0.isWhitespace || $0.isNewline}).joined(separator:" ")
    }

    /// Fetches the transcript of a public video link. Nothing is kept on disk.
    public static func fetch(_ url:URL,token:CancellationToken = .init(),progress:ProgressHandler? = nil)async throws->String {
        let url=try WebDownloadEngine.link(url.absoluteString);try token.check()
        let directory=FileManager.default.temporaryDirectory.appendingPathComponent("nashi-transcript-\(UUID().uuidString)",isDirectory:true)
        try FileManager.default.createDirectory(at:directory,withIntermediateDirectories:true)
        defer { try? FileManager.default.removeItem(at:directory) }
        progress?(-1,"Reading video details…")
        let inspect=try WebDownloadEngine.baseArguments()+["--skip-download","--dump-single-json","--no-progress","--",url.absoluteString]
        let metadata=try await Task.detached { try WebDownloadProcess.run(Dependencies.executable("yt-dlp"),inspect,token:token,timeout:100) }.value
        try token.check();try Task.checkCancellation()
        guard let (track,captions)=try choose(metadata:metadata) else { throw NashiError.unsupported(missing) }
        progress?(-1,"Copying transcript…")
        // Starting yt-dlp again costs seconds; the caption file it would fetch is one HTTPS request.
        if let direct=directCaptionURL(captions),let text=try? await download(direct.url,ext:direct.ext,token:token),!text.isEmpty { return text }
        try token.check();try Task.checkCancellation()
        // Keys become a regular expression for --sub-langs; accept only plain language tags.
        guard track.language.utf8.allSatisfy({(65...90).contains($0) || (97...122).contains($0) || (48...57).contains($0) || $0==45 || $0==95}) else { throw NashiError.unsupported(missing) }
        let info=directory.appendingPathComponent("info.json");try metadata.write(to:info)
        let arguments=try WebDownloadEngine.baseArguments()+["--load-info-json",info.path,"--skip-download",track.automatic ? "--write-auto-subs":"--write-subs",
            "--sub-langs","^\(track.language)$","--sub-format","json3/vtt/srt/best","--no-progress",
            "--paths","home:\(directory.path)","--paths","temp:\(directory.path)","--output",directory.appendingPathComponent("transcript.%(ext)s").path]
        _=try await Task.detached { try WebDownloadProcess.run(Dependencies.executable("yt-dlp"),arguments,token:token,timeout:100) }.value
        try token.check();try Task.checkCancellation()
        let files=(try? FileManager.default.contentsOfDirectory(at:directory,includingPropertiesForKeys:[.fileSizeKey])) ?? []
        guard let file=files.first(where:{$0.lastPathComponent.hasPrefix("transcript.") && $0.pathExtension != "json"}),
              ((try? file.resourceValues(forKeys:[.fileSizeKey]).fileSize) ?? 0)<=32_000_000 else { throw NashiError.unsupported(missing) }
        let text=try text(Data(contentsOf:file),ext:file.pathExtension)
        guard !text.isEmpty else { throw NashiError.unsupported(missing) }
        return text
    }

    private static func download(_ url:URL,ext:String,token:CancellationToken)async throws->String {
        var request=URLRequest(url:url,timeoutInterval:20);request.httpShouldHandleCookies=false
        let session=URLSession(configuration:.ephemeral);defer { session.invalidateAndCancel() }
        let task=Task { try await session.data(for:request) }
        // Cancelling from the progress toast stops the request too.
        // Checks its own cancellation: the request finishing does not cancel `task`, so looping on that never ends.
        let watcher=Task { while !Task.isCancelled { if token.isCancelled { task.cancel();return };try? await Task.sleep(nanoseconds:200_000_000) } }
        defer { watcher.cancel() }
        let (data,response)=try await task.value
        try token.check()
        guard (response as? HTTPURLResponse)?.statusCode==200,data.count<=32_000_000 else { throw NashiError.failed("The transcript could not be read.") }
        return try text(data,ext:ext)
    }
}
