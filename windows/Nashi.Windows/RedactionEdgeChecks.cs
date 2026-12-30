using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Nashi.Windows;

internal static class RedactionEdgeChecks
{
    internal static void Run(string root,Action<bool,string> check)
    {
        // Black with white from column 31 and row 31. The selection ends inside column and row 31, so those must be covered
        // completely while 32 stays as it was.
        const int side=64;var pixels=new byte[side*side*4];
        for(var y=0;y<side;y++)for(var x=0;x<side;x++){var n=(y*side+x)*4;pixels[n]=pixels[n+1]=pixels[n+2]=(byte)(x>=31||y>=31?255:0);pixels[n+3]=255;}
        var source=Path.Combine(root,"Redaction edge.png");ImageEngine.Save(BitmapSource.Create(side,side,96,96,PixelFormats.Bgra32,null,pixels,side*4),source,"png");
        foreach(var style in new[]{"solid","pixelate","blur"})
        {
            var redacted=ImageEngine.Load(ImageEngine.Apply("redactImage",[source],root,new(){Redactions=[new Rect(10.6,10.6,20.8,20.8)],RedactionStyle=style})[0]);
            int Value(int x,int y){var pixel=new byte[4];new FormatConvertedBitmap(redacted,PixelFormats.Bgra32,null,0).CopyPixels(new Int32Rect(x,y,1,1),pixel,4,0);return pixel[0];}
            var expected=style=="solid"?0:128;
            check(Value(31,20)<=expected&&Value(20,31)<=expected,$"{style} photo redaction left the edge of the selection visible ({Value(31,20)}, {Value(20,31)})");
            check(Value(32,20)==255&&Value(20,32)==255,$"{style} photo redaction changed pixels outside the selection");
        }
        // A black bar on a transparent photo, under two overlapping selections: it must not show through the patches.
        var clear=new byte[side*side*4];for(var y=0;y<side;y++)for(var x=30;x<33;x++)clear[(y*side+x)*4+3]=255;
        var transparent=Path.Combine(root,"Redaction transparent.png");ImageEngine.Save(BitmapSource.Create(side,side,96,96,PixelFormats.Bgra32,null,clear,side*4),transparent,"png");
        foreach(var style in new[]{"solid","pixelate","blur"})
        {
            var redacted=new FormatConvertedBitmap(ImageEngine.Load(ImageEngine.Apply("redactImage",[transparent],root,new(){Redactions=[new Rect(8,8,48,30),new Rect(8,20,48,36)],RedactionStyle=style})[0]),PixelFormats.Bgra32,null,0);
            var result=new byte[clear.Length];redacted.CopyPixels(result,side*4,0);int Alpha(int x,int y)=>result[(y*side+x)*4+3];
            foreach(var y in new[]{8,14,25,45,55})check(Math.Abs(Alpha(31,y)-Alpha(27,y))<64,$"The original shows through a {style} redaction of a transparent photo at row {y} ({Alpha(31,y)} beside {Alpha(27,y)})");
            var untouched=true;for(var y=0;y<side;y++)for(var x=0;x<side;x++)if(x<8||x>=56||y<8||y>=56)untouched&=Alpha(x,y)==clear[(y*side+x)*4+3];
            check(untouched,$"{style} redaction changed a transparent photo outside the selection");
        }
    }
}
