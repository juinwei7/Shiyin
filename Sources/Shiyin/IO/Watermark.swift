import AppKit
import CoreGraphics

/// 匯出浮水印（R142.4、design §114.4）：PDF 產生後逐頁疊上去（不動原本的排版、分頁，字照樣選得到），
/// 頁尾置中一行 8 點灰字；公司要的話頁面中間一行淡淡的斜字（-30 度往右上，縮到放得進頁面）
enum PDFWatermark {
    struct Failure: LocalizedError {
        var errorDescription: String? { String(localized: "沒辦法加上浮水印") }
    }

    static func apply(_ url: URL, mark: CompanyPolicy.Mark) throws {
        guard let source = CGPDFDocument(url as CFURL), source.numberOfPages > 0 else { throw Failure() }
        let temp = url.deletingLastPathComponent().appendingPathComponent(".\(url.lastPathComponent).watermark")
        guard let context = CGContext(temp as CFURL, mediaBox: nil, nil) else { throw Failure() }
        for index in 1...source.numberOfPages {
            guard let page = source.page(at: index) else { continue }
            var box = page.getBoxRect(.mediaBox)
            context.beginPage(mediaBox: &box)
            context.drawPDFPage(page)
            NSGraphicsContext.saveGraphicsState()
            NSGraphicsContext.current = NSGraphicsContext(cgContext: context, flipped: false)
            draw(mark, in: box, context: context)
            NSGraphicsContext.restoreGraphicsState()
            context.endPage()
        }
        context.closePDF()
        _ = try FileManager.default.replaceItemAt(url, withItemAt: temp)
    }

    static func draw(_ mark: CompanyPolicy.Mark, in box: CGRect, context: CGContext) {
        let footer = NSAttributedString(string: mark.text, attributes: [
            .font: NSFont.systemFont(ofSize: 8), .foregroundColor: NSColor(white: 0.45, alpha: 1),
        ])
        let size = footer.size()
        let width = min(size.width, box.width - 48)
        footer.draw(with: CGRect(x: box.midX - width / 2, y: box.minY + 20, width: width, height: size.height),
                    options: [.usesLineFragmentOrigin, .truncatesLastVisibleLine])
        guard mark.diagonal else { return }
        // 斜字的長度不超過 min(頁寬 ÷ cos30°, 頁高 ÷ sin30°) × 0.9（後台的預覽同一條規則）
        let angle = CGFloat.pi / 6
        let room = min(box.width / cos(angle), box.height / sin(angle)) * 0.9
        var fontSize: CGFloat = 36
        let probe = NSAttributedString(string: mark.text, attributes: [.font: NSFont.systemFont(ofSize: fontSize, weight: .semibold)])
        if probe.size().width > room { fontSize = max(10, fontSize * room / probe.size().width) }
        let diagonal = NSAttributedString(string: mark.text, attributes: [
            .font: NSFont.systemFont(ofSize: fontSize, weight: .semibold), .foregroundColor: NSColor(white: 0, alpha: 0.06),
        ])
        let textSize = diagonal.size()
        context.saveGState()
        context.translateBy(x: box.midX, y: box.midY)
        context.rotate(by: angle)
        diagonal.draw(at: CGPoint(x: -textSize.width / 2, y: -textSize.height / 2))
        context.restoreGState()
    }
}

/// Word 的浮水印：每一頁的頁首、頁尾一行 8 點灰字（header1.xml、footer1.xml，接在 sectPr）
enum DocxWatermark {
    static func apply(_ docx: Data, mark: CompanyPolicy.Mark) throws -> Data {
        let fm = FileManager.default
        let root = fm.temporaryDirectory.appendingPathComponent("ShiyinDocxMark-\(UUID().uuidString)", isDirectory: true)
        let dir = root.appendingPathComponent("docx", isDirectory: true)
        try fm.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: root) }
        let source = root.appendingPathComponent("in.docx"), output = root.appendingPathComponent("out.docx")
        try docx.write(to: source)
        try DocxImages.run("/usr/bin/unzip", ["-q", "-o", source.path, "-d", dir.path])

        let text = mark.text.replacingOccurrences(of: "&", with: "&amp;").replacingOccurrences(of: "<", with: "&lt;").replacingOccurrences(of: ">", with: "&gt;")
        let namespaces = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\""
        let paragraph = "<w:p><w:pPr><w:jc w:val=\"center\"/></w:pPr><w:r><w:rPr><w:color w:val=\"8E8E93\"/><w:sz w:val=\"16\"/></w:rPr><w:t xml:space=\"preserve\">\(text)</w:t></w:r></w:p>"
        let head = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n"
        try (head + "<w:hdr \(namespaces)>\(paragraph)</w:hdr>").write(to: dir.appendingPathComponent("word/header1.xml"), atomically: true, encoding: .utf8)
        try (head + "<w:ftr \(namespaces)>\(paragraph)</w:ftr>").write(to: dir.appendingPathComponent("word/footer1.xml"), atomically: true, encoding: .utf8)

        let documentURL = dir.appendingPathComponent("word/document.xml")
        var document = try String(contentsOf: documentURL, encoding: .utf8)
        if let tag = document.range(of: "<w:document "), !document.contains("xmlns:r=") {
            document.replaceSubrange(tag, with: "<w:document xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" ")
        }
        let references = "<w:headerReference w:type=\"default\" r:id=\"rIdShiyinHeader\"/><w:footerReference w:type=\"default\" r:id=\"rIdShiyinFooter\"/>"
        // 頁首頁尾的參照要是 sectPr 的第一個子元素
        if let start = document.range(of: "<w:sectPr", options: .backwards),
           let close = document.range(of: ">", range: start.upperBound..<document.endIndex) {
            if document[document.index(before: close.lowerBound)] == "/" {
                document.replaceSubrange(document.index(before: close.lowerBound)..<close.upperBound, with: ">\(references)</w:sectPr>")
            } else {
                document.insert(contentsOf: references, at: close.upperBound)
            }
        } else if let body = document.range(of: "</w:body>", options: .backwards) {
            document.insert(contentsOf: "<w:sectPr>\(references)</w:sectPr>", at: body.lowerBound)
        }
        try document.write(to: documentURL, atomically: true, encoding: .utf8)

        let relsURL = dir.appendingPathComponent("word/_rels/document.xml.rels")
        var rels = try String(contentsOf: relsURL, encoding: .utf8)
        rels = rels.replacingOccurrences(of: "</Relationships>", with:
            "<Relationship Id=\"rIdShiyinHeader\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/header\" Target=\"header1.xml\"/>"
            + "<Relationship Id=\"rIdShiyinFooter\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/footer\" Target=\"footer1.xml\"/></Relationships>")
        try rels.write(to: relsURL, atomically: true, encoding: .utf8)

        let typesURL = dir.appendingPathComponent("[Content_Types].xml")
        var types = try String(contentsOf: typesURL, encoding: .utf8)
        types = types.replacingOccurrences(of: "</Types>", with:
            "<Override PartName=\"/word/header1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.header+xml\"/>"
            + "<Override PartName=\"/word/footer1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml\"/></Types>")
        try types.write(to: typesURL, atomically: true, encoding: .utf8)

        let entries = (try fm.contentsOfDirectory(atPath: dir.path)).filter { $0 != "[Content_Types].xml" }.sorted()
        try DocxImages.run("/usr/bin/zip", ["-X", "-q", "-r", output.path, "[Content_Types].xml"] + entries, in: dir)
        return try Data(contentsOf: output)
    }
}
