using System.Globalization;
using System.Text.Json;
namespace Nashi.Core;
public sealed partial class WebDownload(Toolchain tools)
{
    /// Reads a "NASHI:downloaded:total" progress line. yt-dlp prints Python floats
    /// such as 1048576.0, so the numbers are parsed with the invariant culture;
    /// under tr-TR or de-DE the "." would otherwise be read as a group separator.
    internal static double? ProgressFraction(string line)
    {
        if(!line.StartsWith("NASHI:",StringComparison.Ordinal))return null;
        var parts=line.Split(':');
        if(parts.Length!=3||!double.TryParse(parts[1],NumberStyles.Float,CultureInfo.InvariantCulture,out var current)||!double.TryParse(parts[2],NumberStyles.Float,CultureInfo.InvariantCulture,out var total)||!double.IsFinite(current)||!double.IsFinite(total)||total<=0)return null;
        return Math.Clamp(current/total,0,.98);
    }
    public static Uri Validate(string input)
    {
        if(!Uri.TryCreate(input,UriKind.Absolute,out var url)||url.Scheme is not ("http" or "https")||!string.IsNullOrEmpty(url.UserInfo)||url.IsLoopback||IsLocalName(url.Host)||(System.Net.IPAddress.TryParse(url.Host.Trim('[',']'),out var address)&&IsPrivate(address)))throw new ArgumentException("Paste a public http(s) media or page link.");return url;
    }
    // A trailing dot names the same host (`localhost.`), so compare without it. The returned Uri is unchanged.
    private static bool IsLocalName(string host){var name=host.TrimEnd('.');return name.Equals("localhost",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".localhost",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".local",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".internal",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".home",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".test",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".invalid",StringComparison.OrdinalIgnoreCase);}
    // Literal non-public IPv4/IPv6 addresses (private, loopback, link-local, CGNAT, 0/8,
    // documentation, benchmarking, multicast, reserved, 6to4, Teredo and non-global IPv6)
    // never name a public media server.
    internal static bool IsPrivate(System.Net.IPAddress address)
    {
        if(address.IsIPv4MappedToIPv6)address=address.MapToIPv4();
        if(System.Net.IPAddress.IsLoopback(address)||address.Equals(System.Net.IPAddress.Any)||address.Equals(System.Net.IPAddress.IPv6Any))return true;
        var b=address.GetAddressBytes();
        if(b.Length==4)
        {
            var (a,x,c)=(b[0],b[1],b[2]);
            return a is 0 or 10 or 127 or >=224||(a==100&&x is >=64 and <=127)||(a==169&&x==254)||(a==172&&x is >=16 and <=31)||(a==192&&(x==168||(x==0&&(c is 0 or 2))||(x==88&&c==99)))||(a==198&&(x is 18 or 19||(x==51&&c==100)))||(a==203&&x==0&&c==113);
        }
        if(b.Length==16)
        {
            var w0=(b[0]<<8)|b[1];var w1=(b[2]<<8)|b[3];
            return (w0&0xE000)!=0x2000||(w0==0x2001&&((w1&0xFE00)==0||w1==0x0DB8))||w0==0x2002||(w0==0x3FFF&&(w1&0xF000)==0);
        }
        return true;
    }
    /// Handler for requests Nashi makes itself. A name that resolves to this computer or a private network is refused
    /// when the connection is made, so DNS tricks and redirects cannot reach it. Behind a proxy the proxy resolves the
    /// name, so the connection to the proxy itself is left alone. Media fetched by yt-dlp is not covered.
    /// `resolve` replaces the DNS lookup in checks.
    internal static SocketsHttpHandler PublicOnlyHandler(Func<string,CancellationToken,Task<System.Net.IPAddress[]>>? resolve=null)=>new(){AllowAutoRedirect=false,ConnectTimeout=TimeSpan.FromSeconds(30),ConnectCallback=async(context,token)=>
    {
        // The connection uses the punycode form of an internationalized name, so compare with IdnHost: with DnsSafeHost
        // such a name would look like a proxy connection and skip the check.
        var host=context.DnsEndPoint.Host;var viaProxy=context.InitialRequestMessage?.RequestUri is {} target&&!string.Equals(target.IdnHost,host,StringComparison.OrdinalIgnoreCase);
        var addresses=System.Net.IPAddress.TryParse(host,out var literal)?new[]{literal}:await(resolve?.Invoke(host,token)??System.Net.Dns.GetHostAddressesAsync(host,token));
        if(addresses.Length==0||(!viaProxy&&addresses.Any(IsPrivate)))throw new HttpRequestException("That link points to this computer or a private network.");
        var socket=new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream,System.Net.Sockets.ProtocolType.Tcp){NoDelay=true};
        try{await socket.ConnectAsync(addresses,context.DnsEndPoint.Port,token);return new System.Net.Sockets.NetworkStream(socket,true);}
        catch{socket.Dispose();throw;}
    }};
    internal string FfmpegLocation=>Path.GetDirectoryName(tools.Executable("ffmpeg"))!;
    /// yt-dlp's --remux-video for "video": everything becomes MP4 except audio files. A link with only
    /// audio (SoundCloud, a podcast) keeps the file the site served instead of an MP4 without a picture.
    internal const string VideoRemux="aac>aac/aiff>aiff/flac>flac/m4a>m4a/mka>mka/mp3>mp3/ogg>ogg/opus>opus/wav>wav/mp4";
    /// What a downloaded "video" file still needs: "resize" above the chosen height, "audio" when its audio
    /// codec does not play in MP4 players, otherwise "keep". A file without video is kept as it is when no
    /// height was chosen; a height limit cannot be honored without video, so that stays an error.
    internal static string VideoStep(MediaInfo info,int? maximumHeight)
    {
        if(info.Video is not {} video){if(maximumHeight is null)return "keep";throw new InvalidDataException("The downloaded file contains no video.");}
        if(maximumHeight is {} limit&&video.Height>limit)return "resize";
        return info.Audio is {} audio&&audio.Codec.ToLowerInvariant() is not ("aac" or "mp3" or "ac3" or "eac3" or "alac")?"audio":"keep";
    }
    public async Task<IReadOnlyList<string>> DownloadAsync(string input,string kind,string destination,IProgress<OperationProgress>? progress=null,CancellationToken token=default,int? maximumHeight=null,IReadOnlySet<int>? selectedPhotos=null)
    {
        if(maximumHeight is <2 or >16384)throw new ArgumentException("Choose a supported maximum video height.");
        var payload=WebMediaPayload.Parse(input);var uri=Validate(payload?.Url??input);if(kind is not ("video" or "audio" or "thumbnail" or "photos" or "image"))throw new ArgumentException("Choose video, audio, thumbnail or images.");
        using var tx=new ExportTransaction(destination);
        if(kind=="image"||payload?.Kind=="image")return tx.Publish([await WebPhotos.DownloadImageAsync(uri.AbsoluteUri,tx.StagingDirectory,progress,token)],token);
        if(kind=="thumbnail"&&WebMediaPayload.YoutubeId(uri) is {} id)return tx.Publish([await WebPhotos.YoutubeThumbnail(id,tx.StagingDirectory,progress,token)],token);
        if(kind=="photos")
        {
            var photos=await InspectPhotosAsync(uri.AbsoluteUri,token);if(selectedPhotos is not null){if(selectedPhotos.Count==0||selectedPhotos.Any(id=>!photos.Any(p=>p.Id==id)))throw new ArgumentException("Select at least one available photo.");photos=photos.Where(p=>selectedPhotos.Contains(p.Id)).ToArray();}var outputs=new List<string>();var n=0;foreach(var photo in photos){var local=new ProgressScope(progress,n++,photos.Length);outputs.Add(await WebPhotos.DownloadImageAsync(photo.Url,tx.StagingDirectory,local,token,"Instagram "+uri.Segments.Last().Trim('/')+" "+photo.Id.ToString("00")));}return tx.Publish(outputs,token);
        }
        // A /p/ post can be a saved reel or a carousel mixing photos and videos: download only its video items.
        int[]? postVideos=null;if(payload?.Kind=="instagramPhotos"){progress?.Report(new(null,"Resolving media…"));postVideos=WebPhotos.InstagramVideoItems((await PostMetadataAsync(uri.AbsoluteUri,token)).Output);}
        var args=BaseArguments(false,postVideos);args.AddRange(["--no-part","--no-overwrites","--windows-filenames","--trim-filenames","180","--no-mtime","--progress","--newline","--progress-template","download:NASHI:%(progress.downloaded_bytes)s:%(progress.total_bytes,progress.total_bytes_estimate)s","--print","after_move:filepath",
            // yt-dlp tests formats in temporary files under its home path, which defaults to the working directory.
            "--paths","home:"+tx.StagingDirectory,"--paths","temp:"+tx.StagingDirectory,"-o","%(title).160B [%(id)s].%(ext)s"]);
        if(kind=="audio")args.AddRange(["-f","bestaudio/best","-x","--audio-format","mp3","--audio-quality","0"]);else if(kind=="thumbnail")args.AddRange(["--skip-download","--write-thumbnail","--convert-thumbnails","jpg"]);
        else{var heightFilter=maximumHeight is {} height?$"[height<=?{height}]":"";args.AddRange(["-f",$"bestvideo[ext=mp4]{heightFilter}+bestaudio[ext=m4a]/bestvideo[ext=mp4]{heightFilter}+bestaudio[acodec^=mp4a]/best[ext=mp4]{heightFilter}/bestvideo{heightFilter}+bestaudio/best{heightFilter}","--format-sort","res,vcodec:h264,acodec:m4a","--merge-output-format","mp4","--remux-video",VideoRemux]);}
        // yt-dlp resolves and connects itself: route it through a loopback proxy that refuses private and local addresses.
        using var guard=PublicOnlyProxy.ForRequest(uri);if(guard is not null)args.AddRange(["--proxy",guard.Url]);
        args.AddRange(["--",uri.AbsoluteUri]);
        progress?.Report(new(null,"Resolving media…"));
        await RunYtDlpAsync(args,progress,token,line=>
        {
            if(ProgressFraction(line) is {} fraction)progress?.Report(new(fraction,"Downloading media…"));
        });
        var files=Directory.GetFiles(tx.StagingDirectory).Where(p=>new FileInfo(p).Length>0).ToList();
        if(files.Count==0)throw new IOException("No public downloadable media found. Some sites require sign-in or do not expose downloadable media.");
        if(kind=="video")
        {
            var engine=new MediaEngine(tools.Executable("ffmpeg"),tools.Executable("ffprobe"));
            for(var n=0;n<files.Count;n++)
            {
                var file=files[n];var info=await engine.InspectAsync(file,token);
                var step=VideoStep(info,maximumHeight);
                if(step=="resize")
                {
                    var resized=await engine.ConvertAsync([file],"mp4",tx.StagingDirectory,new(){Height=maximumHeight},progress,token);
                    File.Delete(file);files[n]=resized.Single();
                }
                else if(step=="audio")
                {
                    var remuxed=await engine.RemuxWithAacAudioAsync(file,info,tx.StagingDirectory,progress,token);
                    if(Path.GetExtension(file).Equals(".mp4",StringComparison.OrdinalIgnoreCase)){File.Move(remuxed,file,overwrite:true);}
                    else{File.Delete(file);files[n]=remuxed;}
                }
            }
        }
        progress?.Report(new(.99,"Saving files…"));return tx.Publish(files,token);
    }
    public async Task<WebPhoto[]> InspectPhotosAsync(string input,CancellationToken token=default)
    {
        var uri=Validate(input);if(WebMediaPayload.Parse(input)?.Kind!="instagramPhotos")throw new ArgumentException("Choose an Instagram photo post link.");return WebPhotos.Instagram((await PostMetadataAsync(uri.AbsoluteUri,token)).Output);
    }
    /// The same yt-dlp options as the Mac engine: no user config, plugins, self-update checks or remote
    /// scripts; Nashi's FFmpeg and Deno; bounded retries. Windows also asks for UTF-8 so Turkish titles
    /// and messages are not mangled by the console code page.
    /// postVideos, when given, are the playlist items of a post's videos: only those are read.
    internal List<string> BaseArguments(bool photoPost,int[]? postVideos=null)
    {
        var args=new List<string>{"--ignore-config","--no-plugin-dirs","--no-update","--no-cache-dir","--no-remote-components","--no-js-runtimes","--js-runtimes","deno:"+tools.Executable("deno"),"--ffmpeg-location",FfmpegLocation,"--socket-timeout","20","--retries","2","--extractor-retries","1","--no-colors","--encoding","utf-8"};
        args.AddRange(postVideos is not null?new[]{"--yes-playlist","--playlist-items",string.Join(',',postVideos)}:photoPost?new[]{"--yes-playlist","--playlist-end","51"}:new[]{"--no-playlist","--playlist-items","1"});
        return args;
    }
    /// Runs a yt-dlp that is at least the pinned release; a failure keeps the translated summary and cleaned details.
    internal async Task<ProcessResult> RunYtDlpAsync(List<string> args,IProgress<OperationProgress>? progress,CancellationToken token,Action<string>? outputLine=null)
    {
        var executable=await tools.CurrentYtDlpAsync(progress,token);
        try{return await ProcessRunner.RunAsync(executable,args,token,outputLine);}
        catch(IOException error)when(!token.IsCancellationRequested){throw Friendly(error);}
    }
    private static WebDownloadException Friendly(IOException error)=>new(FriendlyError(error.Message),Details(error.Message),error);
    /// Mirrors the Mac WebDownloadEngine.friendlyError wording, which is translated in the shared catalog.
    public static string FriendlyError(string diagnostic)
    {
        var lower=diagnostic.ToLowerInvariant();
        if(lower.Contains("sign in")||lower.Contains("login")||lower.Contains("cookies")||lower.Contains("private")||lower.Contains("age-restricted"))return "This link requires a login or is restricted. Try a public share link; Nashi does not read your browser sessions.";
        if(lower.Contains("drm")||lower.Contains("protected"))return "This media is protected and cannot be downloaded here.";
        if(lower.Contains("unsupported url")||lower.Contains("no video")||lower.Contains("no media"))return "No downloadable media was found. Use the video's share link, or Copy Image Address for a photo.";
        if(lower.Contains("429")||lower.Contains("rate limit")||lower.Contains("too many requests"))return "The site is limiting requests. Wait a little and try again.";
        if(lower.Contains("403")||lower.Contains("forbidden")||lower.Contains("not available")||lower.Contains("unavailable"))return "The site did not allow this download. The link may have expired or need a login.";
        return "The site could not provide this media. Try a fresh public share link or a direct media URL.";
    }
    /// The last meaningful yt-dlp lines, ERROR lines first. Links can carry signed tokens and are removed;
    /// the profile folder is shortened to ~.
    public static string Details(string diagnostic)
    {
        var lines=diagnostic.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Where(l=>!l.StartsWith("NASHI:",StringComparison.Ordinal)&&!l.StartsWith("[download]",StringComparison.Ordinal)).ToArray();
        var chosen=lines.Where(l=>l.StartsWith("ERROR:",StringComparison.Ordinal)).ToArray();if(chosen.Length==0)chosen=lines.TakeLast(3).ToArray();
        var text=string.Join("\n",chosen.TakeLast(4));
        text=System.Text.RegularExpressions.Regex.Replace(text,@"https?://\S+","<link>");
        var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);if(home.Length>3)text=text.Replace(home,"~",StringComparison.OrdinalIgnoreCase);
        return text.Length>1200?text[^1200..]:text;
    }
    /// One read of a /p/ post with every item; photo items have no formats, so that error is ignored here.
    private async Task<ProcessResult> PostMetadataAsync(string url,CancellationToken token){var args=BaseArguments(true);using var guard=PublicOnlyProxy.ForRequest(new Uri(url));if(guard is not null)args.AddRange(["--proxy",guard.Url]);args.AddRange(["--ignore-no-formats-error","--skip-download","--dump-single-json","--no-progress","--",url]);return await RunYtDlpAsync(args,null,token);}
    private sealed class ProgressScope(IProgress<OperationProgress>? progress,int index,int total):IProgress<OperationProgress>{public void Report(OperationProgress value)=>progress?.Report(value with{Fraction=value.Fraction is {} n?(index+n)/total*.98:null,Label=$"Photo {index+1} of {total}…"});}
}
/// A yt-dlp failure with a translatable summary (Message) and the cleaned diagnostic lines (Details).
public sealed class WebDownloadException(string message,string details,Exception inner):IOException(message,inner)
{
    public string Details{get;}=details;
}
