import Foundation
import AppKit
import PDFKit
import Vision

/// Converts the fixed PDF page model into local office intermediates. Text
/// documents and sheets contain editable extracted/OCR text; slides preserve
/// the page appearance as full-resolution page images.
enum PDFOfficeCodec {
    struct TextCell { var text: String; var rect: CGRect }

    static func visualBounds(_ page: PDFPage) -> CGRect {
        let box = page.bounds(for: .cropBox)
        let rotated = abs(page.rotation) % 180 == 90
        return CGRect(origin: .zero, size: rotated ? CGSize(width: box.height, height: box.width) : box.size)
    }

    /// The page as displayed and the map into it from unrotated page space,
    /// where PDFKit reports glyph, selection and image geometry. A page with
    /// /Rotate maps through its crop box onto `visualBounds`; an unrotated
    /// page keeps crop-box coordinates.
    static func displayed(_ page: PDFPage) -> (bounds: CGRect, transform: CGAffineTransform) {
        page.rotation % 360 == 0 ? (page.bounds(for: .cropBox), .identity) : (visualBounds(page), page.transform(for: .cropBox))
    }

    static func rasterPNG(_ page: PDFPage, rect crop: CGRect? = nil, dpi: Int = 144, token: CancellationToken) throws -> Data {
        try token.check()
        let bounds = crop ?? visualBounds(page)
        let scale = CGFloat(max(36, min(600, dpi))) / 72
        // Check the size before Int conversion: a huge or non-finite page box traps there.
        let w = ceil(bounds.width * scale), h = ceil(bounds.height * scale)
        let width = w.isFinite && w <= 32000 ? max(1, Int(w)) : .max, height = h.isFinite && h <= 32000 ? max(1, Int(h)) : .max
        guard width <= 32000, height <= 32000, let cgPage = page.pageRef,
              let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else {
            throw NashiError.failed("The PDF page is too large to render at this resolution.")
        }
        context.setFillColor(CGColor(gray: 1, alpha: 1)); context.fill(CGRect(x: 0, y: 0, width: width, height: height))
        context.scaleBy(x: scale, y: scale)
        if crop != nil { context.translateBy(x: -bounds.minX, y: -bounds.minY); context.drawPDFPage(cgPage) }
        // A whole page keeps its annotations, such as stamps and filled form fields, as viewers show it.
        else { page.draw(with: .cropBox, to: context) }
        try token.check()
        guard let image = context.makeImage(), let data = NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:]) else { throw NashiError.failed("The PDF page image could not be written.") }
        return data
    }

    /// Stamps (approval marks, pasted signatures) and ink (handwriting) are
    /// pictures a viewer shows that live in annotations rather than page content.
    static func picturedAnnotations(_ page: PDFPage) -> [PDFAnnotation] {
        // Hidden (2) and NoView (32) annotations are not shown on the page.
        page.annotations.filter { ["Stamp", "Ink"].contains($0.type) && ((($0.value(forAnnotationKey: .flags) as? NSNumber)?.intValue ?? 0) & 34) == 0 }
    }

    static func prepare(_ input: URL, to format: String, at work: URL, options: OperationOptions, token: CancellationToken) throws -> URL {
        guard let pdf = PDFDocument(url: input) else { throw NashiError.invalidInput("This PDF could not be opened.") }
        if pdf.isLocked && !pdf.unlock(withPassword: options.password) { throw NashiError.invalidInput("The PDF password is incorrect or missing.") }
        guard pdf.pageCount > 0 else { throw NashiError.invalidInput("This PDF contains no pages.") }
        if format == "pptx" { return try presentation(pdf, at: work, token: token) }
        if format == "xlsx" { return try spreadsheet(pdf, at: work, token: token) }
        if ["docx", "pages"].contains(format) && options.pdfOfficeLayout == "preservePages" {
            return try PDFDocumentReconstruction.preservePages(pdf, at: work.appendingPathComponent("PDF pages.fodt"), options: options, token: token)
        }
        if format == "txt" || format == "md" {
            var pages: [String] = []
            for index in 0..<pdf.pageCount {
                try token.check()
                guard let page = pdf.page(at: index) else { continue }
                let value = try text(page, token: token)
                pages.append(format == "md" ? markdown(value) : value)
            }
            let output = work.appendingPathComponent("Extracted text").appendingPathExtension(format)
            guard pages.contains(where: { $0.rangeOfCharacter(from: CharacterSet.whitespacesAndNewlines.inverted) != nil }) else {
                throw NashiError.failed("No text could be extracted or recognized in this PDF.")
            }
            let content = pages.joined(separator: format == "md" ? "\n\n---\n\n" : "\n\n\u{0c}\n\n")
            try content.write(to: output, atomically: true, encoding: .utf8)
            return output
        }
        return try PDFDocumentReconstruction.document(pdf, at: work.appendingPathComponent("PDF document.fodt"), options: options, token: token)
    }

    static func text(_ page: PDFPage, token: CancellationToken) throws -> String {
        if let text = page.string, !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { return withAnnotationText(text, page: page) }
        // Vision returns words on one printed line as separate boxes whose midY
        // differs slightly; group them into lines and read each left to right.
        // A line is anchored on its shortest cell, so a tall cell cannot chain
        // the printed line above or below into it.
        var lines: [[TextCell]] = []
        for cell in try recognizedCells(page, token: token).sorted(by: { $0.rect.midY > $1.rect.midY }) {
            if let anchor = lines.last?.min(by: { $0.rect.height < $1.rect.height })?.rect, (anchor.minY...anchor.maxY).contains(cell.rect.midY) || (cell.rect.minY...cell.rect.maxY).contains(anchor.midY) { lines[lines.count - 1].append(cell) }
            else { lines.append([cell]) }
        }
        return lines.map { $0.sorted { $0.rect.minX < $1.rect.minX }.map(\.text).joined(separator: " ") }.joined(separator: "\n")
    }

    /// Text a viewer shows from annotations rather than the page content: filled
    /// form fields, check boxes and FreeText notes. PDFKit's page text leaves it
    /// out, while OCR of a page picture (used when there is no text layer) keeps it.
    /// `transform` maps annotation bounds from unrotated page space into the
    /// frame the caller reads rows in.
    static func annotationCells(_ page: PDFPage, transform: CGAffineTransform = .identity) -> [TextCell] {
        let fields = widgetFields(page)
        return page.annotations.compactMap { annotation in
            // Hidden (2) and NoView (32) annotations are not shown on the page.
            guard ((annotation.value(forAnnotationKey: .flags) as? NSNumber)?.intValue ?? 0) & 34 == 0 else { return nil }
            let text: String, topAligned: Bool
            switch annotation.type {
            case "Widget":
                // A widget whose field cannot be resolved may be a password field.
                let matches = fields.filter { abs($0.rect.minX - annotation.bounds.minX) < 0.5 && abs($0.rect.minY - annotation.bounds.minY) < 0.5 && abs($0.rect.maxX - annotation.bounds.maxX) < 0.5 && abs($0.rect.maxY - annotation.bounds.maxY) < 0.5 }
                guard let field = matches.first?.field, matches.allSatisfy({ $0.field == field }) else { return nil }
                switch field.type {
                // A password field (8192) shows its value masked.
                case "Tx" where field.flags & 8192 == 0: text = annotation.widgetStringValue ?? ""; topAligned = field.flags & 4096 != 0
                case "Ch": text = annotation.widgetStringValue ?? ""; topAligned = false
                case "Btn" where annotation.widgetControlType == .checkBoxControl: text = annotation.buttonWidgetState == .onState ? "☒" : "☐"; topAligned = false
                case "Btn" where annotation.widgetControlType == .radioButtonControl: text = annotation.buttonWidgetState == .onState ? "◉" : "○"; topAligned = false
                default: return nil
                }
            case "FreeText": text = annotation.contents ?? ""; topAligned = true
            default: return nil
            }
            let bounds = annotation.bounds.applying(transform).standardized
            guard !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty, bounds.width > 0, bounds.height > 0, !bounds.isInfinite, !bounds.isNull else { return nil }
            let size = annotation.font.map { $0.pointSize > 0 ? $0.pointSize : 12 } ?? 12
            let height = min(bounds.height, size * 1.25)
            return TextCell(text: text, rect: CGRect(x: bounds.minX, y: topAligned ? bounds.maxY - height : bounds.midY - height / 2, width: bounds.width, height: height))
        }
    }

    private struct WidgetField: Equatable { var type: String; var flags: Int }

    /// Every widget in the page's /Annots with its field's effective /FT and
    /// /Ff. Both are inherited through /Parent, the nearest value winning;
    /// PDFKit resolves only one level, so a password flag on a grandparent
    /// reads as a plain text field there. A malformed, cyclic or over-deep
    /// /Parent chain resolves to nil.
    private static func widgetFields(_ page: PDFPage) -> [(rect: CGRect, field: WidgetField?)] {
        guard let page = page.pageRef?.dictionary else { return [] }
        var annots: CGPDFArrayRef?
        guard CGPDFDictionaryGetArray(page, "Annots", &annots), let annots else { return [] }
        var result: [(rect: CGRect, field: WidgetField?)] = []
        for index in 0..<CGPDFArrayGetCount(annots) {
            var annotation: CGPDFDictionaryRef?
            var subtype: UnsafePointer<CChar>?
            guard CGPDFArrayGetDictionary(annots, index, &annotation), let annotation,
                  CGPDFDictionaryGetName(annotation, "Subtype", &subtype), let subtype, String(cString: subtype) == "Widget" else { continue }
            var array: CGPDFArrayRef?, corners = [CGPDFReal](repeating: 0, count: 4)
            guard CGPDFDictionaryGetArray(annotation, "Rect", &array), let array, CGPDFArrayGetCount(array) == 4,
                  (0..<4).allSatisfy({ CGPDFArrayGetNumber(array, $0, &corners[$0]) }) else { continue }
            let rect = CGRect(x: corners[0], y: corners[1], width: corners[2] - corners[0], height: corners[3] - corners[1]).standardized
            result.append((rect, field(annotation)))
        }
        return result
    }

    private static func field(_ widget: CGPDFDictionaryRef) -> WidgetField? {
        var type: String?, flags: Int?
        var node: CGPDFDictionaryRef? = widget, visited = Set<CGPDFDictionaryRef>()
        for _ in 0..<32 {
            guard let current = node else { break }
            guard visited.insert(current).inserted else { return nil }
            var object: CGPDFObjectRef?
            if type == nil, CGPDFDictionaryGetObject(current, "FT", &object) {
                var name: UnsafePointer<CChar>?
                guard CGPDFDictionaryGetName(current, "FT", &name), let name else { return nil }
                type = String(cString: name)
            }
            if flags == nil, CGPDFDictionaryGetObject(current, "Ff", &object) {
                var value: CGPDFInteger = 0
                guard CGPDFDictionaryGetInteger(current, "Ff", &value) else { return nil }
                flags = value
            }
            guard CGPDFDictionaryGetObject(current, "Parent", &object) else { node = nil; break }
            var parent: CGPDFDictionaryRef?
            guard CGPDFDictionaryGetDictionary(current, "Parent", &parent), let parent else { return nil }
            node = parent
        }
        guard node == nil, let type else { return nil }
        return WidgetField(type: type, flags: flags ?? 0)
    }

    /// Puts annotation text beside the page-text line it sits on, or on its own
    /// line in top-to-bottom order.
    private static func withAnnotationText(_ text: String, page: PDFPage) -> String {
        let cells = annotationCells(page)
        guard !cells.isEmpty else { return text }
        let ns = text as NSString
        var lines: [(text: String, rect: CGRect?, before: [TextCell], after: [TextCell])] = []
        ns.enumerateSubstrings(in: NSRange(location: 0, length: ns.length), options: [.byLines, .substringNotRequired]) { _, range, _, _ in
            let rect = range.length > 0 ? page.selection(for: range)?.bounds(for: page) : nil
            lines.append((ns.substring(with: range), rect.flatMap { $0.isNull || $0.isInfinite || $0.height <= 0 ? nil : $0 }, [], []))
        }
        for cell in cells.sorted(by: { abs($0.rect.midY - $1.rect.midY) > 3 ? $0.rect.midY > $1.rect.midY : $0.rect.minX < $1.rect.minX }) {
            let beside = lines.indices.filter { index in
                guard let rect = lines[index].rect else { return false }
                return abs(rect.midY - cell.rect.midY) < max(3, min(rect.height, cell.rect.height) * 0.45)
            }.min { abs(lines[$0].rect!.midY - cell.rect.midY) < abs(lines[$1].rect!.midY - cell.rect.midY) }
            if let index = beside {
                if cell.rect.maxX <= lines[index].rect!.minX + 2 { lines[index].before.append(cell) } else { lines[index].after.append(cell) }
            } else {
                let below = lines.firstIndex { $0.rect.map { $0.midY < cell.rect.midY } ?? false } ?? lines.endIndex
                lines.insert(("", cell.rect, [], [cell]), at: below)
            }
        }
        return lines.map { line in
            (line.before.sorted { $0.rect.minX < $1.rect.minX }.map(\.text) + [line.text] + line.after.sorted { $0.rect.minX < $1.rect.minX }.map(\.text))
                .filter { !$0.isEmpty }.joined(separator: " ")
        }.joined(separator: "\n")
    }

    /// PDF text is literal. Without escapes Markdown reads "*", "_", "[", "<",
    /// "&" or a leading "#", "-" or "1." in it as formatting and hides them.
    static func markdown(_ text: String) -> String {
        text.replacingOccurrences(of: #"[\\`*_\[\]<>&~|]"#, with: #"\\$0"#, options: .regularExpression)
            .replacingOccurrences(of: #"(?m)^([ \t]*)([#+=-])"#, with: #"$1\\$2"#, options: .regularExpression)
            .replacingOccurrences(of: #"(?m)^([ \t]*\d+)([.)])"#, with: #"$1\\$2"#, options: .regularExpression)
    }

    static func recognizedCells(_ page: PDFPage, token: CancellationToken) throws -> [TextCell] {
        try token.check()
        // The thumbnail is drawn upright (with /Rotate applied). Size it and
        // scale Vision's boxes by the displayed page, so a rotated page is
        // neither shrunk to fit an unrotated canvas nor read in the wrong frame.
        let bounds = displayed(page).bounds
        let size = NSSize(width: max(1, bounds.width * 2), height: max(1, bounds.height * 2))
        let image = page.thumbnail(of: size, for: .cropBox)
        var rect = CGRect(origin: .zero, size: size)
        guard let cgImage = image.cgImage(forProposedRect: &rect, context: nil, hints: nil) else { return [] }
        let request = VNRecognizeTextRequest()
        request.recognitionLevel = .accurate
        request.usesLanguageCorrection = true
        request.automaticallyDetectsLanguage = true
        try VNImageRequestHandler(cgImage: cgImage).perform([request])
        try token.check()
        return (request.results ?? []).compactMap { observation in
            guard let candidate = observation.topCandidates(1).first else { return nil }
            let r = observation.boundingBox
            return TextCell(text: candidate.string, rect: CGRect(x: bounds.minX + r.minX * bounds.width, y: bounds.minY + r.minY * bounds.height, width: r.width * bounds.width, height: r.height * bounds.height))
        }
    }

    private static func presentation(_ pdf: PDFDocument, at work: URL, token: CancellationToken) throws -> URL {
        guard let first = pdf.page(at: 0) else { throw NashiError.invalidInput("This PDF contains no pages.") }
        let canvas = visualBounds(first)
        guard canvas.width.isFinite, canvas.height.isFinite, canvas.width > 0, canvas.height > 0 else {
            throw NashiError.invalidInput("The PDF has an invalid page size.")
        }
        let width = canvas.width / 72 * 2.54, height = canvas.height / 72 * 2.54
        let orientation = width > height ? "landscape" : "portrait"
        let layout = "<style:page-layout style:name=\"PDFCanvas\"><style:page-layout-properties fo:page-width=\"\(width)cm\" fo:page-height=\"\(height)cm\" fo:margin=\"0cm\" style:print-orientation=\"\(orientation)\"/></style:page-layout>"
        let master = "<style:master-page style:name=\"PDFMaster\" style:page-layout-name=\"PDFCanvas\"/>"
        var slides = ""
        for index in 0..<pdf.pageCount {
            try token.check()
            guard let page = pdf.page(at: index) else { continue }
            let bounds = visualBounds(page)
            guard bounds.width.isFinite, bounds.height.isFinite, bounds.width > 0, bounds.height > 0 else {
                throw NashiError.invalidInput("PDF page \(index + 1) has an invalid size.")
            }
            let size = NSSize(width: max(1, bounds.width * 2), height: max(1, bounds.height * 2))
            let image = page.thumbnail(of: size, for: .cropBox)
            var rect = CGRect(origin: .zero, size: size)
            guard let cg = image.cgImage(forProposedRect: &rect, context: nil, hints: nil), let png = NSBitmapImageRep(cgImage: cg).representation(using: .png, properties: [:]) else {
                throw NashiError.failed("PDF page \(index + 1) could not be rendered.")
            }
            // A presentation has one shared canvas. Match the first displayed
            // PDF page, then fit and center later pages without distorting them.
            let scale = min(canvas.width / bounds.width, canvas.height / bounds.height)
            let w = bounds.width * scale / 72 * 2.54, h = bounds.height * scale / 72 * 2.54
            let x = (width - w) / 2, y = (height - h) / 2
            slides += "<draw:page draw:name=\"Page \(index + 1)\" draw:master-page-name=\"PDFMaster\"><draw:frame draw:name=\"PDF Page \(index + 1)\" svg:x=\"\(x)cm\" svg:y=\"\(y)cm\" svg:width=\"\(w)cm\" svg:height=\"\(h)cm\"><draw:image><office:binary-data>\(png.base64EncodedString())</office:binary-data></draw:image></draw:frame></draw:page>"
        }
        let source = """
        <?xml version="1.0" encoding="UTF-8"?><office:document xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0" xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0" xmlns:svg="urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0" xmlns:fo="urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0" office:version="1.3" office:mimetype="application/vnd.oasis.opendocument.presentation"><office:styles/><office:automatic-styles>\(layout)</office:automatic-styles><office:master-styles>\(master)</office:master-styles><office:body><office:presentation>\(slides)</office:presentation></office:body></office:document>
        """
        let output = work.appendingPathComponent("PDF slides.fodp")
        try source.write(to: output, atomically: true, encoding: .utf8)
        return output
    }

    private static func spreadsheet(_ pdf: PDFDocument, at work: URL, token: CancellationToken) throws -> URL {
        var sheets = ""
        for index in 0..<pdf.pageCount {
            try token.check()
            guard let page = pdf.page(at: index) else { continue }
            let cells = try positionedCells(page, token: token)
            var rows: [[TextCell]] = []
            for cell in cells.sorted(by: { abs($0.rect.midY - $1.rect.midY) > 3 ? $0.rect.midY > $1.rect.midY : $0.rect.minX < $1.rect.minX }) {
                if let row = rows.indices.last, let y = rows[row].first?.rect.midY, abs(y - cell.rect.midY) < max(4, cell.rect.height * 0.5) { rows[row].append(cell) }
                else { rows.append([cell]) }
            }
            var anchors: [CGFloat] = []
            for cell in cells.sorted(by: { $0.rect.minX < $1.rect.minX }) {
                if !anchors.contains(where: { abs($0 - cell.rect.minX) < 15 }) { anchors.append(cell.rect.minX) }
            }
            anchors.sort()
            var table = ""
            for row in rows {
                var values = [String](repeating: "", count: max(1, anchors.count))
                for cell in row {
                    let column = anchors.indices.min(by: { abs(anchors[$0] - cell.rect.minX) < abs(anchors[$1] - cell.rect.minX) }) ?? 0
                    values[column] += (values[column].isEmpty ? "" : " ") + cell.text
                }
                table += "<table:table-row>" + values.map { value in
                    // Only 15 significant digits survive a spreadsheet's binary64
                    // value; longer digit runs (IDs, account numbers) stay text.
                    if value.range(of: #"^-?(?:0|[1-9]\d*)(?:\.\d+)?$"#, options: .regularExpression) != nil, value.filter(\.isWholeNumber).count <= 15, Double(value) != nil {
                        return "<table:table-cell office:value-type=\"float\" office:value=\"\(value)\"><text:p>\(value)</text:p></table:table-cell>"
                    }
                    return "<table:table-cell office:value-type=\"string\"><text:p>\(DocumentText.escapeXML(value))</text:p></table:table-cell>"
                }.joined() + "</table:table-row>"
            }
            sheets += "<table:table table:name=\"Page \(index + 1)\">\(table)</table:table>"
        }
        let document = """
        <?xml version="1.0" encoding="UTF-8"?><office:document xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" office:version="1.3" office:mimetype="application/vnd.oasis.opendocument.spreadsheet"><office:body><office:spreadsheet>\(sheets)</office:spreadsheet></office:body></office:document>
        """
        let output = work.appendingPathComponent("PDF tables.fods")
        try document.write(to: output, atomically: true, encoding: .utf8)
        return output
    }

    private static func positionedCells(_ page: PDFPage, token: CancellationToken) throws -> [TextCell] {
        guard let string = page.string, !string.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return try recognizedCells(page, token: token) }
        let ns = string as NSString
        // Selections are in unrotated page space; rows and columns are read
        // from the page as displayed, so map them through the page rotation.
        let displayed = page.transform(for: .mediaBox)
        var characters: [TextCell] = []
        var index = 0
        while index < ns.length {
            if index % 256 == 0 { try token.check() }
            let range = ns.rangeOfComposedCharacterSequence(at: index)
            let value = ns.substring(with: range)
            index = NSMaxRange(range)
            if value == "\n" || value == "\r" { continue }
            guard let selection = page.selection(for: range) else { continue }
            let bounds = selection.bounds(for: page).applying(displayed).standardized
            guard bounds.width > 0, bounds.height > 0, !bounds.isInfinite, !bounds.isNull else { continue }
            characters.append(.init(text: value, rect: bounds))
        }
        var lines: [[TextCell]] = []
        for character in characters.sorted(by: { abs($0.rect.midY - $1.rect.midY) > 3 ? $0.rect.midY > $1.rect.midY : $0.rect.minX < $1.rect.minX }) {
            if let index = lines.indices.last, let previous = lines[index].first, abs(previous.rect.midY - character.rect.midY) < max(3, character.rect.height * 0.35) { lines[index].append(character) }
            else { lines.append([character]) }
        }
        var cells: [TextCell] = []
        for line in lines {
            var current: TextCell?
            var previous: TextCell?
            for character in line.sorted(by: { $0.rect.minX < $1.rect.minX }) {
                if character.text.trimmingCharacters(in: .whitespaces).isEmpty && character.rect.width > max(7, character.rect.height * 0.7) {
                    if let cell = current, !cell.text.trimmingCharacters(in: .whitespaces).isEmpty { cells.append(.init(text: cell.text.trimmingCharacters(in: .whitespaces), rect: cell.rect)) }
                    current = nil; previous = nil; continue
                }
                if let prev = previous, character.rect.minX - prev.rect.maxX > max(7, character.rect.height * 0.7) {
                    if let cell = current, !cell.text.trimmingCharacters(in: .whitespaces).isEmpty { cells.append(.init(text: cell.text.trimmingCharacters(in: .whitespaces), rect: cell.rect)) }
                    current = nil
                }
                if current == nil { current = character }
                else { current!.text += character.text; current!.rect = current!.rect.union(character.rect) }
                previous = character
            }
            if let cell = current, !cell.text.trimmingCharacters(in: .whitespaces).isEmpty { cells.append(.init(text: cell.text.trimmingCharacters(in: .whitespaces), rect: cell.rect)) }
        }
        return cells + annotationCells(page, transform: displayed)
    }
}
