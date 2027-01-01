using System.Net;
using Nashi.Core;
internal static class DownloadChecks
{
    private sealed class Handler(Func<HttpRequestMessage,int,HttpResponseMessage> respond):HttpMessageHandler
    {
        public int Calls;protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){token.ThrowIfCancellationRequested();return Task.FromResult(respond(request,++Calls));}
    }
    private sealed class Stalled:Stream
    {
        public override bool CanRead=>true;public override bool CanWrite=>false;public override bool CanSeek=>false;public override long Length=>throw new NotSupportedException();public override long Position{get=>0;set=>throw new NotSupportedException();}
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default){await Task.Delay(Timeout.Infinite,token);return 0;}
        public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();public override void Flush(){}public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();public override void SetLength(long length)=>throw new NotSupportedException();public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    }
    // A stream that pauses briefly between reads, simulating a download that stalls
    // but resumes well within the 120-second production idle timeout.
    private sealed class SlowStream:Stream
    {
        private readonly byte[] data;private int offset;
        public SlowStream(byte[] data){this.data=data;}
        public override bool CanRead=>true;public override bool CanWrite=>false;public override bool CanSeek=>false;
        public override long Length=>data.Length;public override long Position{get=>offset;set=>throw new NotSupportedException();}
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default){await Task.Delay(100,token);var count=System.Math.Min(buffer.Length,data.Length-offset);if(count>0){data.AsSpan(offset,count).CopyTo(buffer.Span);offset+=count;}return count;}
        public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();public override void Flush(){}public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();public override void SetLength(long length)=>throw new NotSupportedException();public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    }
    // A proxy with fixed answers, so the guard decision does not depend on this machine's proxy settings.
    private sealed class FixedProxy(bool bypassed,Func<Uri,Uri?> proxy):IWebProxy
    {
        public ICredentials? Credentials{get;set;}public Uri? GetProxy(Uri destination)=>proxy(destination);public bool IsBypassed(Uri host)=>bypassed;
    }
    public static async Task Run(Action<bool,string> check,string root)
    {
        // A real listener on loopback: the refusal must happen before the request reaches it, not because the port is closed.
        var listener=new System.Net.Sockets.TcpListener(IPAddress.Loopback,0);listener.Start();
        try
        {
            var port=((IPEndPoint)listener.LocalEndpoint).Port;
            using var handler=WebDownload.PublicOnlyHandler();handler.UseProxy=false;using var client=new HttpClient(handler);
            try{await client.GetAsync($"http://localhost:{port}/");check(false,"A name that resolves to this computer was reached");}
            catch(HttpRequestException error){check(!listener.Pending()&&error.ToString().Contains("private network"),"A name that resolves to this computer is refused before the connection is made");}
        }
        finally{listener.Stop();}
        // An internationalized name is connected in its punycode form; it must get the same check, not pass as a proxy connection.
        var unicodeListener=new System.Net.Sockets.TcpListener(IPAddress.Loopback,0);unicodeListener.Start();
        try
        {
            var port=((IPEndPoint)unicodeListener.LocalEndpoint).Port;var asked="";
            using var handler=WebDownload.PublicOnlyHandler((name,_)=>{asked=name;return Task.FromResult(new[]{IPAddress.Loopback});});handler.UseProxy=false;using var client=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(10)};
            try{await client.GetAsync($"http://bücher.example:{port}/");check(false,"A Unicode name that resolves to this computer was reached");}
            catch(HttpRequestException error){check(asked=="xn--bcher-kva.example"&&!unicodeListener.Pending()&&error.ToString().Contains("private network"),"A Unicode name that resolves to this computer is refused before the connection is made");}
        }
        finally{unicodeListener.Stop();}
        // The yt-dlp guard is decided from the proxy a request would really use, not from IsBypassed.
        var link=new Uri("https://media.example/watch?v=1");
        void Guarded(IWebProxy? proxy,bool expected,string message){using var guard=PublicOnlyProxy.ForRequest(link,proxy);check(guard is not null==expected,message);}
        Guarded(null,true,"No proxy at all left yt-dlp without the guard");
        Guarded(new FixedProxy(false,_=>null),true,"A system proxy that reports no bypass but has no proxy for the link left yt-dlp without the guard");
        Guarded(new FixedProxy(false,uri=>uri),true,"A proxy answering with the link itself left yt-dlp without the guard");
        Guarded(new FixedProxy(true,_=>new Uri("http://proxy.example:8080")),true,"A bypassed link left yt-dlp without the guard");
        Guarded(new FixedProxy(false,_=>throw new InvalidOperationException("no proxy settings")),true,"A failed proxy lookup left yt-dlp without the guard");
        Guarded(new WebProxy("http://proxy.example:8080"){BypassList=[@"media\.example"]},true,"A link on the proxy's bypass list left yt-dlp without the guard");
        Guarded(new FixedProxy(false,_=>new Uri("http://proxy.example:8080")),false,"The guard replaced a proxy the user really uses");
        Guarded(new WebProxy("http://proxy.example:8080"),false,"The guard replaced a configured proxy");
        // The proxy used for yt-dlp: private targets get 403 before any connection; allowed targets are piped through.
        async Task<string> ProxyRequest(PublicOnlyProxy proxy,string request)
        {
            using var tcp=new System.Net.Sockets.TcpClient();await tcp.ConnectAsync(IPAddress.Loopback,int.Parse(proxy.Url[(proxy.Url.LastIndexOf(':')+1)..]));
            var stream=tcp.GetStream();await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(request));
            // The status line can arrive in pieces: read until it is complete.
            var buffer=new byte[512];var length=0;
            while(length<buffer.Length&&buffer.AsSpan(0,length).IndexOf("\r\n"u8)<0){var read=await stream.ReadAsync(buffer.AsMemory(length));if(read==0)break;length+=read;}
            return System.Text.Encoding.ASCII.GetString(buffer,0,length);
        }
        var secret=new System.Net.Sockets.TcpListener(IPAddress.Loopback,0);secret.Start();
        try
        {
            var secretPort=((IPEndPoint)secret.LocalEndpoint).Port;
            using(var strict=new PublicOnlyProxy())
            {
                foreach(var target in new[]{"localhost","127.0.0.1","10.0.0.5","192.168.1.9","169.254.169.254","198.18.0.1","198.19.255.1","[::1]"})
                {
                    var answer=await ProxyRequest(strict,$"CONNECT {target}:{secretPort} HTTP/1.1\r\nHost: {target}\r\n\r\n");
                    check(answer.StartsWith("HTTP/1.1 403"),"Proxy let CONNECT reach "+target);
                }
                check((await ProxyRequest(strict,$"GET http://localhost:{secretPort}/x HTTP/1.1\r\nHost: localhost\r\n\r\n")).StartsWith("HTTP/1.1 403"),"Proxy let a plain HTTP request reach localhost");
                check((await ProxyRequest(strict,"CONNECT\r\n\r\n")).StartsWith("HTTP/1.1 400"),"Proxy accepted a malformed request");
                check(!secret.Pending(),"A refused request still reached the local service");
            }
            using var open=new PublicOnlyProxy(_=>true);
            var accept=secret.AcceptTcpClientAsync();
            var connected=await ProxyRequest(open,$"CONNECT 127.0.0.1:{secretPort} HTTP/1.1\r\nHost: x\r\n\r\n");
            check(connected.StartsWith("HTTP/1.1 200")&&await Task.WhenAny(accept,Task.Delay(3000))==accept,"Proxy did not connect an allowed target");
        }
        finally{secret.Stop();}
        foreach(var name in new[]{"http://127.1/a","http://2130706433/a","http://0x7f.1/a","http://167772161/a","http://198.18.0.1/a","http://198.19.255.1/a"})try{WebDownload.Validate(name);check(false,"Short or numeric loopback form accepted: "+name);}catch(ArgumentException){check(true,"Short and numeric IPv4 forms of private addresses are refused");}
        check(WebDownload.IsPrivate(IPAddress.Parse("198.18.0.1"))&&WebDownload.IsPrivate(IPAddress.Parse("198.19.255.255"))&&!WebDownload.IsPrivate(IPAddress.Parse("198.17.255.255"))&&!WebDownload.IsPrivate(IPAddress.Parse("198.20.0.1")),"The 198.18.0.0/15 benchmarking range is private and its neighbours are not");
        foreach(var ip in new[]{"0.0.0.1","192.0.0.1","192.0.2.1","192.88.99.1","198.51.100.1","203.0.113.1","224.0.0.1","240.0.0.1","255.255.255.255","::ffff:127.0.0.1","::ffff:169.254.169.254","2001::1","2001:0db8::1","2002:7f00:1::1","3fff::1","ff02::1","fc00::1","fe80::1"})
            check(WebDownload.IsPrivate(IPAddress.Parse(ip)),"Non-public address was treated as public: "+ip);
        foreach(var ip in new[]{"1.1.1.1","93.184.216.34","192.0.1.1","2001:4860:4860::8888","2606:4700:4700::1111"})
            check(!WebDownload.IsPrivate(IPAddress.Parse(ip)),"Public address was refused as private: "+ip);
        foreach(var name in new[]{"http://localhost./a","http://app.localhost./a","http://printer.local./a","http://api.internal/a","http://api.internal./a","http://nas.home/a","http://service.test/a","http://sink.invalid/a"})try{WebDownload.Validate(name);check(false,"Local or reserved name accepted: "+name);}catch(ArgumentException){check(true,"Local and reserved names are refused");}
        check(WebDownload.Validate("https://example.com/media").Host=="example.com","A valid public URL was refused");
        var culture=System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            foreach(var name in new[]{"en-US","tr-TR","de-DE"})
            {
                System.Globalization.CultureInfo.CurrentCulture=new(name);
                check(WebDownload.ProgressFraction("NASHI:524288:1048576.0")==.5&&WebDownload.ProgressFraction("NASHI:1048576:1048576.0")==.98,$"yt-dlp progress parsed differently under {name}");
            }
            check(WebDownload.ProgressFraction("NASHI:12:NA") is null&&WebDownload.ProgressFraction("NASHI:1:0") is null&&WebDownload.ProgressFraction("[download] 5%") is null&&WebDownload.ProgressFraction("NASHI:NaN:1048576.0") is null&&WebDownload.ProgressFraction("NASHI:5:NaN") is null&&WebDownload.ProgressFraction("NASHI:5:Infinity") is null,"Unusable yt-dlp progress lines must be ignored");
        }
        finally{System.Globalization.CultureInfo.CurrentCulture=culture;}
        // YouTube rejects old yt-dlp releases, so web downloads require at least the pinned one.
        check(Toolchain.CompareVersions("2026.07.04",Toolchain.PinnedYtDlpVersion)<0&&Toolchain.CompareVersions(Toolchain.PinnedYtDlpVersion,Toolchain.PinnedYtDlpVersion)==0&&Toolchain.CompareVersions("2026.10.26.232113","2026.10.26")>0&&Toolchain.CompareVersions("2027.01.02","2026.12.31")>0,"yt-dlp release dates compared out of order");
        check(WebDownload.FriendlyError("ERROR: unable to download video data: HTTP Error 403: Forbidden")=="The site did not allow this download. The link may have expired or need a login."&&WebDownload.FriendlyError("ERROR: Sign in to confirm you're not a bot")=="This link requires a login or is restricted. Try a public share link; Nashi does not read your browser sessions.","yt-dlp failures were summarized differently from the Mac");
        var details=WebDownload.Details("[youtube] abc: Downloading webpage\nNASHI:1:2\nERROR: unable to download https://rr1.googlevideo.com/videoplayback?sig=secret: HTTP Error 403");
        check(details.StartsWith("ERROR:",StringComparison.Ordinal)&&!details.Contains("sig=secret",StringComparison.Ordinal)&&!details.Contains("NASHI:",StringComparison.Ordinal),"yt-dlp details kept signed links or progress lines");
        // "Video" on a link with only audio keeps the audio file unless a height limit was chosen, as 0.7.20 did.
        MediaStream Stream(string kind,string codec,int? height=null,bool cover=false)=>new(0,kind,codec,height is null?null:height*16/9,height,cover);
        MediaInfo Probe(params MediaStream[] streams)=>new(3,1000,streams);
        check(WebDownload.VideoStep(Probe(Stream("audio","mp3")),null)=="keep"&&WebDownload.VideoStep(Probe(Stream("audio","opus")),null)=="keep"&&WebDownload.VideoStep(Probe(Stream("video","mjpeg",600,true),Stream("audio","mp3")),null)=="keep","An audio-only link failed or was converted when downloaded as video");
        try{WebDownload.VideoStep(Probe(Stream("audio","mp3")),720);check(false,"A height limit was accepted for a download without video");}catch(InvalidDataException error){check(error.Message=="The downloaded file contains no video.","Height-limited download without video reported a different error");}
        check(WebDownload.VideoStep(Probe(Stream("video","h264",1080),Stream("audio","aac")),720)=="resize"&&WebDownload.VideoStep(Probe(Stream("video","h264",1080),Stream("audio","opus")),null)=="audio"&&WebDownload.VideoStep(Probe(Stream("video","h264",720),Stream("audio","opus")),720)=="audio"&&WebDownload.VideoStep(Probe(Stream("video","h264",720),Stream("audio","AAC")),720)=="keep"&&WebDownload.VideoStep(Probe(Stream("video","vp9",2160)),null)=="keep","Downloaded video was resized or re-encoded differently");
        var remux=WebDownload.VideoRemux.Split('/');
        check(remux[^1]=="mp4"&&new[]{"mp3","m4a","opus","ogg","flac","wav","aac"}.All(e=>remux.Contains(e+">"+e))&&remux[..^1].All(rule=>rule.Split('>') is [var from,var to]&&from==to&&from is not ("mp4" or "webm" or "mkv" or "mov" or "flv" or "avi")),"Video downloads would remux audio files into MP4 or leave a video container as it is");
        // HTML printing serves only regular files inside the page's folder.
        var htmlRoot=Path.Combine(root,"Html printing");var site=Path.Combine(htmlRoot,"Html site");Directory.CreateDirectory(Path.Combine(site,"assets"));File.WriteAllText(Path.Combine(site,"assets","style.css"),"p{color:#123}");File.WriteAllText(Path.Combine(htmlRoot,"Outside.txt"),"private");
        var folderLink=Path.Combine(site,"Folder link");var fileLink=Path.Combine(site,"File link.css");
        try
        {
            check(HtmlPdf.Resolve(site,"/assets/style.css?v=1")==Path.GetFullPath(Path.Combine(site,"assets","style.css"))&&HtmlPdf.Resolve(site,"/../Outside.txt") is null&&HtmlPdf.Resolve(site,"/%2e%2e/Outside.txt") is null&&HtmlPdf.Resolve(site,"/assets") is null&&HtmlPdf.Resolve(site,"/C:/Windows/win.ini") is null&&HtmlPdf.Resolve(site,"assets/style.css") is null,"HTML printing served a file outside the page's folder");
            // Only links are refused (OneDrive placeholders are reparse points too, but no links): files in real subfolders
            // still load, a folder link (a junction on Windows) or file link inside the page's folder does not, and a page
            // that cannot be served is refused before the browser starts, so its 404 page is never saved as the PDF.
            var linked=Path.Combine(htmlRoot,"Linked");Directory.CreateDirectory(linked);File.WriteAllText(Path.Combine(linked,"Linked.css"),"p{color:#456}");File.WriteAllText(Path.Combine(linked,"Linked page.html"),"<p>Linked</p>");
            Directory.CreateDirectory(Path.Combine(site,"assets","nested"));File.WriteAllText(Path.Combine(site,"assets","nested","deep.css"),"p{}");File.WriteAllText(Path.Combine(site,"Page.html"),"<p>Page</p>");
            if(OperatingSystem.IsWindows())
            {
                using var mklink=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",$"/c mklink /J \"{folderLink}\" \"{linked}\""){CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true});
                var finished=mklink is not null&&mklink.WaitForExit(5000);if(mklink is not null&&!finished)mklink.Kill(true);
                check(finished,"mklink did not create the HTML printing folder link within 5 seconds");
                check(mklink!.ExitCode==0,"mklink could not create the HTML printing folder link: "+mklink.StandardError.ReadToEnd().Trim());
            }
            else Directory.CreateSymbolicLink(folderLink,linked);
            check(Directory.Exists(folderLink)&&SafePaths.IsLink(folderLink),"The HTML printing check could not create a folder link");
            check(HtmlPdf.Resolve(site,"/Page.html")==Path.GetFullPath(Path.Combine(site,"Page.html"))&&HtmlPdf.Resolve(site,"/assets/nested/deep.css")==Path.GetFullPath(Path.Combine(site,"assets","nested","deep.css")),"HTML printing refused a regular file in the page's folder");
            check(HtmlPdf.Resolve(site,"/Folder%20link/Linked.css") is null&&HtmlPdf.Resolve(site,"/Folder link/Linked.css") is null,"HTML printing served a file through a folder link");
            var fileLinked=true;
            try{File.CreateSymbolicLink(fileLink,Path.Combine(linked,"Linked.css"));}catch(Exception e)when(OperatingSystem.IsWindows()&&e is UnauthorizedAccessException or IOException){fileLinked=false;Console.Error.WriteLine("Skipping the HTML printing file link check: this account cannot create symbolic links.");}
            if(fileLinked)check(HtmlPdf.Resolve(site,"/File%20link.css") is null,"HTML printing served a file link");
            foreach(var unservable in new[]{Path.Combine(folderLink,"Linked page.html"),Path.Combine(site,"Missing page.html")})
            {
                // No browser exists at this path, so only the check before starting one can answer InvalidDataException.
                var unprinted=Path.Combine(htmlRoot,"Unservable.pdf");string? refusal=null;
                try{await HtmlPdf.PrintAsync(Path.Combine(htmlRoot,"No browser.exe"),unservable,unprinted,CancellationToken.None);}catch(Exception error){refusal=error.GetType().Name;}
                check(refusal==nameof(InvalidDataException)&&!File.Exists(unprinted),"HTML printing started the browser for a page it cannot serve ("+Path.GetFileName(unservable)+": "+(refusal??"no error")+")");
            }
            // Like the Mac: every response isolates its document, and only module scripts and fonts load across that isolation.
            const string isolated="Content-Security-Policy: sandbox allow-scripts; connect-src 'none'\r\n";
            check(new string?[]{"Page.html","Page.xhtml","Notes.txt","photo.png","style.css",null}.All(name=>{var head=HtmlPdf.Head("200 OK","text/html",1,name);return head.Contains(isolated,StringComparison.Ordinal)&&!head.Contains("Access-Control-Allow-Origin",StringComparison.Ordinal)&&head.EndsWith("\r\n\r\n",StringComparison.Ordinal);})
                &&new[]{"main.js","Helper.MJS","face.woff2","face.ttf"}.All(name=>HtmlPdf.Head("200 OK","text/javascript",1,name).Contains(isolated+"Access-Control-Allow-Origin: *\r\n",StringComparison.Ordinal)),"HTML printing did not isolate a page from the files beside it");
            // Like the Mac: only a page that declares no encoding and is valid UTF-8 to its last byte is announced as UTF-8.
            bool Undeclared(byte[] html){var page=Path.Combine(site,"Encoding.html");File.WriteAllBytes(page,html);return HtmlPdf.IsUndeclaredUtf8(page);}
            var turkish="<p>Merhaba Şişli</p>"u8.ToArray();var lengthy=System.Text.Encoding.UTF8.GetBytes("<p>abc"+string.Concat(Enumerable.Repeat("aşk",60000)));
            check(Undeclared(turkish)&&Undeclared(lengthy)&&!Undeclared([..lengthy,0xFE])&&!Undeclared([..turkish,0xC5])&&!Undeclared([0x3C,0x70,0x3E,0xDE,0x69,0xFE,0x6C,0x69])&&!Undeclared([.."<META http-equiv=Content-Type content=\"text/html; charset=windows-1254\">"u8,..turkish]),"HTML printing announced the wrong page encoding");
            if(HtmlPdf.Browser() is {} browser)
            {
                async Task<string?> Print(string name,string html)
                {
                    var page=Path.Combine(site,name+".html");File.WriteAllText(page,html);
                    var printed=Path.Combine(htmlRoot,name+".pdf");string? failure=null;
                    try{await HtmlPdf.PrintAsync(browser,page,printed,CancellationToken.None);}catch(Exception error)when(error is IOException or InvalidDataException or TimeoutException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or InvalidOperationException){failure=error.GetType().Name+": "+error.Message;}
                    check(failure is null,"The browser could not print the HTML page: "+failure);
                    if(failure is not null)return null;
                    using var pdf=UglyToad.PdfPig.PdfDocument.Open(printed);return string.Concat(pdf.GetPages().Select(p=>p.Text));
                }
                // Like the Mac WebKit print: scripts run (an e-invoice QR is drawn by script) and remote resources are blocked without hanging.
                var text=await Print("Invoice","<!doctype html><html><head><meta charset=\"utf-8\"><link rel=\"stylesheet\" href=\"assets/style.css\"></head><body><p>Fatura çğış</p><canvas id=\"qr\" width=\"120\" height=\"120\"></canvas><img src=\"https://example.invalid/remote.png\"><script>document.getElementById('qr').getContext('2d').fillRect(10,10,100,100);document.body.insertAdjacentHTML('beforeend','<p>Script ran</p>');</script></body></html>");
                if(text is not null)check(text.Contains("Script ran",StringComparison.Ordinal)&&text.Contains("Fatura",StringComparison.Ordinal),"The browser print did not run page scripts");
                text=await Print("Undeclared","<!doctype html><html><head><title>Undeclared</title></head><body><p>Merhaba Şişli</p></body></html>");
                if(text is not null)check(text.Contains("Şişli",StringComparison.Ordinal),"HTML printing garbled a UTF-8 page that declares no encoding: "+text);
                // Like the Mac: the page still uses the style sheet, image, module script and font beside it, and its scripts read none of the files there.
                File.WriteAllText(Path.Combine(site,"Notes.txt"),"SiblingNotesMarker");File.WriteAllBytes(Path.Combine(site,"assets","photo.png"),Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
                File.WriteAllText(Path.Combine(site,"helper.js"),"export const label='ModuleRan';");File.WriteAllText(Path.Combine(site,"main.js"),"import{label}from'./helper.js';report(label);");
                var font=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts),"arial.ttf");if(File.Exists(font))File.Copy(font,Path.Combine(site,"assets","face.ttf"));else font=null;
                // A failed load must not pass for a blocked read, so each check first shows the file arrived.
                text=await Print("Reader","<!doctype html><html><head><meta charset=\"utf-8\"><link id=\"sheet\" rel=\"stylesheet\" href=\"assets/style.css\"><style>@font-face{font-family:Local;src:url('assets/face.ttf')}</style></head><body><p id=\"styled\">Reader page</p><pre id=\"report\"></pre><iframe id=\"frame\" src=\"Notes.txt\" style=\"display:none\"></iframe><img id=\"photo\" src=\"assets/photo.png\" style=\"display:none\"><script>"
                    +"const report=line=>{document.getElementById('report').textContent+=line+'\\n'};const blocked=(name,read)=>{try{report(name+'Read'+read())}catch(error){report(name+error.name)}};"
                    +"fetch('Notes.txt').then(response=>response.text()).then(text=>report('FetchRead'+text),()=>report('FetchBlocked'));const request=new XMLHttpRequest();request.open('GET','Notes.txt',false);try{request.send();report('RequestRead'+request.responseText)}catch{report('RequestBlocked')}"
                    +"addEventListener('load',()=>{let frame=null;try{frame=document.getElementById('frame').contentDocument}catch{}report('Frame'+(frame===null?'Unreachable':'Read'+frame.body.innerText));"
                    +"const sheet=document.getElementById('sheet').sheet;report('Sheet'+(sheet?'Loaded':'Missing'));if(sheet)blocked('Sheet',()=>sheet.cssRules[0].selectorText);report('Color'+getComputedStyle(document.getElementById('styled')).color.replaceAll(' ',''));"
                    +"const photo=document.getElementById('photo');report('Photo'+(photo.naturalWidth>0?'Loaded':'Missing'));const context=document.createElement('canvas').getContext('2d');context.drawImage(photo,0,0);blocked('Pixel',()=>context.getImageData(0,0,1,1).data.join(','));"
                    +"document.fonts.load('16px Local').then(faces=>report('Font'+(faces.length>0?'Loaded':'Missing')),()=>report('FontMissing'))});</script><script type=\"module\" src=\"main.js\"></script></body></html>");
                if(text is not null)
                {
                    check(!text.Contains("SiblingNotesMarker",StringComparison.Ordinal)&&text.Contains("FetchBlocked",StringComparison.Ordinal)&&text.Contains("RequestBlocked",StringComparison.Ordinal)&&text.Contains("FrameUnreachable",StringComparison.Ordinal)&&text.Contains("SheetSecurityError",StringComparison.Ordinal)&&text.Contains("PixelSecurityError",StringComparison.Ordinal),"A page script read a file beside the printed page: "+text);
                    check(text.Contains("SheetLoaded",StringComparison.Ordinal)&&text.Contains("Colorrgb(17,34,51)",StringComparison.Ordinal)&&text.Contains("PhotoLoaded",StringComparison.Ordinal)&&text.Contains("ModuleRan",StringComparison.Ordinal)&&(font is null||text.Contains("FontLoaded",StringComparison.Ordinal)),"The printed page lost a style sheet, image, module script or font beside it: "+text);
                }
            }
        }
        finally
        {
            // The links go first, on their own: a recursive delete treats a junction as a volume mount point and fails
            // with "The parameter is incorrect", which would also hide the check that failed above.
            if(Directory.Exists(folderLink))Directory.Delete(folderLink);
            File.Delete(fileLink);
            Directory.Delete(htmlRoot,true);
        }
        // Like the Mac: servers also send image/jpg, image/pjpeg or upper-case types for JPEG photos.
        try
        {
            foreach(var name in new[]{"en-US","tr-TR"})
            {
                System.Globalization.CultureInfo.CurrentCulture=new(name);
                check(WebPhotos.ImageExtension("image/pjpeg")=="jpg"&&WebPhotos.ImageExtension("image/jpg")=="jpg"&&WebPhotos.ImageExtension("IMAGE/JPEG")=="jpg",$"A photo served with an alias or upper-case content type was refused under {name}");
            }
        }
        finally{System.Globalization.CultureInfo.CurrentCulture=culture;}
        check(WebPhotos.ImageExtension("image/png")=="png"&&WebPhotos.ImageExtension("binary/octet-stream") is null&&WebPhotos.ImageExtension("application/octet-stream") is null&&WebPhotos.ImageExtension("text/html") is null,"A non-image response was saved as an image");
        var uri=new Uri("https://download.example/fixture");var output=Path.Combine(root,"Download.bin");var bytes=new byte[]{1,2,3};
        HttpResponseMessage Response(HttpRequestMessage request,HttpContent? content=null)=>new(HttpStatusCode.OK){RequestMessage=request,Content=content??new ByteArrayContent(bytes)};
        using(var handler=new Handler((request,n)=>n==1?throw new HttpRequestException("Transient connection failure"):Response(request))){await VerifiedDownload.FetchForTest(uri,output,10,null,CancellationToken.None,handler,TimeSpan.FromSeconds(1));check(handler.Calls==2&&File.ReadAllBytes(output).SequenceEqual(bytes),"Interrupted download did not retry safely");File.Delete(output);}
        using(var handler=new Handler((request,n)=>Response(request,new ByteArrayContent(new byte[11])))){try{await VerifiedDownload.FetchForTest(uri,output,10,null,CancellationToken.None,handler,TimeSpan.FromSeconds(1));throw new Exception("Oversized download accepted");}catch(InvalidDataException){check(handler.Calls==1&&!File.Exists(output),"Oversized download retried or left a partial file");}}
        using(var handler=new Handler((request,n)=>Response(new HttpRequestMessage(HttpMethod.Get,"http://download.example/unsafe")))){try{await VerifiedDownload.FetchForTest(uri,output,10,null,CancellationToken.None,handler,TimeSpan.FromSeconds(1));throw new Exception("HTTP redirect accepted");}catch(InvalidDataException){check(handler.Calls==1&&!File.Exists(output),"Unsafe redirect retried or wrote a file");}}
        using(var handler=new Handler((request,n)=>Response(request,n==1?new StreamContent(new Stalled()):null))){await VerifiedDownload.FetchForTest(uri,output,10,null,CancellationToken.None,handler,TimeSpan.FromMilliseconds(50));check(handler.Calls==2&&File.ReadAllBytes(output).SequenceEqual(bytes),"Stalled download did not release and retry its partial file");File.Delete(output);}
        using(var cancel=new CancellationTokenSource(80))using(var handler=new Handler((request,n)=>Response(request,new StreamContent(new Stalled())))){try{await VerifiedDownload.FetchForTest(uri,output,10,null,cancel.Token,handler,TimeSpan.FromSeconds(1));throw new Exception("Cancelled download continued");}catch(OperationCanceledException){check(handler.Calls==1&&!File.Exists(output),"Cancelled download retried or left a partial file");}}
        using(var handler=new Handler((request,n)=>{var result=Response(request);result.Content.Headers.ContentLength=5;return result;})){try{await VerifiedDownload.FetchForTest(uri,output,10,null,CancellationToken.None,handler,TimeSpan.FromSeconds(1));throw new Exception("Truncated download accepted");}catch(EndOfStreamException){check(handler.Calls==3&&!File.Exists(output),"Truncated download did not stop after three attempts");}}
        File.WriteAllText(output,"keep");using(var handler=new Handler((request,n)=>Response(request))){try{await VerifiedDownload.FetchForTest(uri,output,10,null,CancellationToken.None,handler,TimeSpan.FromSeconds(1));throw new Exception("Existing output overwritten");}catch(IOException){check(File.ReadAllText(output)=="keep"&&handler.Calls==1,"Download changed an existing file");}}File.Delete(output);
        var mirrors=new[]{new Uri("https://mirror1.example/pkg"),new Uri("https://mirror2.example/pkg")};using(var handler=new Handler((request,n)=>Response(request,request.RequestUri!.Host=="mirror1.example"?new ByteArrayContent(new byte[]{9,9,9}):new ByteArrayContent(bytes)))){await VerifiedDownload.FetchAnyForTest(mirrors,output,10,null,CancellationToken.None,handler,TimeSpan.FromSeconds(1),data=>File.ReadAllBytes(data).SequenceEqual(bytes));check(handler.Calls==2&&File.ReadAllBytes(output).SequenceEqual(bytes),"Multi-mirror validation fallback did not proceed to secondary mirror");File.Delete(output);}
        using(var handler=new Handler((request,n)=>Response(request))){try{await VerifiedDownload.FetchAnyForTest([new Uri("https://mirror1.example/pkg")],output,10,null,CancellationToken.None,handler,TimeSpan.FromSeconds(1),_=>throw new ApplicationException("Custom validator failure"));throw new Exception("Validator exception swallowed");}catch(ApplicationException){check(!File.Exists(output)&&Directory.GetFiles(root,"*.part").Length==0,"Validator exception left behind a temporary .part file");}}
        // The production idle timeout is 120 seconds; a download that stalls briefly and resumes must still finish.
        check(VerifiedDownload.DefaultIdle==TimeSpan.FromSeconds(120),"Tool download idle timeout is not 120 seconds");
        var slowBytes=new byte[]{10,11,12};using var slowHandler=new Handler((request,n)=>Response(request,new StreamContent(new SlowStream(slowBytes))));await VerifiedDownload.FetchForTest(uri,output,10,null,CancellationToken.None,slowHandler,VerifiedDownload.DefaultIdle);check(File.ReadAllBytes(output).SequenceEqual(slowBytes)&&!File.Exists(output+".part"),"Download with brief stall under 120s idle timeout failed");File.Delete(output);
        using var slowAnyHandler=new Handler((request,n)=>Response(request,new StreamContent(new SlowStream(slowBytes))));await VerifiedDownload.FetchAnyForTest(new[]{uri},output,10,null,CancellationToken.None,slowAnyHandler,VerifiedDownload.DefaultIdle);check(File.ReadAllBytes(output).SequenceEqual(slowBytes)&&!File.Exists(output+".part"),"Any-download with brief stall under 120s idle timeout failed");File.Delete(output);
    }
}
