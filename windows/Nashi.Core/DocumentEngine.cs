using System.IO.Compression;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Nashi.Core;

public static partial class DocumentEngine
{
    public static IReadOnlyList<string> Pdf(string tool,IReadOnlyList<string> inputs,string destination,int[]? pages=null,CancellationToken token=default,Dictionary<int,int>? rotations=null,int pagesPerFile=1,int[]? pageRotations=null,string password="",bool uniformWidth=false,string pageRanges="",string? outputName=null)
    {
        using var tx=new ExportTransaction(destination);var outputs=new List<string>();
        if(tool=="mergePDFs")
        {
            if(inputs.Count<2)throw new ArgumentException("Choose at least two PDFs.");
            // The merged PDF keeps the first document's properties, read before its pages are copied.
            using var merged=new PdfDocument();using(var first=PdfReader.Open(inputs[0],password,PdfDocumentOpenMode.Import))KeepInfo(first,merged);
            foreach(var file in inputs){token.ThrowIfCancellationRequested();using var source=PdfReader.Open(file,password,PdfDocumentOpenMode.Import);RequireRebuildable(source,tool);foreach(var page in source.Pages)merged.AddPage(page);}
            var output=SafePaths.Unique(tx.StagingDirectory,SafePaths.FileStem(outputName,"Merged",".pdf")+".pdf");merged.Save(output);outputs.Add(output);
        }
        else foreach(var input in inputs)
        {
            token.ThrowIfCancellationRequested();using var source=PdfReader.Open(input,password,PdfDocumentOpenMode.Import);RequireRebuildable(source,tool);
            if(tool=="splitPDF")
            {
                if(pagesPerFile<1||pagesPerFile>1000)throw new ArgumentException("Choose between 1 and 1,000 pages per file.");
                var selected=pages??PageRange(pageRanges,source.PageCount);if(selected.Length==0||selected.Any(p=>p<1||p>source.PageCount))throw new ArgumentException("Choose valid PDF pages.");
                for(var i=0;i<selected.Length;i+=pagesPerFile)
                {
                    token.ThrowIfCancellationRequested();using var part=new PdfDocument();KeepInfo(source,part);foreach(var page in selected.Skip(i).Take(pagesPerFile))part.AddPage(source.Pages[page-1]);
                    var output=SafePaths.Unique(tx.StagingDirectory,Path.GetFileNameWithoutExtension(input)+$" Page {i+1}.pdf");part.Save(output);outputs.Add(output);
                }
            }
            else if(tool=="organizePDF")
            {
                if(pages is null||pages.Length==0||pages.Any(p=>p<1||p>source.PageCount))throw new ArgumentException("Enter page numbers within this PDF, in the desired order.");
                if(uniformWidth&&(source.Internals.Catalog.Elements.ContainsKey("/Names")||source.Internals.Catalog.Elements.ContainsKey("/Outlines")||source.Pages.Cast<PdfPage>().Any(p=>p.Elements.ContainsKey("/Annots"))))throw new ArgumentException("Turn off uniform width to preserve this PDF’s form fields, attachments, links or navigation.");
                using var result=new PdfDocument();KeepInfo(source,result);for(var n=0;n<pages.Length;n++){var page=pages[n];var added=result.AddPage(source.Pages[page-1]);added.Rotate=(added.Rotate+(pageRotations is not null?pageRotations[n]:rotations?.GetValueOrDefault(page)??0))%360;}
                var output=SafePaths.Unique(tx.StagingDirectory,Path.GetFileNameWithoutExtension(input)+" Organized.pdf");result.Save(output);if(uniformWidth&&tool=="organizePDF"){UniformWidths(output,token);KeepInfo(source,output);}outputs.Add(output);
            }
            else if(tool=="compress")
            {
                // A rebuilt copy is saved without the password and permissions, which macOS keeps. PDFsharp cannot re-create them
                // (the typed password may be the owner's), so a protected PDF is kept byte for byte instead of losing its protection.
                if(Protected(source)){var kept=SafePaths.Unique(tx.StagingDirectory,Path.GetFileNameWithoutExtension(input)+" Compressed.pdf");File.Copy(input,kept);outputs.Add(kept);continue;}
                // Compression keeps the document properties, as on macOS; only metadata cleanup clears them.
                using var result=new PdfDocument();foreach(var page in source.Pages)result.AddPage(page);result.Options.CompressContentStreams=true;result.Info.Title=source.Info.Title;result.Info.Author=source.Info.Author;result.Info.Subject=source.Info.Subject;result.Info.Keywords=source.Info.Keywords;result.Info.Creator=source.Info.Creator;
                var output=SafePaths.Unique(tx.StagingDirectory,Path.GetFileNameWithoutExtension(input)+" Compressed.pdf");result.Save(output);outputs.Add(output);
            }
            else if(tool=="removeMetadata")
            {
                using var result=new PdfDocument();var copies=new Dictionary<PdfPage,PdfPage>();foreach(var page in source.Pages){var copy=result.AddPage(page);copy.Elements.Remove("/Metadata");copy.Elements.Remove("/PieceInfo");copies[page]=copy;}CopyOutlines(source,result,copies);CopyPageLabels(source,result);ClearAnnotationMetadata(result);StripPdfMetadataObjects(result);result.Options.CompressContentStreams=true;result.Info.Title="";result.Info.Author="";result.Info.Subject="";result.Info.Keywords="";result.Info.Creator="";foreach(var k in new[]{"/CreationDate","/ModDate","/Trapped"})result.Info.Elements.Remove(k);
                var output=SafePaths.Unique(tx.StagingDirectory,Path.GetFileNameWithoutExtension(input)+(tool=="compress"?" Compressed.pdf":" Metadata.pdf"));result.Save(output);outputs.Add(output);
            }
            else throw new ArgumentException("Unknown PDF tool.");
        }
        return tx.Publish(outputs,token);
    }
    // Page edits keep the first document's properties, as on macOS and as Compress does; only metadata cleanup clears them.
    // Empty ones are left out, so a PDF without a title is saved exactly as before.
    private static void KeepInfo(PdfDocument source,PdfDocument result)
    {
        var info=source.Info;if(info.Title.Length>0)result.Info.Title=info.Title;if(info.Author.Length>0)result.Info.Author=info.Author;if(info.Subject.Length>0)result.Info.Subject=info.Subject;
        if(info.Keywords.Length>0)result.Info.Keywords=info.Keywords;if(info.Creator.Length>0)result.Info.Creator=info.Creator;
    }
    private static void KeepInfo(PdfDocument source,string file)
    {
        using var memory=new MemoryStream(File.ReadAllBytes(file));using var redrawn=PdfReader.Open(memory,PdfDocumentOpenMode.Modify);KeepInfo(source,redrawn);redrawn.Save(file);
    }
    /// Whether the PDF was encrypted (a user or owner password); every /Encrypt dictionary names its /Filter.
    public static bool Protected(PdfDocument pdf)=>pdf.SecurityHandler.Elements.ContainsKey("/Filter");
    // These tools copy pages into a new document, which leaves the catalog's form field registry
    // and attachments behind: fields go dead and files disappear without a word. Refuse instead,
    // as macOS does where it cannot keep them. Unlike macOS, metadata cleanup still accepts tagged
    // and layered PDFs: most PDFs saved from Word are tagged, and refusing them would make the tool
    // unusable for them. Their tags and layer settings are dropped, as they were before.
    private static void RequireRebuildable(PdfDocument source,string tool)
    {
        if(tool=="compress")return;var catalog=source.Internals.Catalog.Elements;
        // A signature covers the original bytes, so no page copy can keep it valid. Name it, with
        // macOS's wording (PDFInterop.js), instead of the generic form message below. Signature
        // dictionaries may sit outside the form registry (a /Perms /DocMDP certification), so the whole
        // document is searched.
        if(Signed(source))throw new InvalidDataException(tool=="removeMetadata"?"This PDF contains digital signatures. Metadata cleanup cannot safely preserve those features. No copy was exported.":"This PDF contains digital signatures. This page operation cannot safely preserve that feature. No copy was exported.");
        var widgets=source.Pages.Cast<PdfPage>().Any(p=>p.Elements.GetArray("/Annots") is {} annotations&&annotations.Elements.Any(e=>(e is PdfSharp.Pdf.Advanced.PdfReference reference?reference.Value:e) is PdfDictionary annotation&&annotation.Elements.GetName("/Subtype")=="/Widget"));
        var attachments=catalog.GetDictionary("/Names")?.Elements.ContainsKey("/EmbeddedFiles")==true||catalog.ContainsKey("/AF")||catalog.ContainsKey("/Collection");
        // Some generators write an empty /AcroForm; only fields (or an XFA form) are lost.
        var form=catalog.GetDictionary("/AcroForm");var fields=form is not null&&(form.Elements.GetArray("/Fields") is {Elements.Count:>0}||form.Elements.ContainsKey("/XFA"));
        if(!fields&&!widgets&&!attachments)return;
        throw new InvalidDataException(tool=="removeMetadata"?"This PDF has form fields or attachments that metadata cleanup cannot keep. No copy was exported.":"This PDF has form fields or attachments that merging, splitting or reordering pages cannot keep. No copy was exported.");
    }
    // Walks what the catalog reaches, following references and the dictionaries and arrays written in
    // place: a signature that an incremental update removed can stay in the file, unreachable, and
    // must not count. A signature dictionary has /ByteRange (and usually /Type /Sig). An empty
    // signature field (/FT /Sig without a /V value) is not a signature; it gets the form message.
    private static bool Signed(PdfDocument source)
    {
        var seen=new HashSet<PdfItem>(ReferenceEqualityComparer.Instance);var pending=new Stack<PdfItem>();pending.Push(source.Internals.Catalog);
        while(pending.TryPop(out var item))
        {
            if(item is PdfSharp.Pdf.Advanced.PdfReference reference){if(reference.Value is {} target)pending.Push(target);continue;}
            if(item is not (PdfDictionary or PdfArray)||!seen.Add(item))continue;
            if(item is PdfDictionary d){if(d.Elements.ContainsKey("/ByteRange")||d.Elements.GetName("/Type")=="/Sig")return true;foreach(var value in d.Elements.Values)if(value is not null)pending.Push(value);}
            else foreach(var value in ((PdfArray)item).Elements)pending.Push(value);
        }
        return false;
    }
    // Remove All drops each review annotation's author and dates, as on macOS, whatever its type (Caret, Squiggly, Polygon…); the note
    // text stays. A widget's /T is its field name, not an author, and forms are refused before this anyway.
    private static void ClearAnnotationMetadata(PdfDocument pdf)
    {
        foreach(var page in pdf.Pages)if(page.Elements.GetArray("/Annots") is {} annotations)foreach(var item in annotations.Elements)
            if((item is PdfSharp.Pdf.Advanced.PdfReference reference?reference.Value:item) is PdfDictionary annotation&&annotation.Elements.GetName("/Subtype")!="/Widget")
                foreach(var key in new[]{"/T","/M","/CreationDate"})annotation.Elements.Remove(key);
    }
    private static void StripPdfMetadataObjects(PdfDocument pdf)
    {
        const int maxDepth=64;
        const int maxResources=10_000;
        pdf.Internals.Catalog.Elements.Remove("/Metadata");
        pdf.Internals.Catalog.Elements.Remove("/PieceInfo");
        var seen=new HashSet<object>(ReferenceEqualityComparer.Instance);
        static PdfItem? Deref(PdfItem? item)=>item is PdfSharp.Pdf.Advanced.PdfReference r?r.Value:item;
        var stack=new Stack<(PdfDictionary Resources,int Depth)>();
        foreach(var page in pdf.Pages)
            if(Deref(page.Elements["/Resources"]) is PdfDictionary pageRes)
                stack.Push((pageRes,0));
        var visitedCount=0;
        while(stack.TryPop(out var item))
        {
            if(!seen.Add(item.Resources))continue;
            if(item.Depth>maxDepth||++visitedCount>maxResources)
                throw new InvalidDataException("This PDF contains too many nested resources. Metadata cleanup cannot verify every image. No copy was exported.");
            if(Deref(item.Resources.Elements["/XObject"]) is not PdfDictionary xobjects||!seen.Add(xobjects))continue;
            foreach(var key in xobjects.Elements.Keys)
            {
                if(Deref(xobjects.Elements[key]) is not PdfDictionary xobj||!seen.Add(xobj))continue;
                xobj.Elements.Remove("/Metadata");
                xobj.Elements.Remove("/PieceInfo");
                var subtype=xobj.Elements.GetName("/Subtype");
                if(subtype=="/Form")
                {
                    if(Deref(xobj.Elements["/Resources"]) is PdfDictionary formRes)
                        stack.Push((formRes,item.Depth+1));
                }
                else if(subtype=="/Image"&&xobj.Stream?.Value is {Length:>4} raw&&IsDirectDctDecode(Deref(xobj.Elements["/Filter"])))
                {
                    var stripped=StripJpegMetadata(raw);
                    if(stripped.Length!=raw.Length||!stripped.AsSpan().SequenceEqual(raw))
                    {
                        xobj.Stream.Value=stripped;
                        xobj.Elements.SetInteger("/Length",stripped.Length);
                    }
                }
            }
        }
        static bool IsDirectDctDecode(PdfItem? filterItem)
            =>filterItem is PdfName name&&name.Value=="/DCTDecode"
            ||filterItem is PdfArray array&&array.Elements.Count==1&&Deref(array.Elements[0]) is PdfName single&&single.Value=="/DCTDecode";
    }
    /// Strips APP1 (EXIF/XMP), APP13 (IPTC/Photoshop), and COM marker segments across single and progressive
    /// multi-scan JPEG streams while preserving JFIF/ICC/Adobe headers, tables, byte stuffing, and RST markers.
    internal static byte[] StripJpegMetadata(byte[] data)
    {
        static InvalidDataException Malformed()=>new("This PDF contains a malformed JPEG image whose metadata cannot be verified clean. No copy was exported.");
        if(data.Length<4||data[0]!=0xFF||data[1]!=0xD8)throw Malformed();
        using var output=new MemoryStream(data.Length);
        output.WriteByte(0xFF);
        output.WriteByte(0xD8);
        var pos=2;
        var sawSos=false;
        while(pos<data.Length)
        {
            if(data[pos]!=0xFF)throw Malformed();
            while(pos<data.Length&&data[pos]==0xFF)pos++;
            if(pos>=data.Length)throw Malformed();
            var marker=data[pos++];
            if(marker is 0x01 or (>=0xD0 and <=0xD7))
            {
                output.WriteByte(0xFF);
                output.WriteByte(marker);
                continue;
            }
            if(marker==0xD9)
            {
                if(!sawSos)throw Malformed();
                output.WriteByte(0xFF);
                output.WriteByte(0xD9);
                return output.ToArray();
            }
            if(pos+2>data.Length)throw Malformed();
            var length=(data[pos]<<8)|data[pos+1];
            if(length<2||pos+length>data.Length)throw Malformed();
            if(marker==0xDA)
            {
                sawSos=true;
                output.WriteByte(0xFF);
                output.WriteByte(0xDA);
                output.Write(data,pos,length);
                pos+=length;
                while(pos<data.Length)
                {
                    var ffOffset=data.AsSpan(pos).IndexOf((byte)0xFF);
                    if(ffOffset<0)throw Malformed();
                    if(ffOffset>0)output.Write(data,pos,ffOffset);
                    pos+=ffOffset;
                    var ffEnd=pos;
                    while(ffEnd<data.Length&&data[ffEnd]==0xFF)ffEnd++;
                    if(ffEnd>=data.Length)throw Malformed();
                    var next=data[ffEnd];
                    if(next==0x00||next is >=0xD0 and <=0xD7)
                    {
                        output.Write(data,pos,ffEnd-pos+1);
                        pos=ffEnd+1;
                        continue;
                    }
                    pos=ffEnd-1;
                    break;
                }
                continue;
            }
            if(marker is not (0xE1 or 0xED or 0xFE))
            {
                output.WriteByte(0xFF);
                output.WriteByte(marker);
                output.Write(data,pos,length);
            }
            pos+=length;
        }
        throw Malformed();
    }
    private static void CopyOutlines(PdfDocument source,PdfDocument result,Dictionary<PdfPage,PdfPage> copies)
    {
        static PdfItem? Value(PdfItem? item)=>item is PdfSharp.Pdf.Advanced.PdfReference reference?reference.Value:item;var visited=new HashSet<object>(ReferenceEqualityComparer.Instance);
        static string? Key(PdfItem? item)=>item switch{PdfName name=>name.Value,PdfString text=>text.Value,PdfStringObject text=>text.Value,_=>null};Dictionary<string,PdfItem?>? names=null;
        PdfArray? Target(PdfItem? item)
        {
            item=Value(item);if(Key(item) is not {} key)return item as PdfArray;
            if(names is null)
            {
                names=new(StringComparer.Ordinal);var catalog=source.Internals.Catalog.Elements;var seen=new HashSet<object>(ReferenceEqualityComparer.Instance);
                if(Value(catalog["/Dests"]) is PdfDictionary dests)foreach(var name in dests.Elements.Keys)names.TryAdd(name,dests.Elements[name]);
                void Walk(PdfDictionary? node,int depth){if(node is null||depth>=64||!seen.Add(node))return;if(Value(node.Elements["/Names"]) is PdfArray pairs)for(var i=0;i+1<pairs.Elements.Count;i+=2)if(Key(Value(pairs.Elements[i])) is {} name)names.TryAdd(name,pairs.Elements[i+1]);if(Value(node.Elements["/Kids"]) is PdfArray kids)foreach(var kid in kids.Elements)Walk(Value(kid) as PdfDictionary,depth+1);}
                Walk(Value((Value(catalog["/Names"]) as PdfDictionary)?.Elements["/Dests"]) as PdfDictionary,0);
            }
            if(!names.TryGetValue(key,out var found)&&!names.TryGetValue(key.StartsWith('/')?key[1..]:"/"+key,out found))return null;
            var value=Value(found);return (value is PdfDictionary wrapper?Value(wrapper.Elements["/D"]):value) as PdfArray;
        }
        void Copy(PdfDictionary? item,PdfOutlineCollection into,int depth)
        {
            for(;item is not null&&depth<512&&visited.Add(item);item=Value(item.Elements["/Next"]) as PdfDictionary)
            {
                var action=Value(item.Elements["/A"]) as PdfDictionary;var target=Target(item.Elements["/Dest"])??(action?.Elements.GetName("/S")=="/GoTo"?Target(action.Elements["/D"]):null);var outline=new PdfOutline{Title=Value(item.Elements["/Title"]) is PdfString or PdfStringObject or PdfName?item.Elements.GetString("/Title"):"",Opened=Value(item.Elements["/Count"]) is PdfInteger{Value:>0}};into.Add(outline);
                double? At(int index)=>target!.Elements.Count>index&&Value(target.Elements[index]) is PdfInteger or PdfReal?target.Elements.GetReal(index):null;
                if(target is {Elements.Count:>0}&&Value(target.Elements[0]) is PdfPage page&&copies.TryGetValue(page,out var copy)){outline.DestinationPage=copy;if(target.Elements.Count>1&&Value(target.Elements[1]) is PdfName fit&&Enum.TryParse<PdfPageDestinationType>(fit.Value.TrimStart('/'),true,out var type)&&Enum.IsDefined(type)&&string.Equals(type.ToString(),fit.Value.TrimStart('/'),StringComparison.OrdinalIgnoreCase))
                {
                    outline.PageDestinationType=type;
                    if(type==PdfPageDestinationType.Xyz){outline.Left=At(2);outline.Top=At(3);outline.Zoom=At(4);}else if(type is PdfPageDestinationType.FitH or PdfPageDestinationType.FitBH)outline.Top=At(2);else if(type is PdfPageDestinationType.FitV or PdfPageDestinationType.FitBV)outline.Left=At(2);else if(type==PdfPageDestinationType.FitR){outline.Left=At(2);outline.Bottom=At(3)??0;outline.Right=At(4)??0;outline.Top=At(5);}
                }}
                Copy(Value(item.Elements["/First"]) as PdfDictionary,outline.Outlines,depth+1);
            }
        }
        var root=Value(source.Internals.Catalog.Elements["/Outlines"]) as PdfDictionary;if(Value(root?.Elements["/First"]) is PdfDictionary first&&visited.Add(root!)){Copy(first,result.Outlines,0);result.Internals.Catalog.Elements["/PageMode"]=Value(source.Internals.Catalog.Elements["/PageMode"]) as PdfName??new PdfName("/UseNone");}
    }
    // Page labels (i, ii, A-1…) number pages by position, and cleanup keeps every page in order, so the catalog's number tree is
    // copied as it is, as on macOS. LaTeX and most book PDFs carry labels, so refusing would leave them uncleanable.
    // Indirect nodes stay indirect and shared ones are copied once; anything that cannot be copied faithfully is refused.
    private static void CopyPageLabels(PdfDocument source,PdfDocument result)
    {
        if(!source.Internals.Catalog.Elements.ContainsKey("/PageLabels"))return;var copies=new Dictionary<PdfItem,PdfItem>(ReferenceEqualityComparer.Instance);var count=0;
        static InvalidDataException Refused()=>new("This PDF contains custom page labels. Metadata cleanup cannot safely preserve those features. No copy was exported.");
        PdfItem Copy(PdfItem? item,int depth)
        {
            var value=item is PdfSharp.Pdf.Advanced.PdfReference reference?reference.Value:item;if(value is null||depth>32||++count>100_000)throw Refused();
            if(copies.TryGetValue(value,out var copied))return copied;
            PdfItem Indirect(PdfObject copy){if(item is not PdfSharp.Pdf.Advanced.PdfReference)return copy;result.Internals.AddObject(copy);return copies[value]=copy.Reference!;}
            switch(value)
            {
                case PdfDictionary{Stream:null} dictionary:{var copy=new PdfDictionary(result);var link=Indirect(copy);foreach(var key in dictionary.Elements.Keys)copy.Elements[key]=Copy(dictionary.Elements[key],depth+1);return link;}
                case PdfArray array:{var copy=new PdfArray(result);var link=Indirect(copy);foreach(var element in array.Elements)copy.Elements.Add(Copy(element,depth+1));return link;}
                case PdfStringObject text:return new PdfString(text.Value,PdfStringEncoding.Unicode);
                case PdfIntegerObject number:return new PdfInteger(number.Value);
                case PdfNameObject name:return new PdfName(name.Value);
                case PdfName or PdfInteger or PdfLongInteger or PdfReal or PdfString or PdfBoolean or PdfNull:return value;
                default:throw Refused();
            }
        }
        result.Internals.Catalog.Elements["/PageLabels"]=Copy(source.Internals.Catalog.Elements["/PageLabels"],0);
    }
    public static string Zip(IReadOnlyList<string> inputs,string destination,IProgress<OperationProgress>? progress=null,CancellationToken token=default)
    {
        if(inputs.Count==0)throw new ArgumentException("Choose files to zip.");
        using var tx=new ExportTransaction(destination);var output=Path.Combine(tx.StagingDirectory,"Archive.zip");
        var usedNames=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var entries=0;long total=0;
        using(var zip=ZipFile.Open(output,ZipArchiveMode.Create))
        {
            void Add(string input,string name,int depth)
            {
                token.ThrowIfCancellationRequested();if(depth>64||++entries>10000||(File.GetAttributes(input)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Zip regular files and folders without links (10,000 item limit).");
                if(Directory.Exists(input)){zip.CreateEntry(name.TrimEnd('/')+"/");foreach(var child in Directory.EnumerateFileSystemEntries(input))Add(child,name+"/"+Path.GetFileName(child),depth+1);}
                else{total=checked(total+new FileInfo(input).Length);if(total>4L*1024*1024*1024)throw new InvalidDataException("Choose up to 4 GB of files.");using var source=File.OpenRead(input);using var target=zip.CreateEntry(name,CompressionLevel.Optimal).Open();var bytes=new byte[81920];int read;while((read=source.Read(bytes))>0){token.ThrowIfCancellationRequested();target.Write(bytes,0,read);}}
            }
            for(var i=0;i<inputs.Count;i++)
            {
                var input=Path.GetFullPath(inputs[i]).TrimEnd(Path.DirectorySeparatorChar);if(!File.Exists(input)&&!Directory.Exists(input))throw new FileNotFoundException("A selected item is missing.");
                // A destination inside a selected folder must never pack its own staging directory.
                if(Directory.Exists(input)&&Path.GetFullPath(destination).StartsWith(input+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||Directory.Exists(input)&&Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar).Equals(input,StringComparison.OrdinalIgnoreCase))throw new ArgumentException("Save the archive outside the folder being zipped.");
                var name=Path.GetFileName(input);var n=2;while(!usedNames.Add(name))name=Path.GetFileNameWithoutExtension(input)+$" {n++}"+Path.GetExtension(input);Add(input,name,0);progress?.Report(new((i+1d)/inputs.Count*.98,"Packing files…"));
            }
        }
        return tx.Publish([output],token)[0];
    }
    public static IReadOnlyList<string> Unzip(string input,string destination,IProgress<OperationProgress>? progress=null,CancellationToken token=default)
    {
        const long maxBytes=4L*1024*1024*1024;const int maxEntries=10000;
        using var zip=ZipFile.OpenRead(input);
        if(zip.Entries.Count>maxEntries)throw new InvalidDataException("Archive has too many entries (10,000 limit).");
        long total=0;var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var entry in zip.Entries)
        {
            total=checked(total+entry.Length);if(total>maxBytes)throw new InvalidDataException("Archive expands beyond 4 GB.");
            if(((entry.ExternalAttributes>>16)&0xF000)==0xA000||(entry.ExternalAttributes&0x400)!=0)throw new InvalidDataException("Archive contains a link.");
            if(!names.Add(entry.FullName.TrimEnd('/','\\')))throw new InvalidDataException("Archive contains duplicate names.");
        }
        using var tx=new ExportTransaction(destination);var folder=Path.Combine(tx.StagingDirectory,Path.GetFileNameWithoutExtension(input)+" Extracted");Directory.CreateDirectory(folder);
        var paths=zip.Entries.Select(e=>(Entry:e,Path:SafePaths.ArchiveEntry(folder,e.FullName.TrimEnd('/','\\')))).ToList();long copied=0;
        foreach(var pair in paths)
        {
            token.ThrowIfCancellationRequested();var entry=pair.Entry;
            if(entry.FullName.EndsWith('/')||entry.FullName.EndsWith('\\')){Directory.CreateDirectory(pair.Path);continue;}
            Directory.CreateDirectory(Path.GetDirectoryName(pair.Path)!);using var source=entry.Open();using var target=new FileStream(pair.Path,FileMode.CreateNew);
            var buffer=new byte[81920];long entryBytes=0;int count;
            while((count=source.Read(buffer))>0){token.ThrowIfCancellationRequested();entryBytes+=count;copied+=count;if(entryBytes>entry.Length||copied>maxBytes)throw new InvalidDataException("Archive size exceeds its declared limit.");target.Write(buffer,0,count);progress?.Report(new(total==0?null:(double)copied/total*.98,"Extracting files…"));}
        }
        return tx.Publish([folder],token);
    }
}
