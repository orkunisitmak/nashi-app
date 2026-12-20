import XCTest
import AppKit
import PDFKit
@testable import NashiCore

/// Filled form fields and FreeText notes are annotations, not page text. Editable
/// PDF to text, Word/Pages and Excel must keep them beside the page text, as the
/// page picture and OCR of a page without a text layer already do.
final class PDFFormAnswersExtractionTests: XCTestCase {
    private var root: URL!
    override func setUpWithError() throws { root = try OutputFiles.temporaryDirectory() }
    override func tearDownWithError() throws { try? FileManager.default.removeItem(at: root) }

    func testFilledFormAnswersAndNotesReachEditableOutputs() throws {
        let input = try form()
        let text = try output(input, "txt")
        XCTAssertEqual(text, "Applicant name: Zelda Quixote\n☒ I agree\nReviewed by Marlow\nColour: Green")
        XCTAssertTrue(try output(input, "md").contains("Applicant name: Zelda Quixote"))
        let document = try XMLDocument(xmlString: try output(input, "docx"))
        let blocks = try document.nodes(forXPath: "//*[local-name()='p' or local-name()='table-row']").compactMap(\.stringValue)
        XCTAssertTrue(blocks.contains { $0.contains("Applicant name:") && $0.contains("Zelda Quixote") }, "\(blocks)")
        XCTAssertTrue(blocks.contains { $0.contains("Colour:") && $0.contains("Green") }, "\(blocks)")
        let sheet = try XMLDocument(xmlString: try output(input, "xlsx"))
        let rows = try sheet.nodes(forXPath: "//*[local-name()='table-row']").map { try $0.nodes(forXPath: "*[local-name()='table-cell']").compactMap(\.stringValue) }
        XCTAssertTrue(rows.contains { $0.contains("Applicant name:") && $0.contains("Zelda Quixote") }, "\(rows)")
        for hidden in ["Hidden note", "hunter2"] { XCTAssertFalse(text.contains(hidden)) }
    }

    /// /FT and /Ff are inherited through /Parent and real forms often keep them
    /// on the field above the widget. PDFKit resolves one level only, so a text
    /// type on the parent and the password flag on the grandparent read as a
    /// plain text field there. A /Parent cycle cannot be resolved and is left out.
    func testPasswordFlagSetOnlyOnAParentFieldKeepsTheValueOut() throws {
        let input = root.appendingPathComponent("Parents.pdf")
        try rawPDF([
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R 8 0 R 10 0 R 12 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> /Contents 4 0 R /Annots [7 0 R 9 0 R 11 0 R 13 0 R] >>",
            "STREAM BT /F1 14 Tf 20 250 Td (Access code:) Tj 0 -50 Td (PIN:) Tj 0 -50 Td (Loop:) Tj 0 -50 Td (Nested:) Tj ET",
            "<< /Ff 8192 /T (account) /Kids [6 0 R] >>",
            "<< /FT /Tx /T (code) /Parent 5 0 R /V (GrandparentSecret) /Kids [7 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /Rect [150 245 350 269] /Parent 6 0 R /P 3 0 R >>",
            "<< /FT /Tx /Ff 8192 /T (pin) /V (ParentSecret) /Kids [9 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /Rect [150 195 350 219] /Parent 8 0 R /P 3 0 R >>",
            "<< /FT /Tx /T (loop) /V (LoopSecret) /Parent 10 0 R /Kids [11 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /Rect [150 145 350 169] /Parent 10 0 R /P 3 0 R >>",
            "<< /FT /Tx /T (nested) /V (Nested answer) /Kids [13 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /Rect [150 95 350 119] /Parent 12 0 R /P 3 0 R >>",
        ]).write(to: input)
        let outputs = try ["txt", "md", "docx", "xlsx"].map { try output(input, $0) }
        XCTAssertTrue(outputs[0].contains("Nested: Nested answer"), outputs[0])
        for (format, value) in zip(["txt", "md", "docx", "xlsx"], outputs) {
            XCTAssertTrue(value.contains("Nested answer"), format)
            for secret in ["GrandparentSecret", "ParentSecret", "LoopSecret"] { XCTAssertFalse(value.contains(secret), "\(format): \(secret)") }
        }
    }

    /// A page without annotations keeps the page text exactly as before.
    func testPageWithoutAnnotationsKeepsItsText() throws {
        let input = root.appendingPathComponent("Plain.pdf")
        try rawPDF([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> /Contents 4 0 R >>",
            "STREAM BT /F1 14 Tf 20 250 Td (First line) Tj 0 -40 Td (Second line) Tj ET",
        ]).write(to: input)
        let page = try XCTUnwrap(PDFDocument(url: input)?.page(at: 0))
        XCTAssertEqual(try PDFOfficeCodec.text(page, token: .init()), try XCTUnwrap(page.string))
        XCTAssertEqual(try output(input, "txt"), page.string)
    }

