using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
namespace Nashi.Core;

internal sealed class PublicEgressProxy:IAsyncDisposable
{
    private readonly TcpListener listener;
    private readonly byte[] expectedAuth;
    private readonly CancellationTokenSource cts=new();
    private readonly Func<string,CancellationToken,Task<IPAddress[]>> resolveAsync;
    private readonly Func<IPAddress[],int,CancellationToken,Task<Stream>>? connectOverride;
    private readonly IWebProxy? systemProxy;
    private readonly Task acceptTask;
    private readonly string secret;

    private PublicEgressProxy(
        TcpListener listener,
        string secret,
        Func<string,CancellationToken,Task<IPAddress[]>> resolveAsync,
        Func<IPAddress[],int,CancellationToken,Task<Stream>>? connectOverride,
        IWebProxy? systemProxy)
    {
        this.listener=listener;
        this.secret=secret;
        expectedAuth=Encoding.ASCII.GetBytes("Basic "+Convert.ToBase64String(Encoding.ASCII.GetBytes("nashi:"+secret)));
        this.resolveAsync=resolveAsync;
        this.connectOverride=connectOverride;
        this.systemProxy=systemProxy;
        Port=((IPEndPoint)listener.LocalEndpoint).Port;
        ProxyUrl=$"http://nashi:{secret}@127.0.0.1:{Port}";
        acceptTask=Task.Run(AcceptLoopAsync);
    }

    internal int Port{get;}
    internal string ProxyUrl{get;}
    internal IWebProxy AsWebProxy()=>new WebProxy(new Uri($"http://127.0.0.1:{Port}"),BypassOnLocal:false,BypassList:null,new NetworkCredential("nashi",secret));

