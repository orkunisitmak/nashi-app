import Foundation
import ImageIO

/// How many files of a batch run at once. Only work that leaves most cores idle runs in parallel:
/// still images and audio encoders use about one core per file. Video encoders already use every
/// core, and PDF and document engines rely on frameworks that are not safe to call concurrently.
enum BatchConcurrency {
    private static let imageFormats:Set<String>=["jpg","jpeg","png","heic","heif","tiff","tif","bmp","webp","avif"]
    private static let audioFormats:Set<String>=["mp3","m4a","aac","wav","aiff","aif","flac","ogg","opus","wma"]
    static let limit=8

    static func width(for request:ConversionRequest,groups:Int,token:CancellationToken = .init(),cores:Int=ProcessInfo.processInfo.activeProcessorCount,memory:UInt64=ProcessInfo.processInfo.physicalMemory) throws->Int {
        guard groups>1,groups==request.inputs.count else { return 1 }
        let available=min(groups,limit,max(1,cores-2))
        let extensions=request.inputs.map{$0.pathExtension.lowercased()}
        let images=extensions.allSatisfy(imageFormats.contains),audio=extensions.allSatisfy(audioFormats.contains)
        switch request.operation {
        case .convert(let requested):
            let format=requested.lowercased().trimmingCharacters(in:CharacterSet(charactersIn:". "))
            if audio,audioFormats.contains(format) { return available }
            guard images,imageFormats.contains(format) else { return 1 }
        case .tool(.compress),.tool(.removeMetadata): guard images else { return 1 }
        default: return 1
        }
        // Keep the whole batch within a quarter of the memory, so huge scans still run one by one.
        var largest=1.0
        for input in request.inputs {
            try token.check()
            guard let bytes=memoryUse(input,options:request.options) else { return 1 }
            largest=max(largest,bytes)
        }
        return max(1,min(available,Int(Double(memory)/4/largest)))
    }

    /// Estimated from the header and the requested size, without decoding. Nil when the size is unknown.
    private static func memoryUse(_ url:URL,options:OperationOptions)->Double? {
        guard let source=CGImageSourceCreateWithURL(url as CFURL,nil),let properties=CGImageSourceCopyPropertiesAtIndex(source,0,nil) as? [CFString:Any],
              let width=properties[kCGImagePropertyPixelWidth] as? Double,let height=properties[kCGImagePropertyPixelHeight] as? Double,width>0,height>0 else { return nil }
        // A photo stored sideways swaps its sides, so a single requested side is scaled by the longer ratio.
        let ratio=max(width/height,height/width)
        let requested:Double
        switch (options.width.map(Double.init),options.height.map(Double.init)) {
        case (let w?,let h?): requested=w*h
        case (let side?,nil),(nil,let side?): requested=side*side*ratio
        case (nil,nil): requested=0
        }
        // The decoded image, its converted copy and the encoder's buffers take about 12 bytes a pixel.
        // Metadata edits read the whole file, and verify it with further copies.
        let file=((try? FileManager.default.attributesOfItem(atPath:url.resolvingSymlinksInPath().path))?[.size] as? NSNumber)?.doubleValue ?? 0
        return max(width*height,requested)*12+file*3
    }
}

/// Results and progress of a concurrent batch. Workers only queue their progress; `deliverProgress`
/// hands it to the caller's handler on the calling thread, one event at a time and outside the lock,
/// so a slow or main-thread handler cannot hold up a worker. The fraction never moves backwards.
final class BatchState:@unchecked Sendable {
    let token:CancellationToken
    private let condition=NSCondition()
    private let progress:ProgressHandler
    private var results:[Result<[URL],Error>?]
    private var fractions:[Double]
    private var events:[(Double,String)]=[]
    private var finished=0
    private var failure:Error?

    init(count:Int,token:CancellationToken,progress:@escaping ProgressHandler) {
        self.token=CancellationToken(parent:token);self.progress=progress
        results=Array(repeating:nil,count:count);fractions=Array(repeating:0,count:count)
    }
    func report(_ index:Int,_ value:Double,_ label:String) {
        condition.lock();defer { condition.unlock() }
        guard failure==nil else { return }
        if value.isFinite { fractions[index]=max(fractions[index],min(1,value)) }
        events.append((overall,"File \(index+1) of \(results.count) · \(label)"));condition.signal()
    }
    func finish(_ index:Int,_ result:Result<[URL],Error>) {
        condition.lock();defer { condition.signal();condition.unlock() }
        results[index]=result;finished+=1
        switch result {
        case .success:
            guard failure==nil else { return }
            fractions[index]=1
            events.append((overall,"Prepared \(finished) of \(results.count) files"))
        case .failure(let error):
            // Files stopped because of this failure report a cancellation of their own; keep the cause.
            if failure==nil { failure=error;events=[];token.cancel() }
        }
    }
    /// Returns once every file has finished.
    func deliverProgress() {
        while true {
            condition.lock()
            while events.isEmpty,finished<results.count { condition.wait() }
            let pending=events,done=finished==results.count;events=[]
            condition.unlock()
            for (value,label) in pending { progress(value,label) }
            if done { return }
        }
    }
    func outputs() throws -> [[URL]] {
        condition.lock();defer { condition.unlock() }
        if let failure { throw failure }
        return try results.map { result in
            guard let result else { throw NashiError.failed("A completed export could not be located.") }
            return try result.get()
        }
    }
    /// Unknown until some file has measurable progress, like a single file.
    private var overall:Double {
        let sum=fractions.reduce(0,+)
        return sum>0 ? sum/Double(fractions.count)*0.98:OperationProgress.indeterminate
    }
}
