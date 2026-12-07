// iPhone 版下載的 QR code（docs/website.md §22.1）：用 macOS 的 Core Image 產生，轉成 SVG（白底、四格的留白），
// 再用 Core Image 的 QR 辨識讀一次，讀出來的網址不對就失敗。網址或圖換了跑一次，連同 site/public 一起 commit。
//   swift site/make-qr.swift https://shiyin.weibuilds.com/download/iphone site/public/images/iphone-qr.svg
import CoreImage
import Foundation

let args = CommandLine.arguments
guard args.count == 3 else {
  FileHandle.standardError.write(Data("用法：swift site/make-qr.swift <網址> <輸出.svg>\n".utf8))
  exit(1)
}
let message = args[1]
let filter = CIFilter(name: "CIQRCodeGenerator")!
filter.setValue(Data(message.utf8), forKey: "inputMessage")
filter.setValue("M", forKey: "inputCorrectionLevel")
let image = filter.outputImage!
let size = Int(image.extent.width)

// 一格一個像素：render 出來的第一列是圖的最上面
var pixels = [UInt8](repeating: 0, count: size * size * 4)
CIContext().render(image, toBitmap: &pixels, rowBytes: size * 4, bounds: image.extent, format: .RGBA8, colorSpace: CGColorSpaceCreateDeviceRGB())
let dark = (0..<size).map { y in (0..<size).map { x in pixels[(y * size + x) * 4] < 128 } }

// Core Image 的圖四周已經有一格白邊；QR code 的規格要四格，另外補三格
let quiet = 3
let n = size + quiet * 2
var path = ""
for y in 0..<size {
  var x = 0
  while x < size {
    guard dark[y][x] else { x += 1; continue }
    var run = 1
    while x + run < size && dark[y][x + run] { run += 1 }
    path += "M\(x + quiet) \(y + quiet)h\(run)v1h-\(run)z"
    x += run
  }
}
let svg = """
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 \(n) \(n)" width="\(n * 4)" height="\(n * 4)" shape-rendering="crispEdges"><rect width="\(n)" height="\(n)" fill="#fff"/><path fill="#000" d="\(path)"/></svg>

"""

// 照寫進 SVG 的格子畫一張圖、讀讀看
let scale = 8
let side = n * scale
var check = [UInt8](repeating: 255, count: side * side)
for y in 0..<size { for x in 0..<size where dark[y][x] {
  for dy in 0..<scale { for dx in 0..<scale { check[((y + quiet) * scale + dy) * side + (x + quiet) * scale + dx] = 0 } }
} }
let provider = CGDataProvider(data: Data(check) as CFData)!
let cg = CGImage(width: side, height: side, bitsPerComponent: 8, bitsPerPixel: 8, bytesPerRow: side, space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGBitmapInfo(rawValue: 0), provider: provider, decode: nil, shouldInterpolate: false, intent: .defaultIntent)!
let detector = CIDetector(ofType: CIDetectorTypeQRCode, context: nil, options: [CIDetectorAccuracy: CIDetectorAccuracyHigh])!
let decoded = (detector.features(in: CIImage(cgImage: cg)).first as? CIQRCodeFeature)?.messageString
guard decoded == message else {
  FileHandle.standardError.write(Data("讀回來的是「\(decoded ?? "（讀不到）")」，跟「\(message)」不一樣\n".utf8))
  exit(1)
}
try! svg.write(toFile: args[2], atomically: true, encoding: .utf8)
print("\(args[2])：\(size - 2) 格，讀回來是 \(decoded!)")
