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
    private readonly Task acceptTask;

    private PublicEgressProxy(
        TcpListener listener,
        string secret,
        Func<string,CancellationToken,Task<IPAddress[]>> resolveAsync,
        Func<IPAddress[],int,CancellationToken,Task<Stream>>? connectOverride)
    {
        this.listener=listener;
        expectedAuth=Encoding.ASCII.GetBytes("Basic "+Convert.ToBase64String(Encoding.ASCII.GetBytes("nashi:"+secret)));
        this.resolveAsync=resolveAsync;
        this.connectOverride=connectOverride;
        Port=((IPEndPoint)listener.LocalEndpoint).Port;
        ProxyUrl=$"http://nashi:{secret}@127.0.0.1:{Port}";
        acceptTask=Task.Run(AcceptLoopAsync);
    }

    internal int Port{get;}
    internal string ProxyUrl{get;}

    internal static PublicEgressProxy Start(
        Func<string,CancellationToken,Task<IPAddress[]>>? resolveOverride=null,
        Func<IPAddress[],int,CancellationToken,Task<Stream>>? connectOverride=null)
    {
        var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        var secret=Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        return new PublicEgressProxy(listener,secret,resolveOverride??WebDownload.ResolvePublicAddressesAsync,connectOverride);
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
            addresses=await resolveAsync(targetUri.DnsSafeHost,token);
        }
        catch(Exception error)when(error is ArgumentException or SocketException)
        {
            await SendStatusAsync(clientStream,"403 Forbidden",token);
            return;
        }
        if(addresses.Length==0||addresses.Any(a=>!WebDownload.IsPublicAddress(a)))
        {
            await SendStatusAsync(clientStream,"403 Forbidden",token);
            return;
        }
        var systemProxy=SystemProxyUri(targetUri);
        if(systemProxy is not null&&connectOverride is null)
        {
            await using var upstream=await ConnectUpstreamHostAsync(systemProxy.DnsSafeHost,systemProxy.Port,token);
            var req=Encoding.ASCII.GetBytes($"CONNECT {authority} HTTP/1.1\r\nHost: {authority}\r\nConnection: keep-alive\r\n\r\n");
            await upstream.WriteAsync(req,token);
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
            addresses=await resolveAsync(targetUri.DnsSafeHost,token);
        }
        catch(Exception error)when(error is ArgumentException or SocketException)
        {
            await SendStatusAsync(clientStream,"403 Forbidden",token);
            return;
        }
        if(addresses.Length==0||addresses.Any(a=>!WebDownload.IsPublicAddress(a)))
        {
            await SendStatusAsync(clientStream,"403 Forbidden",token);
            return;
        }
        var systemProxy=SystemProxyUri(targetUri);
        var forwardDirect=systemProxy is null||connectOverride is not null;
        await using var upstream=forwardDirect
            ?await OpenValidatedStreamAsync(addresses,targetUri.Port,token)
            :await ConnectUpstreamHostAsync(systemProxy!.DnsSafeHost,systemProxy.Port,token);
        var builder=new StringBuilder();
        builder.Append(method).Append(' ').Append(forwardDirect?targetUri.PathAndQuery:targetUri.AbsoluteUri).Append(' ').Append(version).Append("\r\n");
        foreach(var line in headers)
        {
            if(string.IsNullOrEmpty(line))continue;
            var colon=line.IndexOf(':');
            var name=colon>0?line[..colon].Trim():"";
            if(name.Equals("Proxy-Authorization",StringComparison.OrdinalIgnoreCase)||
               (forwardDirect&&name.Equals("Proxy-Connection",StringComparison.OrdinalIgnoreCase)))
                continue;
            builder.Append(line).Append("\r\n");
        }
        builder.Append("\r\n");
        await upstream.WriteAsync(Encoding.Latin1.GetBytes(builder.ToString()),token);
        if(!remainder.IsEmpty)await upstream.WriteAsync(remainder,token);
        await RelayBothAsync(clientStream,upstream,token);
    }

    private async Task<Stream> OpenValidatedStreamAsync(IPAddress[] addresses,int port,CancellationToken token)
    {
        if(connectOverride is not null)return await connectOverride(addresses,port,token);
        var socket=new Socket(SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        try{await socket.ConnectAsync(addresses,port,token);return new NetworkStream(socket,ownsSocket:true);}
        catch{socket.Dispose();throw;}
    }

    private static async Task<Stream> ConnectUpstreamHostAsync(string host,int port,CancellationToken token)
    {
        var socket=new Socket(SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        try{await socket.ConnectAsync(host,port,token);return new NetworkStream(socket,ownsSocket:true);}
        catch{socket.Dispose();throw;}
    }

    private static Uri? SystemProxyUri(Uri targetUri)
    {
        var proxy=HttpClient.DefaultProxy;
        if(proxy is null||proxy.IsBypassed(targetUri))return null;
        var candidate=proxy.GetProxy(targetUri);
        if(candidate is null||Uri.Equals(candidate,targetUri))return null;
        return candidate;
    }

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