    /// A PDF from numbered object bodies; "STREAM <content>" makes a content stream.
    private func rawPDF(_ objects: [String]) -> Data {
        var pdf = "%PDF-1.7\n", offsets: [Int] = []
        for (index, object) in objects.enumerated() {
            offsets.append(pdf.utf8.count)
            let body = object.hasPrefix("STREAM ") ? String(object.dropFirst(7)) : nil
            pdf += "\(index + 1) 0 obj\n" + (body.map { "<< /Length \($0.utf8.count) >>\nstream\n\($0)\nendstream" } ?? object) + "\nendobj\n"
        }
        let xref = pdf.utf8.count
        pdf += "xref\n0 \(objects.count + 1)\n0000000000 65535 f \n" + offsets.map { String(format: "%010d 00000 n \n", $0) }.joined()
        pdf += "trailer\n<< /Size \(objects.count + 1) /Root 1 0 R >>\nstartxref\n\(xref)\n%%EOF\n"
        return Data(pdf.utf8)
    }

    private func output(_ input: URL, _ format: String) throws -> String {
        let work = root.appendingPathComponent(format)
        try FileManager.default.createDirectory(at: work, withIntermediateDirectories: true)
        return try String(contentsOf: PDFOfficeCodec.prepare(input, to: format, at: work, options: OperationOptions(), token: .init()), encoding: .utf8)
    }

    private func form() throws -> URL {
        let source = root.appendingPathComponent("Blank.pdf")
        var media = CGRect(x: 0, y: 0, width: 400, height: 300)
        let context = try XCTUnwrap(CGContext(consumer: try XCTUnwrap(CGDataConsumer(url: source as CFURL)), mediaBox: &media, nil))
        context.beginPDFPage(nil)
        NSGraphicsContext.saveGraphicsState(); NSGraphicsContext.current = NSGraphicsContext(cgContext: context, flipped: false)
        for (label, x, y) in [("Applicant name:", 20.0, 250.0), ("I agree", 45.0, 200.0), ("Colour:", 20.0, 60.0)] {
            (label as NSString).draw(at: CGPoint(x: x, y: y), withAttributes: [.font: NSFont.systemFont(ofSize: 14)])
        }
        NSGraphicsContext.restoreGraphicsState()
        context.endPDFPage(); context.closePDF()
        let document = try XCTUnwrap(PDFDocument(url: source)), page = try XCTUnwrap(document.page(at: 0))
        let name = PDFAnnotation(bounds: CGRect(x: 150, y: 245, width: 200, height: 24), forType: .widget, withProperties: nil)
        name.widgetFieldType = .text; name.fieldName = "name"; name.widgetStringValue = "Zelda Quixote"
        let agree = PDFAnnotation(bounds: CGRect(x: 20, y: 199, width: 18, height: 18), forType: .widget, withProperties: nil)
        agree.widgetFieldType = .button; agree.widgetControlType = .checkBoxControl; agree.fieldName = "agree"; agree.buttonWidgetState = .onState
        let colour = PDFAnnotation(bounds: CGRect(x: 150, y: 56, width: 120, height: 24), forType: .widget, withProperties: nil)
        colour.widgetFieldType = .choice; colour.choices = ["Red", "Green"]; colour.widgetStringValue = "Green"; colour.fieldName = "colour"
        let note = PDFAnnotation(bounds: CGRect(x: 20, y: 110, width: 300, height: 40), forType: .freeText, withProperties: nil)
        note.contents = "Reviewed by Marlow"; note.font = NSFont.systemFont(ofSize: 16); note.fontColor = .black; note.color = .clear
        let password = PDFAnnotation(bounds: CGRect(x: 280, y: 20, width: 100, height: 20), forType: .widget, withProperties: nil)
        password.widgetFieldType = .text; password.fieldName = "pw"; password.widgetStringValue = "hunter2"; password.setValue(NSNumber(value: 8192), forAnnotationKey: .widgetFieldFlags)
        let hidden = PDFAnnotation(bounds: CGRect(x: 20, y: 10, width: 100, height: 20), forType: .freeText, withProperties: nil)
        hidden.contents = "Hidden note"; hidden.setValue(NSNumber(value: 2), forAnnotationKey: .flags)
        for annotation in [name, agree, colour, note, password, hidden] { page.addAnnotation(annotation) }
        let input = root.appendingPathComponent("Form.pdf")
        XCTAssertTrue(document.write(to: input))
        return input
    }
}
