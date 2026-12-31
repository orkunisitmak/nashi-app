import XCTest
import CoreGraphics
import ImageIO
@testable import NashiCore

final class ConcurrentBatchTests:XCTestCase {
    private var root:URL!
    override func setUpWithError() throws { root=try OutputFiles.temporaryDirectory() }
    override func tearDownWithError() throws { try? FileManager.default.removeItem(at:root) }

    private final class Events:@unchecked Sendable {
        private let lock=NSLock()
        private var storage:[(Double,String)]=[],active=0
        private(set) var overlapped=false
        func add(_ value:Double,_ label:String) {
            lock.lock();active+=1;if active>1 { overlapped=true };lock.unlock()
            usleep(200)
            lock.lock();storage.append((value,label));active-=1;lock.unlock()
        }
        var values:[(Double,String)] { lock.lock();defer { lock.unlock() };return storage }
    }
    /// Widths differ, so an output that belongs to another input is noticed.
    private func image(_ name:String,width:Int,artist:String?=nil,in folder:URL?=nil) throws -> URL {
        let context=try XCTUnwrap(CGContext(data:nil,width:width,height:20,bitsPerComponent:8,bytesPerRow:0,space:CGColorSpace(name:CGColorSpace.sRGB)!,bitmapInfo:CGImageAlphaInfo.premultipliedLast.rawValue))
        context.setFillColor(CGColor(red:1,green:0.3,blue:0,alpha:1));context.fill(CGRect(x:0,y:0,width:width,height:20))
        let url=(folder ?? root).appendingPathComponent(name)
        let metadata=artist.map { [kCGImagePropertyTIFFDictionary:[kCGImagePropertyTIFFArtist:$0]] as CFDictionary }
        try ImageEngine.write(XCTUnwrap(context.makeImage()),to:url,metadata:metadata)
        return url
    }
    private func request(_ inputs:[URL],_ operation:NashiCore.Operation)->ConversionRequest { .init(inputs:inputs,operation:operation) }

    func testOnlyIndependentSingleCoreWorkRunsConcurrently() throws {
        let photos=try (1...4).map { try image("\($0).jpg",width:20) }
        func width(_ inputs:[URL],_ operation:NashiCore.Operation,cores:Int=10,memory:UInt64=16<<30,options:OperationOptions = .init()) throws->Int {
            try BatchConcurrency.width(for:.init(inputs:inputs,operation:operation,options:options),groups:inputs.count,cores:cores,memory:memory)
        }
        func files(_ ext:String,_ count:Int)->[URL] { (0..<count).map { root.appendingPathComponent("\($0).\(ext)") } }
        XCTAssertEqual(try width(photos,.convert("png")),4)
        XCTAssertEqual(try width(files("wav",30),.convert("mp3")),BatchConcurrency.limit)
        XCTAssertEqual(try width(photos,.convert("png"),cores:2),1)
        XCTAssertEqual(try width([photos[0]],.convert("png")),1)
        XCTAssertEqual(try width(photos,.convert("pdf")),1)
        XCTAssertEqual(try width(files("mov",4),.convert("mp4")),1)
        XCTAssertEqual(try width(files("pdf",4),.tool(.compress)),1)
        XCTAssertEqual(try width(photos+files("pdf",1),.tool(.removeMetadata)),1)
        XCTAssertEqual(try width(photos,.convert("png"),memory:1),1)
        // The requested size counts, not only the size of the source.
        var enlarged=OperationOptions();enlarged.width=24_000;enlarged.height=24_000
        XCTAssertEqual(try width(photos,.tool(.compress)),4)
        XCTAssertEqual(try width(photos,.tool(.compress),options:enlarged),1)
        // A file whose size cannot be read is not assumed to be small.
        let unknown=root.appendingPathComponent("unknown.jpg");try Data("?".utf8).write(to:unknown)
        XCTAssertEqual(try width(photos+[unknown],.convert("png")),1)
        let token=CancellationToken();token.cancel()
        XCTAssertThrowsError(try BatchConcurrency.width(for:request(photos,.convert("png")),groups:4,token:token,cores:10))
    }