    internal static PublicEgressProxy Start(
        Func<string,CancellationToken,Task<IPAddress[]>>? resolveOverride=null,
        Func<IPAddress[],int,CancellationToken,Task<Stream>>? connectOverride=null,
        IWebProxy? systemProxyOverride=null)
    {
        var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        var secret=Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var activeProxy=systemProxyOverride??(connectOverride is null?HttpClient.DefaultProxy:null);
        return new PublicEgressProxy(listener,secret,resolveOverride??WebDownload.ResolvePublicAddressesAsync,connectOverride,activeProxy);
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while(!cts.IsCancellationRequested)
            {
                var client=await listener.AcceptTcpClientAsync(cts.Token);
                _ = Task.Run(()=>HandleClientAsync(client),cts.Token);
            }
        }
        catch(OperationCanceledException){}
        catch(ObjectDisposedException){}
        catch(SocketException){}
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using(client)
        await using(var stream=client.GetStream())
        {
            try
            {
                var (headerText,remainder)=await ReadHeaderAsync(stream,cts.Token);
                if(headerText is null)return;
                var lines=headerText.Split("\r\n");
                var requestLine=lines[0].Split(' ',3);
                if(requestLine.Length<3){await SendStatusAsync(stream,"400 Bad Request",cts.Token);return;}
                var (method,target,version)=(requestLine[0],requestLine[1],requestLine[2]);
                if(!Authorized(lines.Skip(1)))
                {
                    var reply="HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"Nashi\"\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(reply),cts.Token);
                    return;
                }
                if(string.Equals(method,"CONNECT",StringComparison.OrdinalIgnoreCase))
                {
                    await HandleConnectAsync(stream,target,cts.Token);
                    return;
                }
                await HandleHttpAsync(stream,method,target,version,lines.Skip(1),remainder,cts.Token);
            }
            catch(OperationCanceledException){}
            catch(IOException){}
            catch(SocketException){}
        }
    }

    private bool Authorized(IEnumerable<string> headers)
    {
        foreach(var line in headers)
        {
            var colon=line.IndexOf(':');
            if(colon<=0)continue;
            if(line[..colon].Trim().Equals("Proxy-Authorization",StringComparison.OrdinalIgnoreCase))
            {
                var value=Encoding.ASCII.GetBytes(line[(colon+1)..].Trim());
                return value.Length==expectedAuth.Length&&CryptographicOperations.FixedTimeEquals(value,expectedAuth);
            }
        }
        return false;
    }

    private async Task HandleConnectAsync(Stream clientStream,string authority,CancellationToken token)
    {
        if(!TryParseConnectTarget(authority,out var host,out var port))
        {
            await SendStatusAsync(clientStream,"400 Bad Request",token);
            return;
        }
        Uri targetUri;
        IPAddress[] addresses;
        try
        {
            targetUri=WebDownload.Validate($"https://{(host.Contains(':')?$"[{host}]":host)}:{port}");
            addresses=await ResolveValidatedAsync(targetUri.DnsSafeHost,token);
        }
        catch(Exception error)when(error is ArgumentException or SocketException)
        {
            await SendStatusAsync(clientStream,"403 Forbidden",token);
            return;
        }
        var upstreamProxy=ResolveSystemProxy(targetUri,systemProxy);
        if(upstreamProxy is not null&&connectOverride is null)
        {
            var channel=await TryOpenUpstreamConnectAsync(addresses,port,upstreamProxy,token);
            if(channel is null)
            {
                await SendStatusAsync(clientStream,"502 Bad Gateway",token);
                return;
            }
            await using var upstream=channel.Value.Stream;
            await clientStream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(),token);
            if(!channel.Value.Remainder.IsEmpty)await clientStream.WriteAsync(channel.Value.Remainder,token);
            await RelayBothAsync(clientStream,upstream,token);
            return;
        }
        await using var targetStream=await OpenValidatedStreamAsync(addresses,port,token);
        await clientStream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(),token);
        await RelayBothAsync(clientStream,targetStream,token);
    }

    private async Task HandleHttpAsync(Stream clientStream,string method,string target,string version,IEnumerable<string> headers,ReadOnlyMemory<byte> remainder,CancellationToken token)
    {
        Uri targetUri;
        IPAddress[] addresses;
        try
        {
            targetUri=WebDownload.Validate(target);
            addresses=await ResolveValidatedAsync(targetUri.DnsSafeHost,token);
        }
        catch(Exception error)when(error is ArgumentException or SocketException)
        {
            await SendStatusAsync(clientStream,"403 Forbidden",token);
            return;
        }
        var upstreamProxy=connectOverride is null?ResolveSystemProxy(targetUri,systemProxy):null;
        var opened=await OpenHttpChannelAsync(addresses,targetUri.Port,upstreamProxy,token);
        if(opened is null)
        {
            await SendStatusAsync(clientStream,"502 Bad Gateway",token);
            return;
        }
        await using var upstream=opened.Value.Stream;
        var useOriginForm=opened.Value.IsOriginTunnel;
        var pinnedHost=FormatUriHost(opened.Value.PinnedIp);
        var pinnedAuthority=targetUri.IsDefaultPort?pinnedHost:$"{pinnedHost}:{targetUri.Port}";
        var requestTarget=useOriginForm?targetUri.PathAndQuery:$"{targetUri.Scheme}://{pinnedAuthority}{targetUri.PathAndQuery}";
        var builder=new StringBuilder();
        builder.Append(method).Append(' ').Append(requestTarget).Append(' ').Append(version).Append("\r\n");
        var hasHostHeader=false;
        foreach(var line in headers)
        {
            if(string.IsNullOrEmpty(line))continue;
            var colon=line.IndexOf(':');
            var name=colon>0?line[..colon].Trim():"";
            if(name.Equals("Proxy-Authorization",StringComparison.OrdinalIgnoreCase)||
               name.Equals("Proxy-Connection",StringComparison.OrdinalIgnoreCase)||
               name.Equals("Connection",StringComparison.OrdinalIgnoreCase))
                continue;
            if(name.Equals("Host",StringComparison.OrdinalIgnoreCase))hasHostHeader=true;
            builder.Append(line).Append("\r\n");
        }
        if(!hasHostHeader)builder.Append("Host: ").Append(targetUri.Authority).Append("\r\n");
        if(!useOriginForm&&BasicProxyAuthHeader(upstreamProxy?.Credentials) is { } authHeader)
            builder.Append("Proxy-Authorization: ").Append(authHeader).Append("\r\n");
        builder.Append("Connection: close\r\n\r\n");
        await upstream.WriteAsync(Encoding.Latin1.GetBytes(builder.ToString()),token);
        if(!remainder.IsEmpty)await upstream.WriteAsync(remainder,token);
        await RelayBothAsync(clientStream,upstream,token);
    }

    private async Task<IPAddress[]> ResolveValidatedAsync(string host,CancellationToken token)
    {
        var resolved=await resolveAsync(host,token);
        if(resolved.Length==0||resolved.Any(a=>!WebDownload.IsPublicAddress(a)))
            throw new ArgumentException("Target address is not public.");
        return resolved.Select(NormalizeAddress).Distinct().ToArray();
    }

    private async Task<Stream> OpenValidatedStreamAsync(IPAddress[] addresses,int port,CancellationToken token)
    {
        if(connectOverride is not null)return await connectOverride(addresses,port,token);
        var socket=new Socket(SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        try{await socket.ConnectAsync(addresses,port,token);return new NetworkStream(socket,ownsSocket:true);}
        catch{socket.Dispose();throw;}
    }

    private static async Task<Stream> ConnectUpstreamHostAsync(string host,int port,bool useTls,CancellationToken token)
    {
        var socket=new Socket(SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        Stream stream;
        try
        {
            await socket.ConnectAsync(host,port,token);
            stream=new NetworkStream(socket,ownsSocket:true);
        }
        catch{socket.Dispose();throw;}
        if(!useTls)return stream;
        var ssl=new System.Net.Security.SslStream(stream,leaveInnerStreamOpen:false);
        try{await ssl.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions{TargetHost=host},token);return ssl;}
        catch{await ssl.DisposeAsync();throw;}
    }

    internal sealed record UpstreamProxy(Uri Uri,string Scheme,int Port,NetworkCredential? Credentials);

    internal static UpstreamProxy? ResolveSystemProxy(Uri targetUri,IWebProxy? proxy)
    {
        if(proxy is null||proxy.IsBypassed(targetUri))return null;
        var candidate=proxy.GetProxy(targetUri);
        if(candidate is null||Uri.Equals(candidate,targetUri))return null;
        var scheme=candidate.Scheme.ToLowerInvariant();
        var port=candidate.Port>0?candidate.Port:scheme switch
        {
            "http"=>80,
            "https"=>443,
            "socks4" or "socks4a" or "socks5" or "socks5h"=>1080,
            _=>-1
        };
        if(port<=0||string.IsNullOrWhiteSpace(candidate.DnsSafeHost))return null;
        NetworkCredential? creds=null;
        if(!string.IsNullOrEmpty(candidate.UserInfo))
        {
            var sep=candidate.UserInfo.IndexOf(':');
            var user=Uri.UnescapeDataString(sep>=0?candidate.UserInfo[..sep]:candidate.UserInfo);
            var pass=sep>=0?Uri.UnescapeDataString(candidate.UserInfo[(sep+1)..]):"";
            if(!string.IsNullOrEmpty(user))creds=new NetworkCredential(user,pass);
        }
        creds??=proxy.Credentials?.GetCredential(candidate,"Basic");
        return new UpstreamProxy(candidate,scheme,port,creds);
    }

    private async Task<(Stream Stream,ReadOnlyMemory<byte> Remainder)?> TryOpenUpstreamConnectAsync(IPAddress[] addresses,int port,UpstreamProxy proxy,CancellationToken token)
    {
        foreach(var ip in SelectAddressesForScheme(addresses,proxy.Scheme))
        {
            Stream? stream=null;
            try
            {
                if(proxy.Scheme is "socks5" or "socks5h")
                {
                    stream=await ConnectUpstreamHostAsync(proxy.Uri.DnsSafeHost,proxy.Port,false,token);
                    await HandshakeSocks5Async(stream,ip,port,proxy.Credentials,token);
                    return (stream,ReadOnlyMemory<byte>.Empty);
                }
                if(proxy.Scheme is "socks4" or "socks4a")
                {
                    stream=await ConnectUpstreamHostAsync(proxy.Uri.DnsSafeHost,proxy.Port,false,token);
                    await HandshakeSocks4Async(stream,ip,port,proxy.Credentials,token);
                    return (stream,ReadOnlyMemory<byte>.Empty);
                }
                if(proxy.Scheme is "http" or "https")
                {
                    stream=await ConnectUpstreamHostAsync(proxy.Uri.DnsSafeHost,proxy.Port,proxy.Scheme=="https",token);
                    var authority=FormatAuthority(ip,port);
                    var req=new StringBuilder();
                    req.Append($"CONNECT {authority} HTTP/1.1\r\nHost: {authority}\r\n");
                    if(BasicProxyAuthHeader(proxy.Credentials) is { } authHeader)
                        req.Append($"Proxy-Authorization: {authHeader}\r\n");
                    req.Append("Connection: keep-alive\r\n\r\n");
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(req.ToString()),token);
                    var (header,remainder)=await ReadHeaderAsync(stream,token);
                    if(IsSuccessConnectStatus(header))
                        return (stream,remainder);
                }
            }
            catch(OperationCanceledException)when(token.IsCancellationRequested)
            {
                if(stream is not null)await stream.DisposeAsync();
                throw;
            }
            catch{}
            if(stream is not null)await stream.DisposeAsync();
        }
        return null;
    }

    private async Task<(Stream Stream,bool IsOriginTunnel,IPAddress PinnedIp)?> OpenHttpChannelAsync(IPAddress[] addresses,int port,UpstreamProxy? proxy,CancellationToken token)
    {
        if(proxy is null)
            return (await OpenValidatedStreamAsync(addresses,port,token),true,addresses[0]);
        foreach(var ip in SelectAddressesForScheme(addresses,proxy.Scheme))
        {
            Stream? stream=null;
            try
            {
                if(proxy.Scheme is "socks5" or "socks5h")
                {
                    stream=await ConnectUpstreamHostAsync(proxy.Uri.DnsSafeHost,proxy.Port,false,token);
                    await HandshakeSocks5Async(stream,ip,port,proxy.Credentials,token);
                    return (stream,true,ip);
                }
                if(proxy.Scheme is "socks4" or "socks4a")
                {
                    stream=await ConnectUpstreamHostAsync(proxy.Uri.DnsSafeHost,proxy.Port,false,token);
                    await HandshakeSocks4Async(stream,ip,port,proxy.Credentials,token);
                    return (stream,true,ip);
                }
                if(proxy.Scheme is "http" or "https")
                {
                    stream=await ConnectUpstreamHostAsync(proxy.Uri.DnsSafeHost,proxy.Port,proxy.Scheme=="https",token);
                    return (stream,false,ip);
                }
            }
            catch(OperationCanceledException)when(token.IsCancellationRequested)
            {
                if(stream is not null)await stream.DisposeAsync();
                throw;
            }
            catch{}
            if(stream is not null)await stream.DisposeAsync();
        }
        return null;
    }

    private static IEnumerable<IPAddress> SelectAddressesForScheme(IPAddress[] addresses,string scheme)
        =>scheme is "socks4" or "socks4a"
            ?addresses.Where(a=>a.AddressFamily==AddressFamily.InterNetwork)
            :addresses;

    private static async Task HandshakeSocks5Async(Stream stream,IPAddress targetIp,int port,NetworkCredential? credentials,CancellationToken token)
    {
        var user=credentials?.UserName;
        var pass=credentials?.Password??"";
        var hasCreds=!string.IsNullOrEmpty(user);
        byte[] greeting=hasCreds?[0x05,0x02,0x00,0x02]:[0x05,0x01,0x00];
        await stream.WriteAsync(greeting,token);
        var chosen=new byte[2];
        await ReadExactAsync(stream,chosen,token);
        if(chosen[0]!=0x05)throw new IOException("Invalid SOCKS5 greeting version.");
        if(chosen[1]==0x02)
        {
            if(!hasCreds)throw new IOException("SOCKS5 proxy requested credentials.");
            var userBytes=Encoding.UTF8.GetBytes(user!);
            var passBytes=Encoding.UTF8.GetBytes(pass);
            if(userBytes.Length>255||passBytes.Length>255)throw new IOException("SOCKS5 credentials exceed maximum length.");
            var auth=new byte[3+userBytes.Length+passBytes.Length];
            auth[0]=0x01;
            auth[1]=(byte)userBytes.Length;
            userBytes.CopyTo(auth,2);
            auth[2+userBytes.Length]=(byte)passBytes.Length;
            passBytes.CopyTo(auth,3+userBytes.Length);
            await stream.WriteAsync(auth,token);
            var authReply=new byte[2];
            await ReadExactAsync(stream,authReply,token);
            if(authReply[0]!=0x01||authReply[1]!=0x00)throw new IOException("SOCKS5 authentication failed.");
        }
        else if(chosen[1]!=0x00)
        {
            throw new IOException("SOCKS5 proxy rejected authentication methods.");
        }
        var addrBytes=targetIp.GetAddressBytes();
        var atyp=targetIp.AddressFamily==AddressFamily.InterNetwork?(byte)0x01:(byte)0x04;
        var request=new byte[4+addrBytes.Length+2];
        request[0]=0x05;
        request[1]=0x01;
        request[2]=0x00;
        request[3]=atyp;
        addrBytes.CopyTo(request,4);
        request[^2]=(byte)(port>>8);
        request[^1]=(byte)(port&0xFF);
        await stream.WriteAsync(request,token);
        var header=new byte[4];
        await ReadExactAsync(stream,header,token);
        if(header[0]!=0x05||header[1]!=0x00)throw new IOException($"SOCKS5 CONNECT failed ({header[1]}).");
        var trailing=header[3] switch
        {
            0x01=>6,
            0x04=>18,
            0x03=>await ReadLengthByteAsync(stream,token)+2,
            _=>throw new IOException("Invalid SOCKS5 address type.")
        };
        await ReadExactAsync(stream,new byte[trailing],token);
    }

    private static async Task HandshakeSocks4Async(Stream stream,IPAddress ipv4,int port,NetworkCredential? credentials,CancellationToken token)
    {
        if(ipv4.AddressFamily!=AddressFamily.InterNetwork)throw new IOException("SOCKS4 proxy requires IPv4 address.");
        var userBytes=!string.IsNullOrEmpty(credentials?.UserName)?Encoding.UTF8.GetBytes(credentials.UserName):Array.Empty<byte>();
        var request=new byte[9+userBytes.Length];
        request[0]=0x04;
        request[1]=0x01;
        request[2]=(byte)(port>>8);
        request[3]=(byte)(port&0xFF);
        ipv4.GetAddressBytes().CopyTo(request,4);
        userBytes.CopyTo(request,8);
        request[^1]=0x00;
        await stream.WriteAsync(request,token);
        var reply=new byte[8];
        await ReadExactAsync(stream,reply,token);
        if(reply[1]!=0x5A)throw new IOException($"SOCKS4 CONNECT failed ({reply[1]}).");
    }

    private static async Task<int> ReadLengthByteAsync(Stream stream,CancellationToken token)
    {
        var one=new byte[1];
        await ReadExactAsync(stream,one,token);
        return one[0];
    }

    private static async Task ReadExactAsync(Stream stream,byte[] buffer,CancellationToken token)
    {
        var offset=0;
        while(offset<buffer.Length)
        {
            var n=await stream.ReadAsync(buffer.AsMemory(offset),token);
            if(n==0)throw new EndOfStreamException("Unexpected end of proxy stream.");
            offset+=n;
        }
    }

    private static bool IsSuccessConnectStatus(string? headerText)
    {
        if(string.IsNullOrWhiteSpace(headerText))return false;
        var firstLine=headerText.Split("\r\n",2)[0].Split(' ',3);
        return firstLine.Length>=2&&int.TryParse(firstLine[1],out var code)&&code is >=200 and <300;
    }

    private static string? BasicProxyAuthHeader(NetworkCredential? credentials)
        =>!string.IsNullOrEmpty(credentials?.UserName)
            ?"Basic "+Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credentials.UserName}:{credentials.Password}"))
            :null;

    private static IPAddress NormalizeAddress(IPAddress ip)=>ip.IsIPv4MappedToIPv6?ip.MapToIPv4():ip;
    private static string FormatUriHost(IPAddress ip)=>ip.AddressFamily==AddressFamily.InterNetworkV6?$"[{ip}]":ip.ToString();
    private static string FormatAuthority(IPAddress ip,int port)=>$"{FormatUriHost(ip)}:{port}";

    private static bool TryParseConnectTarget(string authority,out string host,out int port)
    {
        host="";port=0;
        if(string.IsNullOrWhiteSpace(authority))return false;
        if(authority.StartsWith('['))
        {
            var close=authority.IndexOf(']');
            if(close<=1||close+2>=authority.Length||authority[close+1]!=':')return false;
            host=authority[1..close];
            return int.TryParse(authority[(close+2)..],out port)&&port is >=1 and <=65535;
        }
        var colon=authority.LastIndexOf(':');
        if(colon<=0||colon+1>=authority.Length)return false;
        host=authority[..colon];
        return int.TryParse(authority[(colon+1)..],out port)&&port is >=1 and <=65535;
    }

    private static async Task<(string? Header,ReadOnlyMemory<byte> Remainder)> ReadHeaderAsync(Stream stream,CancellationToken token)
    {
        var buffer=new byte[16384];
        var total=0;
        while(total<buffer.Length)
        {
            var n=await stream.ReadAsync(buffer.AsMemory(total),token);
            if(n==0)return (null,ReadOnlyMemory<byte>.Empty);
            total+=n;
            var end=FindHeaderEnd(buffer.AsSpan(0,total));
            if(end>=0)return (Encoding.Latin1.GetString(buffer,0,end-4),buffer.AsMemory(end,total-end));
        }
        return (null,ReadOnlyMemory<byte>.Empty);
    }

    private static int FindHeaderEnd(ReadOnlySpan<byte> span)
    {
        for(var i=3;i<span.Length;i++)
            if(span[i-3]==13&&span[i-2]==10&&span[i-1]==13&&span[i]==10)return i+1;
        return -1;
    }

    private static async Task RelayBothAsync(Stream a,Stream b,CancellationToken token)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token);
        var up=PumpAsync(a,b,linked);
        var down=PumpAsync(b,a,linked);
        await Task.WhenAll(up,down);
    }

    private static async Task PumpAsync(Stream source,Stream destination,CancellationTokenSource linked)
    {
        try{await source.CopyToAsync(destination,81920,linked.Token);}
        catch(OperationCanceledException){}
        catch(IOException){}
        catch(ObjectDisposedException){}
        finally{linked.Cancel();}
    }

    private static Task SendStatusAsync(Stream stream,string status,CancellationToken token)
        =>stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nConnection: close\r\n\r\n"),token).AsTask();

    public async ValueTask DisposeAsync()
    {
        cts.Cancel();
        try{listener.Stop();}catch{}
        try{await acceptTask.WaitAsync(TimeSpan.FromSeconds(1));}catch{}
        cts.Dispose();
    }
}
