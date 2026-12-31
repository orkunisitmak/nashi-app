using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
namespace Nashi.Core;

/// HTML to PDF the way the Mac does it: a real browser engine prints the page, so page scripts run and
/// script-drawn content such as e-invoice QR codes appears. Windows ships Microsoft Edge, which prints
/// headlessly with an isolated, throw-away profile. Like the Mac:
/// - only regular files inside the page's folder load. A loopback server bound to this one request
///   serves them; the http origin cannot load file:// URLs, so nothing else on disk can be embedded;
/// - every document gets its own isolated origin and scripts cannot fetch, so the page shows the files
///   beside it without its scripts reading them;
/// - every remote resource is blocked: all hosts resolve to nothing and every other connection,
///   including other loopback ports and WebRTC, goes to an unreachable proxy;
/// - no camera, microphone or location is granted, and no user cookies or extensions are used.
/// When no Chromium browser is installed the caller falls back to the office runtime.
public static class HtmlPdf
{
    public static string? Browser()
    {
        if(!OperatingSystem.IsWindows())return null;
        foreach(var root in new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)})
        {
            if(string.IsNullOrEmpty(root))continue;
            foreach(var relative in new[]{@"Microsoft\Edge\Application\msedge.exe",@"Google\Chrome\Application\chrome.exe"})
            {var path=Path.Combine(root,relative);if(File.Exists(path))return path;}
        }
        return null;
    }
    public static async Task PrintAsync(string browser,string input,string output,CancellationToken token)
    {
        var folder=Path.GetDirectoryName(Path.GetFullPath(input))!;var name=Path.GetFileName(input);
        // A page the server cannot serve would print the 404 page as a valid PDF, so the caller falls back instead.
        if(Resolve(folder,"/"+Uri.EscapeDataString(name)) is null)throw new InvalidDataException("The page cannot be served from its folder.");
        var profile=Path.Combine(Path.GetTempPath(),"Nashi-Print-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(profile);
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            var port=((IPEndPoint)listener.LocalEndpoint).Port;
            var request=new PageRequest(name);var serving=ServeAsync(listener,folder,request,stop.Token);
            var page=$"http://127.0.0.1:{port}/"+Uri.EscapeDataString(name);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                await ProcessRunner.RunAsync(browser,["--headless","--disable-gpu","--no-first-run","--no-default-browser-check","--disable-extensions","--disable-sync","--disable-background-networking","--disable-component-update","--disable-default-apps","--mute-audio",
                    "--user-data-dir="+profile,"--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1","--proxy-server=127.0.0.1:9","--proxy-bypass-list=<-loopback>;127.0.0.1:"+port,
                    "--force-webrtc-ip-handling-policy=disable_non_proxied_udp","--deny-permission-prompts","--virtual-time-budget=10000","--run-all-compositor-stages-before-draw",
                    "--no-pdf-header-footer","--print-to-pdf-no-header","--print-to-pdf="+output,page],timeout.Token);
            }
            catch(OperationCanceledException)when(!token.IsCancellationRequested){throw new TimeoutException("The page took too long to print.");}
            stop.Cancel();try{await serving;}catch(OperationCanceledException){}catch(ObjectDisposedException){}catch(SocketException){}
            if(!request.Delivered)throw new InvalidDataException("The browser could not load the page.");
            if(!File.Exists(output)||new FileInfo(output).Length<5)throw new InvalidDataException("The browser did not produce a PDF.");
            using(var check=File.OpenRead(output)){var head=new byte[5];if(await check.ReadAsync(head,token)<5||Encoding.ASCII.GetString(head)!="%PDF-")throw new InvalidDataException("The browser did not produce a PDF.");}
        }
        finally
        {
            stop.Cancel();listener.Stop();
            for(var attempt=0;attempt<5&&Directory.Exists(profile);attempt++){try{Directory.Delete(profile,true);}catch(IOException){await Task.Delay(200,CancellationToken.None);}catch(UnauthorizedAccessException){await Task.Delay(200,CancellationToken.None);}}
        }
    }
    /// Notes whether the page itself was sent, so a browser error page (a 404, a dropped connection) is not printed as the page.
    private sealed class PageRequest(string name)
    {
        private volatile bool delivered;public bool Delivered=>delivered;
        public void Sent(string target)
        {
            string path;try{path=Uri.UnescapeDataString(target.Split('?','#')[0]);}catch(UriFormatException){return;}
            if(string.Equals(path,"/"+name,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal))delivered=true;
        }
    }
    private static async Task ServeAsync(TcpListener listener,string folder,PageRequest page,CancellationToken token)
    {
        var clients=new List<Task>();
        while(!token.IsCancellationRequested)
        {
            TcpClient client;
            try{client=await listener.AcceptTcpClientAsync(token);}catch(OperationCanceledException){break;}catch(ObjectDisposedException){break;}catch(SocketException){break;}
            clients.Add(Task.Run(async()=>{using(client){try{await RespondAsync(client.GetStream(),folder,page,token);}catch(IOException){}catch(UnauthorizedAccessException){}catch(OperationCanceledException){}catch(SocketException){}}},CancellationToken.None));
        }
        await Task.WhenAll(clients);
    }
    private static async Task RespondAsync(NetworkStream stream,string folder,PageRequest page,CancellationToken token)
    {
        // A request line and its headers are small: a client that sends too much, or stalls, is dropped.
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);limit.CancelAfter(TimeSpan.FromSeconds(15));
        using var reader=new StreamReader(stream,Encoding.ASCII,false,1024,leaveOpen:true);
        var request=await ReadLineAsync(reader,limit.Token);if(request is null)return;
        for(var count=0;;count++){var line=await ReadLineAsync(reader,limit.Token);if(line is null||count>=100)return;if(line.Length==0)break;}
        var parts=request.Split(' ');
        var file=parts.Length==3&&(parts[0] is "GET" or "HEAD")?Resolve(folder,parts[1]):null;
        if(file is null){await WriteAsync(stream,"404 Not Found","text/plain",null,token);return;}
        // Files are streamed, so large page assets never sit in memory whole.
        await using var body=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,81920,FileOptions.Asynchronous|FileOptions.SequentialScan);
        await WriteAsync(stream,"200 OK",ContentType(file),body,token,parts[0]=="HEAD");
        if(parts[0]=="GET")page.Sent(parts[1]);
    }
    private const int MaxHeaderLine=8192;
    /// One CRLF- or LF-terminated line, or null when the connection ends first or the line is too long.
    private static async Task<string?> ReadLineAsync(StreamReader reader,CancellationToken token)
    {
        var line=new StringBuilder();var one=new char[1];
        while(true)
        {
            if(await reader.ReadAsync(one.AsMemory(),token)==0)return null;
            if(one[0]=='\n')return line.ToString().TrimEnd('\r');
            if(line.Length>=MaxHeaderLine)return null;
            line.Append(one[0]);
        }
    }
    /// A request path maps only to an existing regular file inside the page's folder: no traversal, links or devices.
    /// Symbolic links and junctions are refused; other reparse points, such as OneDrive placeholders, are ordinary files.
    internal static string? Resolve(string folder,string target)
    {
        var path=target.Split('?','#')[0];if(!path.StartsWith('/'))return null;
        string decoded;try{decoded=Uri.UnescapeDataString(path[1..]);}catch(UriFormatException){return null;}
        if(decoded.Length==0||decoded.Contains('\0')||decoded.Contains(':')||decoded.StartsWith('/')||decoded.StartsWith('\\'))return null;
        var root=Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        string full;try{full=Path.GetFullPath(Path.Combine(root,decoded.Replace('/',Path.DirectorySeparatorChar)));}catch(ArgumentException){return null;}catch(NotSupportedException){return null;}catch(PathTooLongException){return null;}
        if(!full.StartsWith(root,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal))return null;
        try
        {
            var info=new FileInfo(full);if(!info.Exists||(info.Attributes&(FileAttributes.Device|FileAttributes.Directory))!=0||SafePaths.IsLink(full)||info.Length>200_000_000)return null;
            for(var parent=info.Directory;parent is not null&&parent.FullName.Length>=root.Length-1;parent=parent.Parent)if(SafePaths.IsLink(parent.FullName))return null;
        }
        catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}
        return full;
    }
    /// The response head. Like the Mac, every document gets its own opaque origin, so a script cannot read
    /// a frame, style sheet or image that shows a file beside the page, and scripts cannot fetch at all.
    /// Module scripts and fonts beside the page load with CORS from that opaque origin, so only they allow it.
    internal static string Head(string status,string type,long length,string? file)
    {
        var shared=Path.GetExtension(file??"").ToLowerInvariant() is ".js" or ".mjs" or ".woff" or ".woff2" or ".ttf" or ".otf";
        return $"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {length}\r\nContent-Security-Policy: sandbox allow-scripts; connect-src 'none'\r\n{(shared?"Access-Control-Allow-Origin: *\r\n":"")}Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n";
    }
    private static async Task WriteAsync(NetworkStream stream,string status,string type,FileStream? body,CancellationToken token,bool headOnly=false)
    {
        var length=body?.Length??0;
        var head=Encoding.ASCII.GetBytes(Head(status,type,length,body?.Name));
        await stream.WriteAsync(head,token);
        if(body is not null&&!headOnly)
        {
            // Exactly the announced length is sent, even if the file grows while it is being served.
            var buffer=new byte[81920];var left=length;
            while(left>0){var read=await body.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,left)),token);if(read==0)break;await stream.WriteAsync(buffer.AsMemory(0,read),token);left-=read;}
        }
        await stream.FlushAsync(token);
    }
    /// Like the Mac, a page that declares no encoding is announced as UTF-8 when all of it is valid UTF-8. Over HTTP the
    /// browser would otherwise read it in a legacy encoding and print "Şişli" garbled. Other pages keep the browser's choice.
    internal static bool IsUndeclaredUtf8(string file)
    {
        using var page=File.OpenRead(file);var bytes=new byte[81920];var read=page.ReadAtLeast(bytes,1024,false);
        if(Regex.IsMatch(Encoding.Latin1.GetString(bytes,0,Math.Min(read,1024)),"<meta[^>]*charset",RegexOptions.IgnoreCase))return false;
        var decoder=new UTF8Encoding(false,true).GetDecoder();var text=new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        try{while(read>0){decoder.GetChars(bytes,0,read,text,0,false);read=page.Read(bytes);}decoder.GetChars(bytes,0,0,text,0,true);return true;}
        catch(DecoderFallbackException){return false;}
    }
    private static string ContentType(string file)=>Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".html" or ".htm"=>IsUndeclaredUtf8(file)?"text/html; charset=utf-8":"text/html",".xhtml"=>"application/xhtml+xml",".css"=>"text/css",".js" or ".mjs"=>"text/javascript",".json"=>"application/json",".svg"=>"image/svg+xml",
        ".png"=>"image/png",".jpg" or ".jpeg"=>"image/jpeg",".gif"=>"image/gif",".webp"=>"image/webp",".avif"=>"image/avif",".bmp"=>"image/bmp",".ico"=>"image/x-icon",
        ".woff"=>"font/woff",".woff2"=>"font/woff2",".ttf"=>"font/ttf",".otf"=>"font/otf",".txt"=>"text/plain; charset=utf-8",".xml"=>"application/xml",_=>"application/octet-stream"
    };
}