    func testConcurrentOutputsKeepInputOrderNamesMetadataAndSerialProgress() throws {
        let other=root.appendingPathComponent("Other",isDirectory:true)
        try FileManager.default.createDirectory(at:other,withIntermediateDirectories:true)
        var inputs=try (0..<8).map { try image("Photo \($0).jpg",width:20+$0,artist:"Artist \($0)") }
        inputs.append(try image("Photo 0.jpg",width:40,artist:"Artist 8",in:other))
        var options=OperationOptions();options.outputDirectory=root.appendingPathComponent("Exports",isDirectory:true)
        let events=Events()
        let outputs=try ConversionEngine.run(.init(inputs:inputs,operation:.convert("heic"),options:options)) { events.add($0,$1) }
        XCTAssertEqual(outputs.map(\.lastPathComponent),(0..<8).map{"Photo \($0).heic"}+["Photo 0 2.heic"])
        for (index,output) in outputs.enumerated() {
            XCTAssertEqual(try ImageEngine.load(output).width,index==8 ? 40:20+index)
            XCTAssertEqual(try ImageMetadataEngine.fields(output)["{TIFF}.Artist"],"Artist \(index)")
        }
        XCTAssertFalse(events.overlapped,"Progress handlers ran at the same time")
        let fractions=events.values.map(\.0).filter{$0>=0}
        XCTAssertTrue(zip(fractions,fractions.dropFirst()).allSatisfy{$0<=$1},"\(fractions)")
        XCTAssertEqual(fractions.last,1)
        XCTAssertTrue(events.values.contains{$0.1=="Prepared 9 of 9 files"})
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath:options.outputDirectory!.path).count,9)
    }

    func testOneBrokenFileReportsItsOwnErrorAndPublishesNothing() throws {
        let source=root.appendingPathComponent("0.wav")
        try ProcessRunner.run(Dependencies.executable("ffmpeg"),["-v","error","-f","lavfi","-i","sine=duration=2","-c:a","pcm_s16le",source.path])
        var inputs=[source]
        for index in 1..<6 { let copy=root.appendingPathComponent("\(index).wav");try FileManager.default.copyItem(at:source,to:copy);inputs.append(copy) }
        let broken=root.appendingPathComponent("Broken.wav");try Data("not audio".utf8).write(to:broken);inputs.insert(broken,at:3)
        let request=ConversionRequest(inputs:inputs,operation:.convert("mp3"),options:{ var o=OperationOptions();o.outputDirectory=root.appendingPathComponent("Exports",isDirectory:true);return o }())
        XCTAssertGreaterThan(try BatchConcurrency.width(for:request,groups:inputs.count,cores:10),1)
        let token=CancellationToken()
        XCTAssertThrowsError(try ConversionEngine.run(request,token:token)) { error in
            if case NashiError.cancelled=error { XCTFail("The cause was hidden by the cancellation of the other files") }
        }
        // AppState shows no error for a job whose own token is cancelled.
        XCTAssertFalse(token.isCancelled)
        XCTAssertFalse(FileManager.default.fileExists(atPath:root.appendingPathComponent("Exports").path))
    }

    func testProgressArrivesOnTheCallingThread() throws {
        let inputs=try (0..<4).map { try image("\($0).jpg",width:20) }
        var options=OperationOptions();options.outputDirectory=root.appendingPathComponent("Exports",isDirectory:true);options.preserveMetadata=false
        let caller=Thread.current,events=Events()
        _=try ConversionEngine.run(.init(inputs:inputs,operation:.convert("png"),options:options)) { value,_ in events.add(value,Thread.current===caller ? "caller":"other") }
        XCTAssertEqual(Set(events.values.map(\.1)),["caller"])
    }

    func testCancellingAConcurrentBatchLeavesNoFiles() throws {
        let inputs=try (0..<8).map { try image("\($0).jpg",width:20) }
        var options=OperationOptions();options.outputDirectory=root.appendingPathComponent("Exports",isDirectory:true)
        let token=CancellationToken()
        XCTAssertThrowsError(try ConversionEngine.run(.init(inputs:inputs,operation:.convert("png"),options:options),token:token) { _,label in
            if label.hasPrefix("Prepared") { token.cancel() }
        }) { error in
            guard case NashiError.cancelled=error else { return XCTFail("Expected cancellation, got \(error)") }
        }
        XCTAssertFalse(FileManager.default.fileExists(atPath:options.outputDirectory!.path))
    }
}
