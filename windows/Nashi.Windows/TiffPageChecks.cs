using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;
namespace Nashi.Windows;

internal static class TiffPageChecks
{
    internal static void Run(string root,Action<bool,string> check)
    {
        var folder=Path.Combine(root,"TIFF pages");Directory.CreateDirectory(folder);
        // The reduced copy belongs to the page before it and is not a page of the document.
        var scan=Path.Combine(folder,"Scan.tif");using(var pages=new MagickImageCollection{new MagickImage(MagickColors.Red,80,120),new MagickImage(MagickColors.Red,40,60),new MagickImage(MagickColors.Lime,120,80),new MagickImage(MagickColors.Blue,100,100)})
        {pages[1].SetAttribute("tiff:subfiletype","REDUCEDIMAGE");pages.Write(scan);}
        var photo=Path.Combine(folder,"Photo.png");using(var image=new MagickImage(MagickColors.Yellow,60,60))image.Write(photo);
        void Expect(string path,string name,params (int Width,int Height,Color Color)[] pages)
        {
            using var pdf=PdfRasterDocument.Open(path);check(pdf.PageCount==pages.Length,$"{name} kept {pdf.PageCount} of {pages.Length} pages");
            for(var n=0;n<pages.Length;n++)
            {
                var image=ImageEngine.FromPng(pdf.RenderPage(n,96,CancellationToken.None));var pixel=new byte[4];new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0).CopyPixels(new Int32Rect(image.PixelWidth/2,image.PixelHeight/2,1,1),pixel,4,0);var color=pages[n].Color;
                check(Math.Abs(image.PixelWidth-pages[n].Width)<=1&&Math.Abs(image.PixelHeight-pages[n].Height)<=1&&Math.Abs(pixel[0]-color.B)<=2&&Math.Abs(pixel[1]-color.G)<=2&&Math.Abs(pixel[2]-color.R)<=2,$"{name} changed the size, order or content of page {n+1}");
            }
        }
        (int,int,Color)[] scanned=[(80,120,Colors.Red),(120,80,Colors.Lime),(100,100,Colors.Blue)];
        Expect(ImageEngine.Apply("createPDF",[scan,photo],folder,new())[0],"Create PDF",[..scanned,(60,60,Colors.Yellow)]);
        var converted=ImageEngine.Apply("convert",[scan,photo],folder,new(),"pdf");check(converted.Count==2&&Path.GetFileName(converted[0])=="Scan.pdf","Converting to PDF changed the output names");
        Expect(converted[0],"Convert to PDF",scanned);Expect(converted[1],"Convert to PDF",(60,60,Colors.Yellow));
        var before=Directory.GetFiles(folder).Length;using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        try{ImageEngine.Apply("createPDF",[scan],folder,new(),token:cancelled.Token);check(false,"Cancelled Create PDF continued");}catch(OperationCanceledException){check(Directory.GetFiles(folder).Length==before,"Cancelled Create PDF left a file");}
    }
}
