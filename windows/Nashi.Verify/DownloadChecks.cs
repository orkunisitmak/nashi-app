using System.Net;
using System.Net.Sockets;
using System.Text;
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
    private sealed class EchoStream:Stream
    {
        private readonly System.Threading.Channels.Channel<byte[]> ch=System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
        private byte[] cur=[];private int pos;
        public override bool CanRead=>true;public override bool CanWrite=>true;public override bool CanSeek=>false;public override long Length=>0;public override long Position{get=>0;set{}}
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken ct=default)=>await ch.Writer.WriteAsync(buffer.ToArray(),ct);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
        {
            while(pos>=cur.Length){if(!await ch.Reader.WaitToReadAsync(ct))return 0;cur=await ch.Reader.ReadAsync(ct);pos=0;}
            var n=Math.Min(buffer.Length,cur.Length-pos);cur.AsSpan(pos,n).CopyTo(buffer.Span);pos+=n;return n;
        }
        public override int Read(byte[] b,int o,int c)=>throw new NotSupportedException();
        public override void Write(byte[] b,int o,int c)=>ch.Writer.TryWrite(b.AsSpan(o,c).ToArray());
        public override void Flush(){}public override long Seek(long o,SeekOrigin or)=>throw new NotSupportedException();public override void SetLength(long l)=>throw new NotSupportedException();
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
        foreach(var name in new[]{"http://localhost./a","http://app.localhost./a","http://printer.local./a"})try{WebDownload.Validate(name);check(false,"Trailing-dot local name accepted: "+name);}catch(ArgumentException){check(true,"Trailing-dot local names are refused");}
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
        try
        {
            check(HtmlPdf.Resolve(site,"/assets/style.css?v=1")==Path.GetFullPath(Path.Combine(site,"assets","style.css"))&&HtmlPdf.Resolve(site,"/../Outside.txt") is null&&HtmlPdf.Resolve(site,"/%2e%2e/Outside.txt") is null&&HtmlPdf.Resolve(site,"/assets") is null&&HtmlPdf.Resolve(site,"/C:/Windows/win.ini") is null&&HtmlPdf.Resolve(site,"assets/style.css") is null,"HTML printing served a file outside the page's folder");
            // Like the Mac: every response isolates its document, and only module scripts and fonts load across that isolation.
            const string isolated="Content-Security-Policy: sandbox allow-scripts; connect-src 'none'\r\n";
            check(new string?[]{"Page.html","Page.xhtml","Notes.txt","photo.png","style.css",null}.All(name=>{var head=HtmlPdf.Head("200 OK","text/html",1,name);return head.Contains(isolated,StringComparison.Ordinal)&&!head.Contains("Access-Control-Allow-Origin",StringComparison.Ordinal)&&head.EndsWith("\r\n\r\n",StringComparison.Ordinal);})
                &&new[]{"main.js","Helper.MJS","face.woff2","face.ttf"}.All(name=>HtmlPdf.Head("200 OK","text/javascript",1,name).Contains(isolated+"Access-Control-Allow-Origin: *\r\n",StringComparison.Ordinal)),"HTML printing did not isolate a page from the files beside it");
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
        finally{Directory.Delete(htmlRoot,true);}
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
        foreach(var blocked in new[]{"http://169.254.169.254/latest/meta-data/","http://10.0.0.1/media.mp4","http://192.168.1.1/photo.jpg","http://172.16.0.1/video.mp4","http://0.0.0.0/test","http://100.64.0.1/cgnat","http://[::ffff:127.0.0.1]/loop","http://[fc00::1]/ula","http://[fe80::1]/linklocal","http://intranet.internal/video","http://localhost./video"})
        {
            try{WebDownload.Validate(blocked);throw new Exception("Blocked SSRF URL accepted: "+blocked);}
            catch(ArgumentException){check(true,"Rejected SSRF URL: "+blocked);}
        }
        foreach(var ip in new[]{"127.0.0.1","10.0.0.1","169.254.169.254","172.16.0.1","192.0.0.1","192.0.2.1","192.168.1.1","100.64.0.1","0.0.0.0","224.0.0.1","::1","fc00::1","fe80::1","2001:db8::1","::ffff:127.0.0.1"})
            check(!WebDownload.IsPublicAddress(IPAddress.Parse(ip)),"Non-public IP accepted: "+ip);
        check(WebDownload.IsPublicAddress(IPAddress.Parse("8.8.8.8"))&&WebDownload.IsPublicAddress(IPAddress.Parse("192.0.3.1"))&&WebDownload.IsPublicAddress(IPAddress.Parse("2606:4700:4700::1111")),"Public IP rejected");
        check(WebDownload.Validate("https://example.com/watch?v=12345678901").Host=="example.com","Valid public URL rejected");
        check(WebDownload.Validate("https://8.8.8.8/image.png").Host=="8.8.8.8"&&WebDownload.Validate("https://192.0.3.1/photo.jpg").Host=="192.0.3.1","Valid public IP URL rejected");
        var proxy=new WebProxy("http://10.0.0.2:8080",BypassOnLocal:false,BypassList:[@"bypass\.example"]);
        check(PublicEgressProxy.ResolveSystemProxy(new Uri("https://example.com/a.jpg"),proxy)?.Scheme=="http","System HTTP proxy was not resolved");
        check(PublicEgressProxy.ResolveSystemProxy(new Uri("https://example.com/a.jpg"),new WebProxy("socks5://127.0.0.1:1080"))?.Scheme=="socks5","System SOCKS5 proxy was not resolved");
        check(PublicEgressProxy.ResolveSystemProxy(new Uri("https://bypass.example/a.jpg"),proxy) is null,"Bypassed host matched system proxy");
        using var testTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct=testTimeout.Token;
        static async Task<string> ReadHttpHeadersAsync(Stream stream,CancellationToken token)
        {
            var ms=new MemoryStream();
            var buf=new byte[1024];
            while(true)
            {
                var n=await stream.ReadAsync(buf,token);
                if(n==0)throw new EndOfStreamException("Unexpected EOF while reading HTTP headers.");
                ms.Write(buf,0,n);
                var data=ms.ToArray();
                for(var i=3;i<data.Length;i++)
                    if(data[i-3]==13&&data[i-2]==10&&data[i-1]==13&&data[i]==10)
                        return Encoding.ASCII.GetString(data,0,i+1);
            }
        }
        var attempts=0;
        await using(var egress=PublicEgressProxy.Start((host,_)=>Task.FromResult<IPAddress[]>(host=="rebind.example"?[IPAddress.Loopback]:[IPAddress.Parse("8.8.8.8")]),(ips,port,_)=>{Interlocked.Increment(ref attempts);check(ips.All(WebDownload.IsPublicAddress),"Egress proxy dialed non-public IP");return Task.FromResult<Stream>(new EchoStream());}))
        {
            var creds=new Uri(egress.ProxyUrl).UserInfo;
            var auth="Basic "+Convert.ToBase64String(Encoding.ASCII.GetBytes(creds));
            async Task<string> ProbeAsync(string rawRequest)
            {
                using var c=new TcpClient();await c.ConnectAsync(IPAddress.Loopback,egress.Port,ct);
                using var s=c.GetStream();await s.WriteAsync(Encoding.ASCII.GetBytes(rawRequest),ct);
                return await ReadHttpHeadersAsync(s,ct);
            }
            check((await ProbeAsync("CONNECT 8.8.8.8:443 HTTP/1.1\r\nHost: 8.8.8.8:443\r\n\r\n")).StartsWith("HTTP/1.1 407",StringComparison.Ordinal),"Egress proxy did not require auth");
            check((await ProbeAsync($"CONNECT 127.0.0.1:80 HTTP/1.1\r\nHost: 127.0.0.1:80\r\nProxy-Authorization: {auth}\r\n\r\n")).StartsWith("HTTP/1.1 403",StringComparison.Ordinal),"Egress proxy allowed loopback CONNECT");
            check((await ProbeAsync($"CONNECT 169.254.169.254:80 HTTP/1.1\r\nHost: 169.254.169.254:80\r\nProxy-Authorization: {auth}\r\n\r\n")).StartsWith("HTTP/1.1 403",StringComparison.Ordinal),"Egress proxy allowed metadata CONNECT");
            check((await ProbeAsync($"GET http://10.0.0.1/secret HTTP/1.1\r\nHost: 10.0.0.1\r\nProxy-Authorization: {auth}\r\n\r\n")).StartsWith("HTTP/1.1 403",StringComparison.Ordinal),"Egress proxy allowed RFC1918 HTTP GET");
            check((await ProbeAsync($"CONNECT rebind.example:443 HTTP/1.1\r\nHost: rebind.example:443\r\nProxy-Authorization: {auth}\r\n\r\n")).StartsWith("HTTP/1.1 403",StringComparison.Ordinal)&&attempts==0,"Egress proxy allowed DNS rebind target");
            using var ok=new TcpClient();await ok.ConnectAsync(IPAddress.Loopback,egress.Port,ct);
            using var os=ok.GetStream();await os.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT example.com:443 HTTP/1.1\r\nHost: example.com:443\r\nProxy-Authorization: {auth}\r\n\r\n"),ct);
            var oresp=await ReadHttpHeadersAsync(os,ct);
            check(oresp.StartsWith("HTTP/1.1 200",StringComparison.Ordinal)&&attempts==1,"Egress proxy rejected valid public CONNECT");
            await os.WriteAsync("PING"u8.ToArray(),ct);
            var pong=new byte[4];await os.ReadExactlyAsync(pong,ct);
            check(Encoding.ASCII.GetString(pong)=="PING","Egress proxy tunnel did not relay valid public data");
        }
        var png=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII=");
        var upstreamHttpListener=new TcpListener(IPAddress.Loopback,0);upstreamHttpListener.Start();
        try
        {
            var upstreamHttpPort=((IPEndPoint)upstreamHttpListener.LocalEndpoint).Port;
            var capturedConnectRequests=new List<string>();
            var capturedTunneledRequests=new List<string>();
            var httpServerTask=Task.Run(async()=>
            {
                for(var i=0;i<8;i++)
                {
                    using var c=await upstreamHttpListener.AcceptTcpClientAsync(ct);
                    using var s=c.GetStream();
                    var connectReq=await ReadHttpHeadersAsync(s,ct);
                    capturedConnectRequests.Add(connectReq);
                    if(connectReq.StartsWith("CONNECT 93.184.216.36:",StringComparison.Ordinal))
                    {
                        await s.WriteAsync("HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n"u8.ToArray(),ct);
                        continue;
                    }
                    if(connectReq.StartsWith("CONNECT 93.184.216.35:",StringComparison.Ordinal))
                    {
                        await s.WriteAsync("HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n"u8.ToArray(),ct);
                        continue;
                    }
                    await s.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(),ct);
                    if(connectReq.StartsWith("CONNECT 93.184.216.34:443 ",StringComparison.Ordinal))
                    {
                        var ping=new byte[4];await s.ReadExactlyAsync(ping,ct);
                        await s.WriteAsync(ping,ct);
                    }
                    else
                    {
                        var originReq=await ReadHttpHeadersAsync(s,ct);
                        capturedTunneledRequests.Add(originReq);
                        var header=Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: image/png\r\nContent-Length: {png.Length}\r\nConnection: close\r\n\r\n");
                        await s.WriteAsync(header,ct);
                        await s.WriteAsync(png,ct);
                    }
                }
            },ct);
            var httpSysProxy=new WebProxy($"http://127.0.0.1:{upstreamHttpPort}");
            await using(var egressHttp=PublicEgressProxy.Start((host,_)=>Task.FromResult<IPAddress[]>(host=="rebind.example"?[IPAddress.Loopback]:host=="fallback.example"?[IPAddress.Parse("93.184.216.35"),IPAddress.Parse("93.184.216.34")]:host=="blocked-port.example"?[IPAddress.Parse("93.184.216.36")]:[IPAddress.Parse("93.184.216.34")]),null,httpSysProxy))
            {
                var creds=new Uri(egressHttp.ProxyUrl).UserInfo;
                var auth="Basic "+Convert.ToBase64String(Encoding.ASCII.GetBytes(creds));
                using(var c=new TcpClient()){await c.ConnectAsync(IPAddress.Loopback,egressHttp.Port,ct);using var s=c.GetStream();await s.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT rebind.example:443 HTTP/1.1\r\nHost: rebind.example:443\r\nProxy-Authorization: {auth}\r\n\r\n"),ct);var resp=await ReadHttpHeadersAsync(s,ct);check(resp.StartsWith("HTTP/1.1 403",StringComparison.Ordinal),"Upstream HTTP proxy branch allowed DNS rebind target");}
                using(var c=new TcpClient()){await c.ConnectAsync(IPAddress.Loopback,egressHttp.Port,ct);using var s=c.GetStream();await s.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT example.com:443 HTTP/1.1\r\nHost: example.com:443\r\nProxy-Authorization: {auth}\r\n\r\n"),ct);var resp=await ReadHttpHeadersAsync(s,ct);check(resp.StartsWith("HTTP/1.1 200",StringComparison.Ordinal),"Upstream HTTP proxy CONNECT failed");await s.WriteAsync("PING"u8.ToArray(),ct);var pong=new byte[4];await s.ReadExactlyAsync(pong,ct);check(Encoding.ASCII.GetString(pong)=="PING","Upstream HTTP proxy CONNECT failed to relay");}
                using(var c=new TcpClient()){await c.ConnectAsync(IPAddress.Loopback,egressHttp.Port,ct);using var s=c.GetStream();await s.WriteAsync(Encoding.ASCII.GetBytes($"GET http://example.com/media HTTP/1.1\r\nHost: example.com\r\nProxy-Authorization: {auth}\r\n\r\n"),ct);var ms=new MemoryStream();await s.CopyToAsync(ms,ct);var text=Encoding.Latin1.GetString(ms.ToArray());var sep=text.IndexOf("\r\n\r\n",StringComparison.Ordinal);check(sep>0&&text.StartsWith("HTTP/1.1 200",StringComparison.Ordinal)&&ms.ToArray()[(sep+4)..].SequenceEqual(png),"Upstream HTTP GET did not return expected 200 PNG payload");}
                using(var c=new TcpClient()){await c.ConnectAsync(IPAddress.Loopback,egressHttp.Port,ct);using var s=c.GetStream();await s.WriteAsync(Encoding.ASCII.GetBytes($"GET http://fallback.example/media HTTP/1.1\r\nHost: fallback.example\r\nProxy-Authorization: {auth}\r\n\r\n"),ct);var ms=new MemoryStream();await s.CopyToAsync(ms,ct);var text=Encoding.Latin1.GetString(ms.ToArray());var sep=text.IndexOf("\r\n\r\n",StringComparison.Ordinal);check(sep>0&&text.StartsWith("HTTP/1.1 200",StringComparison.Ordinal)&&ms.ToArray()[(sep+4)..].SequenceEqual(png),"Upstream HTTP GET did not fall back to second resolved IP");}
                var imgFile=await WebPhotos.DownloadImageCoreAsync("http://example.com/photo.png",root,null,ct,"ProxyImg",httpSysProxy,(_, _)=>Task.FromResult<IPAddress[]>([IPAddress.Parse("93.184.216.34")]));
                check(File.Exists(imgFile)&&File.ReadAllBytes(imgFile).SequenceEqual(png),"WebPhotos did not save expected PNG via upstream HTTP proxy");File.Delete(imgFile);
                var queryCount=0;
                var oneShotProxy=new FixedProxy(false,dest=>Interlocked.Increment(ref queryCount)==1?new Uri($"http://127.0.0.1:{upstreamHttpPort}"):null);
                var pinnedImg=await WebPhotos.DownloadImageCoreAsync("http://example.com/photo.png",root,null,ct,"PinnedProxyImg",oneShotProxy,(_, _)=>Task.FromResult<IPAddress[]>([IPAddress.Parse("93.184.216.34")]));
                check(File.Exists(pinnedImg)&&File.ReadAllBytes(pinnedImg).SequenceEqual(png)&&queryCount==1,"WebPhotos re-queried system proxy instead of pinning selected upstream route");File.Delete(pinnedImg);
                check(PublicEgressProxy.UpstreamConnectTimeout==TimeSpan.FromSeconds(30),"Upstream proxy connect timeout must remain 30 seconds");
                var policyDenied=false;
                try{await WebPhotos.DownloadImageCoreAsync("http://blocked-port.example/photo.png",root,null,ct,"BlockedPort",httpSysProxy,(_, _)=>Task.FromResult<IPAddress[]>([IPAddress.Parse("93.184.216.36")]));}
                catch(InvalidDataException error){policyDenied=error.Message.Contains("HTTPS",StringComparison.Ordinal);}
                check(policyDenied,"Proxy port-80 CONNECT denial was not distinguished from generic 502 with HTTPS guidance");
                var httpsPolicyDenied=false;
                try{await WebPhotos.DownloadImageCoreAsync("https://blocked-port.example/photo.png",root,null,ct,"BlockedHttpsPort",httpSysProxy,(_, _)=>Task.FromResult<IPAddress[]>([IPAddress.Parse("93.184.216.36")]));}
                catch(InvalidDataException error){httpsPolicyDenied=error.Message.Contains("port 443",StringComparison.Ordinal);}
                check(httpsPolicyDenied,"HTTPS CONNECT denial did not surface blocked port number");
            }
            try{await httpServerTask.WaitAsync(TimeSpan.FromSeconds(10),ct);}
            catch(TimeoutException){throw new Exception($"Timed out waiting for upstream CONNECT requests: expected 8, received {capturedConnectRequests.Count}.");}
            check(capturedConnectRequests.Count==8,$"Expected 8 upstream CONNECT requests, received {capturedConnectRequests.Count}");
            check(capturedConnectRequests[0].StartsWith("CONNECT 93.184.216.34:443 ",StringComparison.Ordinal),"Upstream CONNECT leaked hostname instead of pinned IP");
            check(capturedConnectRequests[1].StartsWith("CONNECT 93.184.216.34:80 ",StringComparison.Ordinal),"Upstream HTTP request did not establish pinned CONNECT tunnel");
            check(capturedConnectRequests[2].StartsWith("CONNECT 93.184.216.35:80 ",StringComparison.Ordinal)&&capturedConnectRequests[3].StartsWith("CONNECT 93.184.216.34:80 ",StringComparison.Ordinal),"Multi-IP fallback order mismatch");
            check(capturedTunneledRequests[0].StartsWith("GET /media HTTP/1.1",StringComparison.Ordinal)&&capturedTunneledRequests[0].Contains("Host: example.com",StringComparison.OrdinalIgnoreCase),"Tunneled GET did not preserve origin-form and original Host header");
            check(capturedTunneledRequests[2].StartsWith("GET /photo.png HTTP/1.1",StringComparison.Ordinal)&&capturedTunneledRequests[2].Contains("Host: example.com",StringComparison.OrdinalIgnoreCase),"WebPhotos tunneled GET did not preserve origin-form and Host header");
        }
        finally{upstreamHttpListener.Stop();}
        var clearHttpListener=new TcpListener(IPAddress.Loopback,0);clearHttpListener.Start();
        try
        {
            var clearHttpPort=((IPEndPoint)clearHttpListener.LocalEndpoint).Port;
            var clearHttpAccepted=0;
            using var clearHttpCts=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var clearHttpProbeDone=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var clearHttpTask=Task.Run(async()=>
            {
                try
                {
                    while(!clearHttpCts.IsCancellationRequested)
                    {
                        using var c=await clearHttpListener.AcceptTcpClientAsync(clearHttpCts.Token);
                        Interlocked.Increment(ref clearHttpAccepted);
                        using var s=c.GetStream();
                        await ReadHttpHeadersAsync(s,clearHttpCts.Token);
                        await s.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(),clearHttpCts.Token);
                        var p=new byte[4];await s.ReadExactlyAsync(p,clearHttpCts.Token);
                        await s.WriteAsync(p,clearHttpCts.Token);
                        clearHttpProbeDone.TrySetResult();
                    }
                }
                catch(OperationCanceledException){}
                catch(ObjectDisposedException){}
                catch(SocketException){}
            },clearHttpCts.Token);
            await using(var egressClearHttpProbe=PublicEgressProxy.Start((host,_)=>Task.FromResult<IPAddress[]>([IPAddress.Parse("8.8.8.8")]),null,new WebProxy($"http://127.0.0.1:{clearHttpPort}")))
            {
                var creds=new Uri(egressClearHttpProbe.ProxyUrl).UserInfo;
                var auth="Basic "+Convert.ToBase64String(Encoding.ASCII.GetBytes(creds));
                using var c=new TcpClient();await c.ConnectAsync(IPAddress.Loopback,egressClearHttpProbe.Port,ct);
                using var s=c.GetStream();await s.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT example.com:443 HTTP/1.1\r\nHost: example.com:443\r\nProxy-Authorization: {auth}\r\n\r\n"),ct);
                check((await ReadHttpHeadersAsync(s,ct)).StartsWith("HTTP/1.1 200",StringComparison.Ordinal),"Uncredentialed HTTP proxy control failed");
                await s.WriteAsync("PING"u8.ToArray(),ct);var p=new byte[4];await s.ReadExactlyAsync(p,ct);
            }
            await clearHttpProbeDone.Task.WaitAsync(TimeSpan.FromSeconds(5),ct);
            await using(var egressClearHttp=PublicEgressProxy.Start((host,_)=>Task.FromResult<IPAddress[]>([IPAddress.Parse("8.8.8.8")]),null,new WebProxy($"http://user:secret@127.0.0.1:{clearHttpPort}")))
            {
                var creds=new Uri(egressClearHttp.ProxyUrl).UserInfo;
                var auth="Basic "+Convert.ToBase64String(Encoding.ASCII.GetBytes(creds));
                using var c=new TcpClient();await c.ConnectAsync(IPAddress.Loopback,egressClearHttp.Port,ct);
                using var s=c.GetStream();await s.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT example.com:443 HTTP/1.1\r\nHost: example.com:443\r\nProxy-Authorization: {auth}\r\n\r\n"),ct);
                var resp=await ReadHttpHeadersAsync(s,ct);
                check(resp.StartsWith("HTTP/1.1 502",StringComparison.Ordinal),"Egress proxy transmitted credentials over unencrypted HTTP proxy");
            }
            check(Volatile.Read(ref clearHttpAccepted)==1,"Credentialed cleartext HTTP proxy opened an upstream connection");
            clearHttpCts.Cancel();
            clearHttpListener.Stop();
            await clearHttpTask.WaitAsync(TimeSpan.FromSeconds(5),ct);
        }
        finally{clearHttpListener.Stop();}
        var clearSocksListener=new TcpListener(IPAddress.Loopback,0);clearSocksListener.Start();
        try
        {
            var clearSocksPort=((IPEndPoint)clearSocksListener.LocalEndpoint).Port;
            var clearSocksAccepted=0;
            using var clearSocksCts=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var clearSocksProbeDone=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var clearSocksTask=Task.Run(async()=>
            {
                try
                {
                    while(!clearSocksCts.IsCancellationRequested)
                    {
                        using var c=await clearSocksListener.AcceptTcpClientAsync(clearSocksCts.Token);
                        Interlocked.Increment(ref clearSocksAccepted);
                        using var s=c.GetStream();
                        var greet=new byte[3];await s.ReadExactlyAsync(greet,clearSocksCts.Token);
                        await s.WriteAsync(new byte[]{0x05,0x00},clearSocksCts.Token);
                        var req=new byte[10];await s.ReadExactlyAsync(req,clearSocksCts.Token);
                        await s.WriteAsync(new byte[]{0x05,0x00,0x00,0x01,0,0,0,0,0,0},clearSocksCts.Token);
                        var p=new byte[4];await s.ReadExactlyAsync(p,clearSocksCts.Token);
                        await s.WriteAsync(p,clearSocksCts.Token);
                        clearSocksProbeDone.TrySetResult();
                    }
                }
                catch(OperationCanceledException){}
                catch(ObjectDisposedException){}
                catch(SocketException){}
            },clearSocksCts.Token);
            await using(var egressClearSocksProbe=PublicEgressProxy.Start((host,_)=>Task.FromResult<IPAddress[]>([IPAddress.Parse("8.8.8.8")]),null,new WebProxy($"socks5://127.0.0.1:{clearSocksPort}")))
            {
                var creds=new Uri(egressClearSocksProbe.ProxyUrl).UserInfo;
                var auth="Basic "+Convert.ToBase64String(Encoding.ASCII.GetBytes(creds));
                using var c=new TcpClient();await c.ConnectAsync(IPAddress.Loopback,egressClearSocksProbe.Port,ct);
                using var s=c.GetStream();await s.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT example.com:443 HTTP/1.1\r\nHost: example.com:443\r\nProxy-Authorization: {auth}\r\n\r\n"),ct);
                check((await ReadHttpHeadersAsync(s,ct)).StartsWith("HTTP/1.1 200",StringComparison.Ordinal),"Uncredentialed SOCKS5 proxy control failed");
                await s.WriteAsync("PING"u8.ToArray(),ct);var p=new byte[4];await s.ReadExactlyAsync(p,ct);
            }
            await clearSocksProbeDone.Task.WaitAsync(TimeSpan.FromSeconds(5),ct);
            await using(var egressClearSocks=PublicEgressProxy.Start((host,_)=>Task.FromResult<IPAddress[]>([IPAddress.Parse("8.8.8.8")]),null,new WebProxy($"socks5://user:secret@127.0.0.1:{clearSocksPort}")))
            {
                var creds=new Uri(egressClearSocks.ProxyUrl).UserInfo;
                var auth="Basic "+Convert.ToBase64String(Encoding.ASCII.GetBytes(creds));
                using var c=new TcpClient();await c.ConnectAsync(IPAddress.Loopback,egressClearSocks.Port,ct);
                using var s=c.GetStream();await s.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT example.com:443 HTTP/1.1\r\nHost: example.com:443\r\nProxy-Authorization: {auth}\r\n\r\n"),ct);
                var resp=await ReadHttpHeadersAsync(s,ct);
                check(resp.StartsWith("HTTP/1.1 502",StringComparison.Ordinal),"Egress proxy transmitted credentials over unencrypted SOCKS5 proxy");
            }
            check(Volatile.Read(ref clearSocksAccepted)==1,"Credentialed cleartext SOCKS5 proxy opened an upstream connection");
            clearSocksCts.Cancel();
            clearSocksListener.Stop();
            await clearSocksTask.WaitAsync(TimeSpan.FromSeconds(5),ct);
        }
        finally{clearSocksListener.Stop();}
        var cookieDirectListener=new TcpListener(IPAddress.Loopback,0);cookieDirectListener.Start();
        var cookieProxiedListener=new TcpListener(IPAddress.Loopback,0);cookieProxiedListener.Start();
        try
        {
            var directPort=((IPEndPoint)cookieDirectListener.LocalEndpoint).Port;
            var proxiedPort=((IPEndPoint)cookieProxiedListener.LocalEndpoint).Port;
            var step1Task=Task.Run(async()=>
            {
                using var c=await cookieDirectListener.AcceptTcpClientAsync(ct);
                using var s=c.GetStream();
                await ReadHttpHeadersAsync(s,ct);
                await s.WriteAsync("HTTP/1.1 200 OK\r\nSet-Cookie: session=ok; Path=/\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"u8.ToArray(),ct);
            },ct);
            var step2Headers="";
            var step2Task=Task.Run(async()=>
            {
                using var c=await cookieProxiedListener.AcceptTcpClientAsync(ct);
                using var s=c.GetStream();
                step2Headers=await ReadHttpHeadersAsync(s,ct);
                await s.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"u8.ToArray(),ct);
            },ct);
            var sharedCookies=new CookieContainer();
            using(var directClient=WebPhotos.CreateImageClient(null,sharedCookies,(_, _)=>Task.FromResult<IPAddress[]>([IPAddress.Loopback])))
            using(var proxiedClient=WebPhotos.CreateImageClient(new WebProxy($"http://127.0.0.1:{proxiedPort}"),sharedCookies))
            {
                using var r1=await directClient.GetAsync($"http://cookie.example:{directPort}/step1",ct);
                check((int)r1.StatusCode==200,"Direct step1 request failed");
                using var r2=await proxiedClient.GetAsync($"http://cookie.example:{directPort}/step2",ct);
                check((int)r2.StatusCode==200,"Proxied step2 request failed");
            }
            await Task.WhenAll(step1Task,step2Task).WaitAsync(TimeSpan.FromSeconds(5),ct);
            check(step2Headers.Contains("Cookie: session=ok",StringComparison.OrdinalIgnoreCase),"Cookie set on direct hop was not forwarded on proxied hop");
        }
        finally{cookieDirectListener.Stop();cookieProxiedListener.Stop();}
        var socks5Listener=new TcpListener(IPAddress.Loopback,0);socks5Listener.Start();
        try
        {
            var socks5Port=((IPEndPoint)socks5Listener.LocalEndpoint).Port;
            byte socksAtyp=0;
            byte[] socksAddr=Array.Empty<byte>();
            var socks5Task=Task.Run(async()=>
            {
                using var c=await socks5Listener.AcceptTcpClientAsync(ct);
                using var s=c.GetStream();
                var greet=new byte[3];await s.ReadExactlyAsync(greet,ct);
                check(greet[0]==0x05,"SOCKS5 upstream did not receive SOCKS5 greeting (received HTTP CONNECT?)");
                await s.WriteAsync(new byte[]{0x05,0x00},ct);
                var req=new byte[10];await s.ReadExactlyAsync(req,ct);
                socksAtyp=req[3];
                socksAddr=req[4..8];
                await s.WriteAsync(new byte[]{0x05,0x00,0x00,0x01,0,0,0,0,0,0},ct);
                var ping=new byte[4];await s.ReadExactlyAsync(ping,ct);
                await s.WriteAsync(ping,ct);
            },ct);
            var socks5Proxy=new WebProxy($"socks5://127.0.0.1:{socks5Port}");
            await using(var egressSocks=PublicEgressProxy.Start((host,_)=>Task.FromResult<IPAddress[]>(host=="rebind.example"?[IPAddress.Loopback]:[IPAddress.Parse("8.8.8.8")]),null,socks5Proxy))
            {
                var creds=new Uri(egressSocks.ProxyUrl).UserInfo;
                var auth="Basic "+Convert.ToBase64String(Encoding.ASCII.GetBytes(creds));
                using(var c=new TcpClient()){await c.ConnectAsync(IPAddress.Loopback,egressSocks.Port,ct);using var s=c.GetStream();await s.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT rebind.example:443 HTTP/1.1\r\nHost: rebind.example:443\r\nProxy-Authorization: {auth}\r\n\r\n"),ct);var resp=await ReadHttpHeadersAsync(s,ct);check(resp.StartsWith("HTTP/1.1 403",StringComparison.Ordinal),"SOCKS5 proxy branch allowed DNS rebind target");}
                using(var c=new TcpClient()){await c.ConnectAsync(IPAddress.Loopback,egressSocks.Port,ct);using var s=c.GetStream();await s.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT example.com:443 HTTP/1.1\r\nHost: example.com:443\r\nProxy-Authorization: {auth}\r\n\r\n"),ct);var resp=await ReadHttpHeadersAsync(s,ct);check(resp.StartsWith("HTTP/1.1 200",StringComparison.Ordinal),"SOCKS5 CONNECT failed");await s.WriteAsync("PING"u8.ToArray(),ct);var pong=new byte[4];await s.ReadExactlyAsync(pong,ct);check(Encoding.ASCII.GetString(pong)=="PING","SOCKS5 CONNECT did not relay data");}
            }
            await socks5Task.WaitAsync(TimeSpan.FromSeconds(5),ct);
            check(socksAtyp==0x01&&socksAddr.SequenceEqual(new byte[]{8,8,8,8}),"SOCKS5 proxy did not receive pinned IPv4 address");
        }
        finally{socks5Listener.Stop();}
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
