import Foundation
import PDFKit
import AppKit

public enum PDFEngine {
    public static func open(_ input: URL, password: String = "") throws -> PDFDocument {
        guard let pdf=PDFDocument(url:input) else { throw NashiError.invalidInput("This PDF could not be opened.") }
        if pdf.isLocked && !pdf.unlock(withPassword:password) { throw NashiError.invalidInput("This PDF is password protected. Enter its password.") }
        guard pdf.pageCount>0 else { throw NashiError.invalidInput("The PDF contains no pages.") };return pdf
    }
    /// One pixel is one point, unless the file states a square resolution: a 300 DPI A4 scan becomes an A4 page, as in Preview.
    static func pageSize(of url: URL, page: Int, pixelWidth: Int, pixelHeight: Int) -> NSSize {
        let properties = CGImageSourceCreateWithURL(url as CFURL, nil).flatMap { CGImageSourceCopyPropertiesAtIndex($0, page, nil) } as? [CFString:Any]
        guard let dpi = properties?[kCGImagePropertyDPIWidth] as? Double, dpi.isFinite, dpi > 0, dpi == properties?[kCGImagePropertyDPIHeight] as? Double else { return NSSize(width:pixelWidth,height:pixelHeight) }
        let size = NSSize(width:Double(pixelWidth)*72/dpi,height:Double(pixelHeight)*72/dpi)
        // A stored resolution that gives a page under 3 pt or over Acrobat's 14,400 pt limit is wrong metadata, not a real scan.
        guard (3...14_400).contains(size.width), (3...14_400).contains(size.height) else { return NSSize(width:pixelWidth,height:pixelHeight) }
        return size
    }
    public static func create(inputs: [URL], options: OperationOptions, token: CancellationToken, progress: ProgressHandler = {_,_ in}) throws -> [URL] {
        try create(inputs:inputs,options:options,token:token,progress:progress,makePage:PDFPage.init(image:))
    }
    /// `makePage` lets tests stand in for PDFKit refusing a frame; a page that cannot be added fails the export instead of leaving it out.
    static func create(inputs: [URL], options: OperationOptions, token: CancellationToken, progress: ProgressHandler = {_,_ in}, makePage: (NSImage) -> PDFPage?) throws -> [URL] {
        guard let first=inputs.first else { throw NashiError.invalidInput("Choose images to create a PDF.") }
        let pdf=PDFDocument()
        for (index,input) in inputs.enumerated() { progress(Double(index)/Double(inputs.count),"Adding image \(index+1) of \(inputs.count)…");try token.check()
            for frame in 0..<ImageEngine.pageCount(input) {
                try token.check(); let cg=try ImageEngine.load(input,page:frame)
                guard let page=makePage(NSImage(cgImage:cg,size:pageSize(of:input,page:frame,pixelWidth:cg.width,pixelHeight:cg.height))) else { throw NashiError.failed("Could not add page \(frame+1) of \(input.lastPathComponent).") }
                pdf.insert(page,at:pdf.pageCount)
            }
        }
        let output=OutputFiles.unique(for:first,extension:"pdf",directory:options.outputDirectory)
        progress(OperationProgress.indeterminate,"Writing PDF…")
        try token.check()
        guard pdf.write(to:output) else { throw NashiError.failed("Could not create PDF.") };return [output]
    }
    public static func render(_ input: URL, to format:String, options:OperationOptions, token:CancellationToken, progress: ProgressHandler = {_,_ in}) throws -> [URL] {
        let pdf=try open(input,password:options.password)
        let folder=OutputFiles.unique(for:input,extension:"",suffix:" - Pages",directory:options.outputDirectory)
        try FileManager.default.createDirectory(at:folder,withIntermediateDirectories:true)
        var outputs:[URL]=[]
        do {
            for index in 0..<pdf.pageCount {
                try token.check();guard let page=pdf.page(at:index) else { throw NashiError.failed("A PDF page could not be read.") }
                let bounds=PDFOfficeCodec.visualBounds(page),dpi=Double(max(36,min(1200,options.dpi))),scale=dpi/72
                let scaledWidth=bounds.width*scale,scaledHeight=bounds.height*scale
                guard scaledWidth.isFinite,scaledHeight.isFinite,scaledWidth>0,scaledHeight>0,scaledWidth<=32000,scaledHeight<=32000 else { throw NashiError.failed("PDF page is too large to render at this DPI.") }
                let w=max(1,Int(scaledWidth.rounded())),h=max(1,Int(scaledHeight.rounded()))
                guard w<=32000,h<=32000,let ctx=CGContext(data:nil,width:w,height:h,bitsPerComponent:8,bytesPerRow:0,space:CGColorSpaceCreateDeviceRGB(),bitmapInfo:CGImageAlphaInfo.premultipliedLast.rawValue) else { throw NashiError.failed("PDF page is too large to render at this DPI.") }
                ctx.setFillColor(CGColor(gray:1,alpha:1));ctx.fill(CGRect(x:0,y:0,width:w,height:h));ctx.scaleBy(x:scale,y:scale)
                // PDFKit draws the crop box upright with its annotations. Annotations drawn into an
                // already turned context were turned again, off the image of a rotated page.
                page.draw(with:.cropBox,to:ctx)
                try token.check()
                guard let image=ctx.makeImage() else { throw NashiError.failed("A PDF page could not be rendered.") }
                let output=folder.appendingPathComponent(String(format:"Page %03d.%@",index+1,format));try ImageEngine.write(image,to:output,quality:options.quality,metadata:[kCGImagePropertyDPIWidth:dpi,kCGImagePropertyDPIHeight:dpi] as CFDictionary);outputs.append(output)
                progress(Double(index+1)/Double(pdf.pageCount),"Rendered page \(index+1) of \(pdf.pageCount)")
            }
        } catch { try? FileManager.default.removeItem(at:folder);throw error }
        return outputs
    }
    public static func pageOrder(_ ranges:String, count:Int) throws -> [Int] {
        if ranges.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty { return Array(0..<count) }
        // "1 - 3" is as common as "1-3"; Windows trims both sides of the dash too.
        let ranges=ranges.replacingOccurrences(of:#"\s*-\s*"#,with:"-",options:.regularExpression)
        var result:[Int]=[]
        for part in ranges.split(separator:",") {
            let pieces=part.trimmingCharacters(in:.whitespaces).split(separator:"-",omittingEmptySubsequences:false)
            if pieces.count==1,let n=Int(pieces[0]),n>0,n<=count { result.append(n-1) }
            else if pieces.count==2,let a=Int(pieces[0]),let b=Int(pieces[1]),a>0,b>0,a<=count,b<=count {
                result += stride(from:a,through:b,by:a<=b ? 1 : -1).map { $0-1 }
            } else { throw NashiError.invalidInput("Invalid page range: \(part). Use numbers between 1 and \(count).") }
        }
        guard !result.isEmpty else { throw NashiError.invalidInput("Select at least one page.") };return result
    }
    public static func tool(_ kind:ToolKind, inputs:[URL], options:OperationOptions, token:CancellationToken, progress: ProgressHandler = {_,_ in}) throws -> [URL] {
        guard let first=inputs.first else { throw NashiError.invalidInput("Choose PDF files.") }
        if kind == .mergePDF {
            let selections=try inputs.map { input -> [Int] in try token.check();return Array(0..<(try open(input,password:options.password)).pageCount) }
            let bytes=try pageEditedData(inputs,selections:selections,password:options.password,token:token)
            let output=OutputFiles.unique(for:first,extension:"pdf",suffix:" - Merged",directory:options.outputDirectory)
            try bytes.write(to:output,options:.atomic);return [output]
        }
        var outputs:[URL]=[]
        for input in inputs {
            let pdf=try open(input,password:options.password)
            switch kind {
            case .splitPDF:
                let order=try pageOrder(options.pageRanges,count:pdf.pageCount),chunk=max(1,options.pagesPerFile)
                let folder=OutputFiles.unique(for:input,extension:"",suffix:" - Pages",directory:options.outputDirectory)
                try FileManager.default.createDirectory(at:folder,withIntermediateDirectories:true)
                var saved=false;defer { if !saved { try? FileManager.default.removeItem(at:folder) } }
                for start in stride(from:0,to:order.count,by:chunk) {
                    try token.check()
                    let selection=Array(order[start..<min(start+chunk,order.count)])
                    let bytes=try pageEditedData([input],selections:[selection],password:options.password,token:token)
                    let output=OutputFiles.unique(for:folder.appendingPathComponent(String(format:"Pages %03d-%03d",selection[0]+1,selection[selection.count-1]+1)),extension:"pdf",directory:folder)
                    try bytes.write(to:output,options:.atomic);outputs.append(output)
                    progress(Double(min(start+chunk,order.count))/Double(order.count),"Saved \(min(start+chunk,order.count)) of \(order.count) pages")
                }
                saved=true
            case .organizePDF:
                let order=options.pdfPageOrder.isEmpty ? try pageOrder(options.pageRanges,count:pdf.pageCount):options.pdfPageOrder
                var rotations:[Int:Int]=[:]
                for (index,n) in order.enumerated() { try token.check();guard n>=0,n<pdf.pageCount,let page=pdf.page(at:n) else { throw NashiError.invalidInput("A page index is outside the PDF.") };rotations[index]=options.pdfPageRotations[index] ?? ((page.rotation%360)+(options.rotation%360))%360 }
                let bytes=try pageEditedData([input],selections:[order],rotations:rotations,password:options.password,token:token)
                let output=OutputFiles.unique(for:input,extension:"pdf",suffix:" - Organized",directory:options.outputDirectory)
                if options.pdfUniformWidth {
                    guard !requiresPreservingWrite(pdf) else { throw NashiError.unsupported("Uniform page width cannot safely preserve this PDF's form fields, attachments, links or other document features. Turn off Uniform width and try again. No copy was exported.") }
                    guard let organized=PDFDocument(data:bytes),try uniformWidth(organized,token:token).write(to:output) else { throw NashiError.failed("Could not organize PDF.") }
                } else { try bytes.write(to:output,options:.atomic) }
                outputs.append(output)
            case .removeMetadata:
                // Mutating documentAttributes alone leaves the catalog's old XMP
                // packet in the saved PDF. A fresh document copies page content
                // without that catalog, then restores navigation and annotations.
                let cleaned=try withoutSourceMetadata(pdf,clearAnnotationMetadata:options.metadataRemoveAll || options.metadata.isEmpty,token:token)
                // Page numbering such as i, ii or A-1 lives in the catalog and is not copied with the pages.
                let labels=try PDFPageLabels.numberTree(of:pdf)
                cleaned.documentAttributes=options.metadataRemoveAll ? [:]:Dictionary(uniqueKeysWithValues:options.metadata.map{(AnyHashable($0.key),$0.value as Any)})
                let output=OutputFiles.unique(for:input,extension:"pdf",suffix:" - Clean",directory:options.outputDirectory)
                if let labels { try PDFPageLabels.preserving(labels,from:pdf,in:cleaned).write(to:output,options:.atomic) }
                else { guard cleaned.write(to:output) else { throw NashiError.failed("Could not save PDF.") } }
                outputs.append(output)
            case .compress:
                let output=OutputFiles.unique(for:input,extension:"pdf",suffix:" - Compressed",directory:options.outputDirectory)
                // A symlink's own size is a few bytes; a percentage applies to the PDF it points to.
                let original=Int64((try input.resolvingSymlinksInPath().resourceValues(forKeys:[.fileSizeKey])).fileSize ?? 0)
                if let bytes=options.targetBytes,bytes<=0 { throw NashiError.invalidInput("Target file size must be positive.") }
                if let percent=options.percentage,(!percent.isFinite || percent<=0 || percent>=100) { throw NashiError.invalidInput("Percentage reduction must be between 0 and 100.") }
                let target=options.targetBytes ?? options.percentage.map{Int64(Double(original)*(1-$0/100))}
                // PDFKit's complete write keeps a password-protected PDF encrypted;
                // the rasterized copy below would be written without a password.
                if !(pdf.string ?? "").trimmingCharacters(in:.whitespacesAndNewlines).isEmpty || pdf.isEncrypted || requiresPreservingWrite(pdf) {
                    try token.check()
                    var settings:[PDFDocumentWriteOption:Any]=[:]
                    if #available(macOS 13.4,*) { settings=[.saveImagesAsJPEGOption:true,.optimizeImagesForScreenOption:true] }
                    guard pdf.write(to:output,withOptions:settings) else { throw NashiError.failed("Could not compress PDF.") }
                    // The original may already meet the target even when PDFKit's rewrite is larger.
                    try OutputFiles.retainSmallerOriginal(input,output:output,target:target)
                    let bytes=Int64(try output.resourceValues(forKeys:[.fileSizeKey]).fileSize ?? 0)
                    if let target,bytes>target {
                        try? FileManager.default.removeItem(at:output)
                        throw NashiError.failed("That PDF size cannot be reached while keeping selectable text, links, and annotations. Choose a larger target.")
                    }
                    outputs.append(output);continue
                }
                var dpi=144.0,quality=options.quality
                var complete=false,wrote=false
                defer { if wrote && !complete { try? FileManager.default.removeItem(at:output) } }
                for attempt in 0..<14 {
                    try token.check();let compressed=PDFDocument()
                    // Keep the title, author, subject and keywords, as the PDFKit rewrite above does.
                    compressed.documentAttributes=pdf.documentAttributes
                    for n in 0..<pdf.pageCount {
                        try token.check();progress(Double(n)/Double(pdf.pageCount),"Compressing PDF · attempt \(attempt+1) · page \(n+1) of \(pdf.pageCount)")
                        guard let page=pdf.page(at:n) else { continue };let bounds=page.bounds(for:.cropBox)
                        // The thumbnail is drawn upright, so size it and the new page by the displayed
                        // (rotated) size, and give the image that size in points rather than pixels.
                        let shown=abs(page.rotation)%180==90 ? CGSize(width:bounds.height,height:bounds.width):bounds.size
                        let thumb=page.thumbnail(of:NSSize(width:shown.width*dpi/72,height:shown.height*dpi/72),for:.cropBox)
                        guard let cg=thumb.cgImage(forProposedRect:nil,context:nil,hints:nil) else { continue }
                        let bitmap=NSBitmapImageRep(cgImage:cg)
                        guard let data=bitmap.representation(using:.jpeg,properties:[.compressionFactor:quality]),let img=NSImage(data:data) else { continue }
                        img.size=shown
                        guard let result=PDFPage(image:img) else { continue }
                        result.setBounds(CGRect(origin:.zero,size:shown),for:.mediaBox);compressed.insert(result,at:compressed.pageCount)
                    }
                    wrote=true;guard compressed.write(to:output) else { throw NashiError.failed("Could not compress PDF.") }
                    let bytes=(try FileManager.default.attributesOfItem(atPath:output.path)[.size] as? NSNumber)?.int64Value ?? 0
                    if target == nil || bytes<=target! { complete=true;break };dpi=max(36,dpi*0.8);quality=max(0.05,quality*0.75)
                }
                // The original may already meet a target that no rasterized pass reached.
                if !complete,let target,original>0,original<=target { try FileManager.default.removeItem(at:output);try FileManager.default.copyItem(at:input.resolvingSymlinksInPath(),to:output);complete=true }
                guard complete else { try? FileManager.default.removeItem(at:output);throw NashiError.failed("The requested PDF size could not be reached.") }
                try OutputFiles.retainSmallerOriginal(input,output:output,target:target);outputs.append(output)
            default: throw NashiError.unsupported("Unsupported PDF tool.")
            }
        }
        return outputs
    }

    private static func pageEditedData(_ inputs:[URL],selections:[[Int]],rotations:[Int:Int]=[:],password:String,token:CancellationToken)throws->Data {
        let documents=try inputs.map { try open($0,password:password) }
        guard documents.contains(where:{$0.isEncrypted}) else {
            return try PDFPreservingCodec.transform(inputs,selections:selections,rotations:rotations,token:token)
        }
        // PDFKit can unlock a PDF for ordinary page copying. Its complete write
        // still emits encrypted bytes, which the object-graph parser cannot read.
        // Keep that established path for simple PDFs, and refuse rich encrypted
        // documents instead of exporting orphan form widgets or losing attachments.
        guard !documents.contains(where:requiresPreservingWrite) else {
            throw NashiError.unsupported("This password-protected PDF contains document features that this page operation cannot safely preserve. Use an unencrypted copy for form fields, attachments or links. No copy was exported.")
        }
        let result=PDFDocument()
        for (source,selection) in zip(documents,selections) {
            for index in selection {
                try token.check()
                guard index>=0,index<source.pageCount,let page=source.page(at:index)?.copy() as? PDFPage else { throw NashiError.invalidInput("A selected PDF page is outside the document.") }
                if let rotation=rotations[result.pageCount] {
                    guard rotation%90==0 else { throw NashiError.invalidInput("PDF rotations must be whole quarter turns.") }
                    page.rotation=rotation%360
                }
                result.insert(page,at:result.pageCount)
            }
        }
        // Keep the title and author, as the object-graph path keeps the first document's Info.
        result.documentAttributes=documents.first?.documentAttributes
        guard let bytes=result.dataRepresentation() else { throw NashiError.failed("Could not save the unlocked PDF pages.") }
        return bytes
    }

    private static func requiresPreservingWrite(_ document:PDFDocument)->Bool {
        if document.outlineRoot != nil || (0..<document.pageCount).contains(where:{ !(document.page(at:$0)?.annotations.isEmpty ?? true) }) { return true }
        guard let catalog=document.documentRef?.catalog else { return false }
        for key in ["AcroForm","Names","AF","Collection","OCProperties","StructTreeRoot","MarkInfo","Dests","PageLabels","OpenAction","AA","Perms","Metadata"] {
            var object:CGPDFObjectRef?
            if CGPDFDictionaryGetObject(catalog,key,&object) { return true }
        }
        return (0..<document.pageCount).contains { index in
            guard let dictionary=document.page(at:index)?.pageRef?.dictionary else { return false }
            var object:CGPDFObjectRef?
            return CGPDFDictionaryGetObject(dictionary,"AF",&object)
        }
    }

    private static func hasReachableSignature(_ catalog:CGPDFDictionaryRef?,token:CancellationToken) throws -> Bool {
        guard let catalog else { return false }
        final class Collector {
            var dictionaries:[CGPDFDictionaryRef]=[]
            var arrays:[CGPDFArrayRef]=[]
            func collect(_ object:CGPDFObjectRef) {
                switch CGPDFObjectGetType(object) {
                case .dictionary:
                    var dictionary:CGPDFDictionaryRef?
                    if CGPDFObjectGetValue(object,.dictionary,&dictionary),let dictionary { dictionaries.append(dictionary) }
                case .array:
                    var array:CGPDFArrayRef?
                    if CGPDFObjectGetValue(object,.array,&array),let array { arrays.append(array) }
                case .stream:
                    var stream:CGPDFStreamRef?
                    if CGPDFObjectGetValue(object,.stream,&stream),let stream,let dictionary=CGPDFStreamGetDictionary(stream) { dictionaries.append(dictionary) }
                default: break
                }
            }
        }
        var seenDictionaries=Set<UInt>(),seenArrays=Set<UInt>()
        let collector=Collector()
        collector.dictionaries.append(catalog)
        while !collector.dictionaries.isEmpty || !collector.arrays.isEmpty {
            try token.check()
            if let dictionary=collector.dictionaries.popLast() {
                guard seenDictionaries.insert(unsafeBitCast(dictionary,to:UInt.self)).inserted else { continue }
                var byteRange:CGPDFObjectRef?
                if CGPDFDictionaryGetObject(dictionary,"ByteRange",&byteRange) { return true }
                var type:UnsafePointer<CChar>?
                if CGPDFDictionaryGetName(dictionary,"Type",&type),let type,String(cString:type)=="Sig" { return true }
                CGPDFDictionaryApplyFunction(dictionary,{ _,object,pointer in
                    guard let pointer else { return }
                    Unmanaged<Collector>.fromOpaque(pointer).takeUnretainedValue().collect(object)
                },Unmanaged.passUnretained(collector).toOpaque())
            } else if let array=collector.arrays.popLast() {
                guard seenArrays.insert(unsafeBitCast(array,to:UInt.self)).inserted else { continue }
                for index in 0..<CGPDFArrayGetCount(array) {
                    var child:CGPDFObjectRef?
                    if CGPDFArrayGetObject(array,index,&child),let child { collector.collect(child) }
                }
            }
        }
        return false
    }

    private static func withoutSourceMetadata(_ source:PDFDocument,clearAnnotationMetadata:Bool,token:CancellationToken) throws -> PDFDocument {
        // Copying pages does not carry the catalog's AcroForm field registry.
        // Retaining orphan widget appearances would silently break editability.
        let catalog=source.documentRef?.catalog
        func hasKey(_ dictionary:CGPDFDictionaryRef?,_ key:String)->Bool {
            guard let dictionary else { return false }
            var object:CGPDFObjectRef?
            return CGPDFDictionaryGetObject(dictionary,key,&object)
        }
        var names:CGPDFDictionaryRef?
        if let catalog { _=CGPDFDictionaryGetDictionary(catalog,"Names",&names) }
        let pages=(0..<source.pageCount).compactMap{source.page(at:$0)}
        let feature:String?
        if try hasKey(catalog,"Perms") || hasReachableSignature(catalog,token:token) { feature="digital signatures" }
        else if hasKey(catalog,"AcroForm") || pages.contains(where:{$0.annotations.contains(where:{$0.type=="Widget"})}) { feature="form fields" }
        // A paperclip (FileAttachment) annotation's file is dropped by the page copy too.
        else if hasKey(names,"EmbeddedFiles") || hasKey(catalog,"AF") || hasKey(catalog,"Collection") || pages.contains(where:{hasKey($0.pageRef?.dictionary,"AF") || $0.annotations.contains(where:{$0.type=="FileAttachment"})}) { feature="embedded files" }
        else if hasKey(catalog,"OCProperties") { feature="optional content layers" }
        else if hasKey(catalog,"StructTreeRoot") { feature="accessibility tags" }
        else { feature=nil }
        if let feature { throw NashiError.unsupported("This PDF contains \(feature). Metadata cleanup cannot safely preserve those features. No copy was exported.") }
        let result=PDFDocument()
        for index in 0..<source.pageCount {
            try token.check()
            guard let page=source.page(at:index)?.copy() as? PDFPage else { throw NashiError.failed("A PDF page could not be copied.") }
            for annotation in page.annotations {
                if clearAnnotationMetadata {
                    // Widget /T is its field name, not an annotation author. Setting userName to nil
                    // leaves /T on Caret, Squiggly, Polygon, PolyLine and Sound annotations.
                    if annotation.type != "Widget" { annotation.removeValue(forAnnotationKey:.textLabel) }
                    annotation.modificationDate=nil
                    annotation.removeValue(forAnnotationKey:PDFAnnotationKey(rawValue:"/CreationDate"))
                }
            }
            result.insert(page,at:result.pageCount)
        }
        func destination(_ original:PDFDestination)->PDFDestination? {
            guard let page=original.page else { return nil }
            let index=source.index(for:page)
            guard index<result.pageCount,let copy=result.page(at:index) else { return nil }
            let mapped=PDFDestination(page:copy,at:original.point);mapped.zoom=original.zoom;return mapped
        }
        for index in 0..<result.pageCount {
            // A copied page loses the page of each link target, so read the target from the source page.
            let originals=source.page(at:index)?.annotations ?? [],copies=result.page(at:index)?.annotations ?? []
            guard originals.count==copies.count else { continue }
            for (original,annotation) in zip(originals,copies) {
                if let action=original.action as? PDFActionGoTo,let mapped=destination(action.destination) { annotation.action=PDFActionGoTo(destination:mapped) }
                else if let target=original.destination,let mapped=destination(target) { annotation.action=PDFActionGoTo(destination:mapped) }
            }
        }
        var visited=Set<ObjectIdentifier>()
        func outline(_ original:PDFOutline,depth:Int) throws -> PDFOutline {
            try token.check()
            guard depth<512,visited.insert(ObjectIdentifier(original)).inserted else { throw NashiError.invalidInput("The PDF has an invalid bookmark tree.") }
            let copy=PDFOutline();copy.label=original.label
            if let originalDestination=original.destination,let mapped=destination(originalDestination) { copy.destination=mapped }
            else { copy.action=original.action?.copy() as? PDFAction }
            for index in 0..<original.numberOfChildren {
                if let child=original.child(at:index) { copy.insertChild(try outline(child,depth:depth+1),at:copy.numberOfChildren) }
            }
            copy.isOpen=original.isOpen;return copy
        }
        if let root=source.outlineRoot { result.outlineRoot=try outline(root,depth:0) }
        return result
    }
    public static func uniformWidth(_ document:PDFDocument,token:CancellationToken = .init()) throws -> PDFDocument {
        let pages=(0..<document.pageCount).compactMap{document.page(at:$0)}
        func displayedSize(_ page:PDFPage)->CGSize { let b=page.bounds(for:.cropBox);return abs(page.rotation)%180==90 ? CGSize(width:b.height,height:b.width):b.size }
        guard let narrowest=pages.map({displayedSize($0).width}).min(),narrowest>0 else { throw NashiError.invalidInput("The PDF has no valid page sizes.") }
        let data=NSMutableData();guard let consumer=CGDataConsumer(data:data),let context=CGContext(consumer:consumer,mediaBox:nil,nil) else { throw NashiError.failed("Could not scale PDF pages.") }
        for page in pages {
            try token.check();guard let ref=page.pageRef else { continue };let size=displayedSize(page),scale=narrowest/size.width
            var box=CGRect(x:0,y:0,width:narrowest,height:size.height*scale)
            let boxData=Data(bytes:&box,count:MemoryLayout<CGRect>.size)
            context.beginPDFPage([kCGPDFContextMediaBox:boxData] as CFDictionary)
            let rotation=Int32(page.rotation)-Int32(ref.rotationAngle)
            let transform=ref.getDrawingTransform(.cropBox,rect:box,rotate:rotation,preserveAspectRatio:true)
            context.concatenate(transform);context.drawPDFPage(ref)
            for annotation in page.annotations { annotation.draw(with:.mediaBox,in:context) }
            context.endPDFPage()
        }
        context.closePDF();guard let output=PDFDocument(data:data as Data) else { throw NashiError.failed("Could not build scaled PDF.") };output.documentAttributes=document.documentAttributes;return output
    }
}
