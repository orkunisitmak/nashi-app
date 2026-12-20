import XCTest
import ImageIO
@testable import NashiCore

// ImageIO lists {Exif}.PixelXDimension/PixelYDimension for every JPEG, even one with
// no metadata at all, because it derives them from the encoded size. ExifTool knows
// them only as ExifImageWidth/ExifImageHeight, so they cannot be removed and the
// editor must show them read-only. ExifTool is replaced (NASHI_EXIFTOOL) by a fake
// that knows two tags: "-all=" or a known removal swaps in an ImageIO-encoded variant
// without them, and a run with nothing known to do fails, as ExifTool does.
final class ImageMetadataDerivedSizeFieldsTests: XCTestCase {
    private static let fake = #"""
    #!/usr/bin/perl
    use strict;
    if (@ARGV && $ARGV[0] eq '-config') { shift @ARGV; shift @ARGV }
    my $dir=$ENV{FAKE_DIR};
    my %value=('IFD0:Artist'=>'Holiday Author','ExifIFD:OwnerName'=>'Ayse Yilmaz');
    my $file=$ARGV[-1];
    sub tags { my $f=shift; if (open my $h,'<',"$dir/state/".unpack('H*',$f)) { local $/; my $d=<$h>; return grep {length} split /\n/,$d } return sort keys %value }
    my %a=map {$_=>1} @ARGV;
    if ($a{'-ImageDataHash'}) { print qq([{"SourceFile":"x","ImageDataHash":"feedface"}]); exit 0 }
    if ($a{'-b'}) { exit 0 }
    if ($a{'-j'}) { print '[{"SourceFile":"x"'.join('',map {qq(,"$_":"$value{$_}")} tags($file)).'}]'; exit 0 }
    if ($a{'-overwrite_original'}) {
      my @t=tags($file); my $known=0;
      for my $arg (@ARGV) { next unless $arg=~/^-(.+)=$/; my $tag=$1; if ($tag eq 'all') { @t=(); $known++ } elsif (exists $value{$tag}) { @t=grep {$_ ne $tag} @t; $known++ } else { print STDERR "Warning: Tag '$tag' is not defined\n" } }
      unless ($known) { print STDERR "Nothing to do.\n"; exit 1 }
      mkdir "$dir/state"; open my $s,'>',"$dir/state/".unpack('H*',$file) or die; print $s join("\n",@t); close $s;
      open my $in,'<:raw',"$dir/variant_".join('+',map {(split /:/)[1]} sort @t).".jpg" or die; local $/; my $d=<$in>; close $in;
      open my $o,'>:raw',$file or die; print $o $d; close $o;
      print "    1 image files updated\n"; exit 0
    }
    exit 0
    """#
    private static let variables = ["NASHI_EXIFTOOL", "FAKE_DIR"]
    private var saved: [String: String] = [:]
    private var folder: URL!

    override func setUpWithError() throws {
        for name in Self.variables { if let value = ProcessInfo.processInfo.environment[name] { saved[name] = value } }
        folder = try OutputFiles.temporaryDirectory()
        let tool = folder.appendingPathComponent("exiftool")
        try Data(Self.fake.utf8).write(to: tool)
        setenv("NASHI_EXIFTOOL", tool.path, 1)
        setenv("FAKE_DIR", folder.path, 1)
        try jpeg(folder.appendingPathComponent("variant_.jpg"), artist: false, owner: false)
        try jpeg(folder.appendingPathComponent("variant_Artist.jpg"), artist: true, owner: false)
    }

    override func tearDownWithError() throws {
        for name in Self.variables { if let value = saved[name] { setenv(name, value, 1) } else { unsetenv(name) } }
        try? FileManager.default.removeItem(at: folder)
    }

    private func jpeg(_ url: URL, artist: Bool, owner: Bool) throws {
        let context = try XCTUnwrap(CGContext(data: nil, width: 24, height: 16, bitsPerComponent: 8, bytesPerRow: 0,
            space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
        context.setFillColor(CGColor(red: 0.2, green: 0.5, blue: 0.7, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: 24, height: 16))
        var properties: [CFString: Any] = [:]
        if artist { properties[kCGImagePropertyTIFFDictionary] = [kCGImagePropertyTIFFArtist: "Holiday Author"] }
        if owner { properties[kCGImagePropertyExifDictionary] = [kCGImagePropertyExifCameraOwnerName: "Ayse Yilmaz"] }
        let destination = try XCTUnwrap(CGImageDestinationCreateWithURL(url as CFURL, "public.jpeg" as CFString, 1, nil))
        CGImageDestinationAddImage(destination, try XCTUnwrap(context.makeImage()), properties as CFDictionary)
        XCTAssertTrue(CGImageDestinationFinalize(destination))
    }

    // The fake answers reads only for files it wrote, so check saved copies through ImageIO.
    private func imageIO(_ url: URL) throws -> [String: Any] {
        let source = try XCTUnwrap(CGImageSourceCreateWithURL(url as CFURL, nil))
        return try XCTUnwrap(CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [String: Any])
    }

    private func outputFolder() throws -> (URL, OperationOptions) {
        let output = folder.appendingPathComponent("Output")
        try FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)
        var options = OperationOptions(); options.outputDirectory = output
        return (output, options)
    }

    func testDerivedSizeFieldsAreReadOnly() {
        for key in ["{Exif}.PixelXDimension", "{Exif}.PixelYDimension", "{TIFF}.TileWidth", "{TIFF}.TileLength", "{exif}.pixelxdimension"] {
            XCTAssertFalse(ImageMetadataEngine.isWritable(key), key)
        }
        for key in ["{Exif}.UserComment", "{Exif}.CameraOwnerName", "{TIFF}.Artist", "{GPS}.Latitude"] {
            XCTAssertTrue(ImageMetadataEngine.isWritable(key), key)
        }
    }

    func testRemoveAllIgnoresListedSizeFields() throws {
        let input = folder.appendingPathComponent("Holiday.jpg")
        try jpeg(input, artist: true, owner: true)
        let listed = try ImageEngine.readMetadata(input)
        XCTAssertEqual(listed["{Exif}.PixelXDimension"], "24")
        XCTAssertEqual(listed["{Exif}.PixelYDimension"], "16")

        // A caller that sends every listed row along with Remove All still gets a clean copy.
        let (_, options) = try outputFolder()
        var changes = ImageMetadataOptions()
        changes.removeAll = true
        changes.removals = ["{Exif}.PixelXDimension", "{Exif}.PixelYDimension"]
        let cleaned = try ImageEngine.editMetadata(input, changes: changes, options: options)
        let after = try imageIO(cleaned)
        let tiff = after[kCGImagePropertyTIFFDictionary as String] as? [String: Any]
        let exif = try XCTUnwrap(after[kCGImagePropertyExifDictionary as String] as? [String: Any])
        XCTAssertNil(tiff?[kCGImagePropertyTIFFArtist as String])
        XCTAssertNil(exif[kCGImagePropertyExifCameraOwnerName as String])
        XCTAssertEqual(exif[kCGImagePropertyExifPixelXDimension as String] as? Int, 24)
    }

    func testRemovingSizeFieldAloneIsRefusedAsReadOnly() throws {
        let input = folder.appendingPathComponent("Holiday.jpg")
        try jpeg(input, artist: true, owner: true)
        let original = try Data(contentsOf: input)
        let (output, options) = try outputFolder()
        var changes = ImageMetadataOptions()
        changes.removals = ["{Exif}.OwnerName", "{Exif}.PixelXDimension"]
        XCTAssertThrowsError(try ImageEngine.editMetadata(input, changes: changes, options: options)) { error in
            XCTAssertTrue("\(error)".contains("read-only"), "\(error)")
        }
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: output.path), [])
        XCTAssertEqual(try Data(contentsOf: input), original)

        // Other removals are still verified against what ImageIO reports afterwards.
        changes.removals = ["{Exif}.OwnerName"]
        let edited = try ImageEngine.editMetadata(input, changes: changes, options: options)
        let after = try imageIO(edited)
        XCTAssertNil((after[kCGImagePropertyExifDictionary as String] as? [String: Any])?[kCGImagePropertyExifCameraOwnerName as String])
        // The fake swaps in the variant that still has the artist.
        XCTAssertEqual(try Data(contentsOf: edited), try Data(contentsOf: folder.appendingPathComponent("variant_Artist.jpg")))
    }
}
