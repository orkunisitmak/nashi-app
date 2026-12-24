using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace Nashi.Core;
public sealed record WebPhoto(int Id,string Url,int Width=0,int Height=0);
/// A /p/ link is also how Instagram shares a saved or grid reel, so a "photo post" can hold only videos.
/// Callers switch such a post to video or audio instead of asking for its /reel/ link.
public sealed class InstagramVideoPostException():Exception("This post is a video. Choose video or audio to download it.");
public static class WebPhotos
{
    public static WebPhoto[] Instagram(string json)
    {
        using var doc=JsonDocument.Parse(json);var root=doc.RootElement;var entries=root.TryGetProperty("entries",out var collection)&&collection.ValueKind==JsonValueKind.Array?collection.EnumerateArray().ToArray():[root];if(entries.Length==0||entries.Length>50)throw new InvalidDataException("Choose one Instagram post with up to 50 items.");var photos=new List<WebPhoto>();
        for(var n=0;n<entries.Length;n++)
        {
            var entry=entries[n];if(IsVideo(entry))continue;
            if(!entry.TryGetProperty("thumbnails",out var thumbs)||thumbs.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("A photo is unavailable. Try a fresh public post link.");
            var variants=new List<(WebPhoto Photo,int Uncropped,int Unscaled,int Area,int Position)>();var i=0;
            foreach(var thumbnail in thumbs.EnumerateArray())
            {
                if(thumbnail.ValueKind!=JsonValueKind.Object||!thumbnail.TryGetProperty("url",out var value)||value.ValueKind!=JsonValueKind.String||!Uri.TryCreate(value.GetString(),UriKind.Absolute,out var url)||url.Scheme!="https"||!new[]{"instagram.com","cdninstagram.com","fbcdn.net"}.Any(h=>url.Host==h||url.Host.EndsWith('.'+h,StringComparison.Ordinal)))continue;
                var w=thumbnail.TryGetProperty("width",out var width)&&width.ValueKind==JsonValueKind.Number&&width.TryGetInt32(out var wi)&&wi is >0 and <=16384?wi:0;var h=thumbnail.TryGetProperty("height",out var height)&&height.ValueKind==JsonValueKind.Number&&height.TryGetInt32(out var he)&&he is >0 and <=16384?he:0;var transform=Uri.UnescapeDataString(url.Query+url.AbsolutePath);
                variants.Add((new(n+1,url.AbsoluteUri,w,h),Regex.IsMatch(transform,@"(?:^|[_/=?])c[0-9]+[.]",RegexOptions.None,TimeSpan.FromSeconds(1))?0:1,Regex.IsMatch(transform,@"(?:^|[_/=?])[sp][0-9]+x[0-9]+",RegexOptions.None,TimeSpan.FromSeconds(1))?0:1,w*h,i++));
            }
            if(variants.Count==0)throw new InvalidDataException("A photo is unavailable. Try a fresh public post link.");photos.Add(variants.OrderBy(v=>v.Uncropped).ThenBy(v=>v.Unscaled).ThenBy(v=>v.Area).ThenBy(v=>v.Position).Last().Photo);
        }
        if(photos.Count==0)throw new InstagramVideoPostException();return photos.ToArray();
    }
    /// The 1-based playlist items of a post's videos, so video and audio downloads skip its photos;
    /// null when the link is a single video rather than a carousel. A post without videos is refused.
    public static int[]? InstagramVideoItems(string json)
    {
        using var doc=JsonDocument.Parse(json);var root=doc.RootElement;
        if(!root.TryGetProperty("entries",out var collection)||collection.ValueKind!=JsonValueKind.Array)return IsVideo(root)?null:throw new InvalidDataException("This post has no videos. Choose photos to download it.");
        var entries=collection.EnumerateArray().ToArray();if(entries.Length==0||entries.Length>50)throw new InvalidDataException("Choose one Instagram post with up to 50 items.");
        var items=Enumerable.Range(1,entries.Length).Where(n=>IsVideo(entries[n-1])).ToArray();return items.Length>0?items:throw new InvalidDataException("This post has no videos. Choose photos to download it.");
    }
    /// The metadata of a post's first video item, or of the post itself when it is a single item.
    public static string InstagramVideoEntry(string json)
    {
        var items=InstagramVideoItems(json);if(items is null)return json;
        using var doc=JsonDocument.Parse(json);return doc.RootElement.GetProperty("entries")[items[0]-1].GetRawText();
    }
    private static bool IsVideo(JsonElement entry)=>entry.ValueKind==JsonValueKind.Object&&(entry.TryGetProperty("duration",out var duration)&&duration.ValueKind==JsonValueKind.Number&&duration.TryGetDouble(out var seconds)&&seconds>0||entry.TryGetProperty("formats",out var formats)&&formats.ValueKind==JsonValueKind.Array&&formats.EnumerateArray().Any(f=>f.ValueKind==JsonValueKind.Object&&f.TryGetProperty("url",out _)));
    public static Task<string> DownloadImageAsync(string url,string directory,IProgress<OperationProgress>? progress,CancellationToken token,string name="Image")
        =>DownloadImageCoreAsync(url,directory,progress,token,name,HttpClient.DefaultProxy);
    internal static HttpClient CreateImageClient(IWebProxy? localEgressProxy,CookieContainer cookies,Func<string,CancellationToken,Task<IPAddress[]>>? resolveOverride=null)
    {
        var handler=localEgressProxy is not null
            ?new SocketsHttpHandler{AllowAutoRedirect=false,ConnectTimeout=TimeSpan.FromSeconds(30),UseCookies=true,CookieContainer=cookies,UseProxy=true,Proxy=localEgressProxy}
            :new SocketsHttpHandler
            {
                AllowAutoRedirect=false,
                ConnectTimeout=TimeSpan.FromSeconds(30),
                UseCookies=true,
                CookieContainer=cookies,
                UseProxy=false,
                ConnectCallback=async(context,ct)=>
                {
                    var resolver=resolveOverride??WebDownload.ResolvePublicAddressesAsync;
                    var addresses=await resolver(context.DnsEndPoint.Host,ct);
                    var socket=new Socket(SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
                    try{await socket.ConnectAsync(addresses,context.DnsEndPoint.Port,ct);return new NetworkStream(socket,ownsSocket:true);}
                    catch{socket.Dispose();throw;}
                }
            };
        var client=new HttpClient(handler){Timeout=TimeSpan.FromMinutes(10)};
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Nashi");
        return client;
    }
    internal static async Task<string> DownloadImageCoreAsync(string url,string directory,IProgress<OperationProgress>? progress,CancellationToken token,string name,IWebProxy? systemProxy,Func<string,CancellationToken,Task<IPAddress[]>>? resolveOverride=null)
    {
        var uri=WebDownload.Validate(url);
        var cookies=new CookieContainer();
        HttpClient? directClient=null;
        HttpClient? proxiedClient=null;
        (string Scheme,string Host,int Port,string? User,string? Pass)? activeUpstream=null;
        PublicEgressProxy? egress=null;
        HttpResponseMessage? response=null;
        try
        {
            for(var n=0;n<6;n++)
            {
                HttpClient client;
                if(PublicEgressProxy.ResolveSystemProxy(uri,systemProxy) is { } selectedProxy)
                {
                    var nextUpstream=(selectedProxy.Scheme,selectedProxy.Uri.DnsSafeHost.ToLowerInvariant(),selectedProxy.Port,selectedProxy.Credentials?.UserName,selectedProxy.Credentials?.Password);
                    if(activeUpstream is not null&&activeUpstream!=nextUpstream)
                    {
                        proxiedClient?.Dispose();
                        proxiedClient=null;
                    }
                    egress??=PublicEgressProxy.Start(resolveOverride,systemProxyOverride:systemProxy);
                    egress.PinUpstreamProxy(selectedProxy);
                    proxiedClient??=CreateImageClient(egress.AsWebProxy(),cookies);
                    activeUpstream=nextUpstream;
                    client=proxiedClient;
                }
                else
                {
                    directClient??=CreateImageClient(null,cookies,resolveOverride);
                    client=directClient;
                }
                try
                {
                    response=await client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,token);
                }
                catch(HttpRequestException)when(egress?.TunnelPolicyBlockedPort is int blockedPort)
                {
                    throw TunnelPolicyException(uri.Scheme,blockedPort);
                }
                if((int)response.StatusCode is >=300 and <400&&response.Headers.Location is {} location)
                {
                    var next=location.IsAbsoluteUri?location:new Uri(uri,location);
                    WebDownload.Validate(next.AbsoluteUri);
                    if(uri.Scheme=="https"&&next.Scheme!="https")throw new InvalidDataException("The media server redirected to an insecure URL.");
                    response.Dispose();response=null;uri=next;continue;
                }
                break;
            }
            if(response is null)throw new IOException("Too many image redirects.");
            if((int)response.StatusCode==403&&egress?.TunnelPolicyBlockedPort is int rejectedPort)
                throw TunnelPolicyException(uri.Scheme,rejectedPort);
            response.EnsureSuccessStatusCode();var mime=response.Content.Headers.ContentType?.MediaType??"";var extension=ImageExtension(mime)??throw new InvalidDataException("This link did not return a downloadable image.");
            var length=response.Content.Headers.ContentLength;if(length>200_000_000)throw new InvalidDataException("Image exceeds 200 MB.");var file=SafePaths.Unique(directory,name+"."+extension);await using(var source=await response.Content.ReadAsStreamAsync(token))await using(var target=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true)){var buffer=new byte[81920];long total=0;int count;while((count=await source.ReadAsync(buffer,token))>0){total+=count;if(total>200_000_000)throw new InvalidDataException("Image exceeds 200 MB.");await target.WriteAsync(buffer.AsMemory(0,count),token);progress?.Report(new(length is >0?(double)total/length.Value*.98:null,"Downloading image…"));}if(total==0||length is {} expected&&total!=expected)throw new IOException("The image download ended early.");}return file;
        }
        finally
        {
            response?.Dispose();
            directClient?.Dispose();
            proxiedClient?.Dispose();
            if(egress is not null)await egress.DisposeAsync();
        }
    }
    private static InvalidDataException TunnelPolicyException(string scheme,int port)
        =>new(scheme=="http"
            ?$"The system proxy blocked tunneling to plain HTTP port {port}. Try the HTTPS link instead."
            :$"The system proxy blocked tunneling to port {port}.");
    public static async Task<string> YoutubeThumbnail(string id,string directory,IProgress<OperationProgress>? progress,CancellationToken token)
    {
        if(!Regex.IsMatch(id,@"^[A-Za-z0-9_-]{11}$",RegexOptions.None,TimeSpan.FromSeconds(1)))throw new ArgumentException("Invalid YouTube video ID.");
        string? fallback=null;foreach(var quality in new[]{"maxresdefault","sddefault","hq720","hqdefault"})
        {
            token.ThrowIfCancellationRequested();string? file=null;try{file=await DownloadImageAsync("https://i.ytimg.com/vi/"+id+"/"+quality+".jpg",directory,progress,token,"YouTube "+id);using var image=PhotoCodec.Read(file);if(image.Width>=640){if(fallback is not null)File.Delete(fallback);return file;}if(image.Width<=120){File.Delete(file);continue;}if(fallback is not null)File.Delete(fallback);fallback=file;}
            catch(HttpRequestException){if(file is not null&&File.Exists(file))File.Delete(file);}
        }return fallback??throw new IOException("No usable YouTube thumbnail was found.");
    }
    /// Content types compare case-insensitively, and the common image/jpg and image/pjpeg aliases count as JPEG, as on the Mac.
    internal static string? ImageExtension(string mime)=>mime.ToLowerInvariant() switch{"image/png"=>"png","image/bmp"=>"bmp","image/tiff"=>"tiff","image/jpeg" or "image/jpg" or "image/pjpeg"=>"jpg","image/webp"=>"webp","image/avif"=>"avif","image/gif"=>"gif","image/heic" or "image/heif"=>"heic","image/svg+xml"=>"svg",_=>null};
}
