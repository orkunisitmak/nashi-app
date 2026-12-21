using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows;
using global::Windows.Storage;
using global::Windows.Storage.Streams;
using global::Windows.Graphics.Imaging;
using global::Windows.Media.Ocr;
using global::Windows.Media.FaceAnalysis;
using Nashi.Core;
namespace Nashi.Windows;
public static class NativePdf
{
    public static Task<byte[][]> RenderAsync(string path,int dpi=144,CancellationToken token=default,string password="")=>Task.Run(()=>
    {
        using var pdf=PdfRasterDocument.Open(path,password);var images=new List<byte[]>();long total=0;
        for(var i=0;i<pdf.PageCount;i++){token.ThrowIfCancellationRequested();var image=pdf.RenderPage(i,dpi,token);total+=image.LongLength;if(total>512_000_000)throw new InvalidDataException("Rendered pages exceed 512 MB. Choose a lower DPI or split the PDF first.");images.Add(image);}return images.ToArray();
    },token);
    // Only the listed 1-based pages, so a fallback for a few pages does not render a whole document.
    public static Task<Dictionary<int,byte[]>> RenderPagesAsync(string path,IReadOnlyCollection<int> pages,int dpi=144,CancellationToken token=default,string password="")=>Task.Run(()=>
    {
        using var pdf=PdfRasterDocument.Open(path,password);var images=new Dictionary<int,byte[]>();long total=0;
        foreach(var page in pages.Distinct()){token.ThrowIfCancellationRequested();if(page<1||page>pdf.PageCount)continue;var image=pdf.RenderPage(page-1,dpi,token);total+=image.LongLength;if(total>512_000_000)throw new InvalidDataException("Rendered pages exceed 512 MB. Choose a lower DPI or split the PDF first.");images[page]=image;}return images;
    },token);
    public static async Task<Rect[]> DetectAsync(BitmapSource image,bool text,bool faces)
    {
        // Windows OCR refuses images wider or taller than MaxImageDimension, so larger photos are scaled down and the
        // regions scaled back. The PNG encode of a large photo takes seconds, so it runs on a worker thread.
        int width=image.PixelWidth,height=image.PixelHeight;var longest=Math.Max(width,height);var scale=longest>OcrEngine.MaxImageDimension?(double)OcrEngine.MaxImageDimension/longest:1;
        var (png,scaledWidth,scaledHeight)=await Task.Run(()=>{BitmapSource source=image;if(scale<1){var scaled=new TransformedBitmap(image,new System.Windows.Media.ScaleTransform(scale,scale));scaled.Freeze();source=scaled;}return (ImageEngine.PngBytes(source),source.PixelWidth,source.PixelHeight);});
        var found=await DetectScaledAsync(png,text,faces);return scale<1?ScaleRegions(found,width,height,scaledWidth,scaledHeight):found;
    }
    // The scaled photo is rounded to whole pixels, so its real ratio differs a little from the nominal scale and may
    // differ per axis. Each axis maps back by its own ratio, and every region is kept inside the photo, because saving
    // refuses a redaction that reaches past the edge.
    internal static Rect[] ScaleRegions(Rect[] found,int width,int height,int scaledWidth,int scaledHeight)
    {
        double sx=(double)width/scaledWidth,sy=(double)height/scaledHeight;
        return found.Select(r=>{double left=Math.Clamp(r.X*sx,0,width),top=Math.Clamp(r.Y*sy,0,height),right=Math.Clamp((r.X+r.Width)*sx,0,width),bottom=Math.Clamp((r.Y+r.Height)*sy,0,height);return new Rect(left,top,right-left,bottom-top);}).Where(r=>r.Width>0&&r.Height>0).ToArray();
    }
    private static async Task<Rect[]> DetectScaledAsync(byte[] png,bool text,bool faces)
    {
        using var stream=new InMemoryRandomAccessStream();using(var writer=new DataWriter(stream.GetOutputStreamAt(0))){writer.WriteBytes(png);await writer.StoreAsync();}stream.Seek(0);var decoder=await global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);using var bitmap=await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied);var regions=new List<Rect>();
        if(text){var engine=OcrEngine.TryCreateFromUserProfileLanguages()??OcrEngine.TryCreateFromLanguage(new global::Windows.Globalization.Language("en-US"));if(engine is null)throw new InvalidOperationException("Install an OCR language in Windows Language settings to detect text.");var result=await engine.RecognizeAsync(bitmap);regions.AddRange(result.Lines.SelectMany(l=>l.Words).Select(w=>new Rect(w.BoundingRect.X,w.BoundingRect.Y,w.BoundingRect.Width,w.BoundingRect.Height)));}
        if(faces){using var gray=SoftwareBitmap.Convert(bitmap,BitmapPixelFormat.Gray8);var detector=await FaceDetector.CreateAsync();regions.AddRange((await detector.DetectFacesAsync(gray)).Select(f=>new Rect(f.FaceBox.X,f.FaceBox.Y,f.FaceBox.Width,f.FaceBox.Height)));}return regions.ToArray();
    }
    public static string[] DecodeQr(BitmapSource image)
    {
        var converted=new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);var pixels=new byte[checked(converted.PixelWidth*converted.PixelHeight*4)];converted.CopyPixels(pixels,converted.PixelWidth*4,0);
        var reader=new ZXing.BarcodeReaderGeneric{AutoRotate=true,Options=new ZXing.Common.DecodingOptions{TryHarder=true,PossibleFormats=[ZXing.BarcodeFormat.QR_CODE]}};return reader.DecodeMultiple(pixels,converted.PixelWidth,converted.PixelHeight,ZXing.RGBLuminanceSource.BitmapFormat.BGRA32)?.Select(r=>r.Text).Distinct().ToArray()??[];
    }
}
