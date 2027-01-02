using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using AudioDrive;

static class MapTransportSmoke {
    static void Check(bool ok,string reason) {
        if(!ok) throw new InvalidOperationException("Map download: "+reason);
    }

    sealed class Reply(Func<HttpRequestMessage,HttpResponseMessage> answer) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token) =>
            Task.FromResult(answer(request));
    }

    static readonly Uri endpoint=new("https://maps.example.invalid/region/latest.osm.pbf");
    static async Task Simulate(string path,Func<HttpRequestMessage,HttpResponseMessage> answer,string rejection=null) {
        using var client=new HttpClient(new Reply(answer));
        await MapTransport.Download(endpoint,path,null,CancellationToken.None,client,()=>rejection);
    }
    static HttpResponseMessage Redirect(string url) {
        var reply=new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
        reply.Headers.Location=new Uri(url,UriKind.RelativeOrAbsolute);
        return reply;
    }
    static async Task Responses(string dir) {
        string path=Path.Combine(dir,"stream.part");
        int calls=0;
        await Simulate(path,request=>{
            Check(request.RequestUri.Scheme=="https" && request.Headers.UserAgent.Count>0,"HTTPS and agent");
            if(++calls==1) return Redirect("today.osm.pbf");
            Check(request.RequestUri.AbsolutePath=="/region/today.osm.pbf","relative redirect");
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(new byte[]{4,5,6})};
        });
        Check(calls==2 && File.ReadAllBytes(path).Length==3,"stream response");
        File.Delete(path);
        foreach(var destination in new[]{"http://maps.example.invalid/plain","https://user@maps.example.invalid/","latest.osm.pbf"}) {
            calls=0;
            try {
                await Simulate(path,_=>{calls++;return Redirect(destination);});
                throw new Exception("Expected a rejected redirect");
            } catch(InvalidDataException) {}
            Check(calls==(destination.StartsWith("latest") ? 7 : 1) && !File.Exists(path),"no downgrade, credentials or redirect loop");
        }
        try {
            await Simulate(path,_=>new HttpResponseMessage(HttpStatusCode.NotFound));
            throw new Exception("Expected HTTP failure");
        } catch(IOException e) { Check(e.Message.Contains("404") && !File.Exists(path),"status retained"); }
        try {
            await Simulate(path,_=>{
                var content=new ByteArrayContent(new byte[]{1,2});
                content.Headers.ContentLength=20;
                return new HttpResponseMessage(HttpStatusCode.OK){Content=content};
            });
            throw new Exception("Expected partial download failure");
        } catch(IOException e) { Check(e.Message.Contains("incomplete"),"short content caught"); }
        File.Delete(path);
        try {
            await Simulate(path,_=>throw new HttpRequestException(HttpRequestError.SecureConnectionError,"TLS refused"),"Certificate rejected");
            throw new Exception("Expected certificate failure");
        } catch(IOException e) { Check(e.Message=="Certificate rejected" && !File.Exists(path),"never retry rejected certificates"); }
    }
    static X509Certificate2 SelfSigned() {
        using var key=RSA.Create(2048);
        var req=new CertificateRequest("CN=localhost",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var names=new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        req.CertificateExtensions.Add(names.Build());
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1),DateTimeOffset.UtcNow.AddHours(2));
    }
    static void Certificates() {
        using var cert=SelfSigned();
        Check(MapTlsConnection.Validate("localhost",cert,new()).Contains("doesn’t trust"),"untrusted issuer");
        Check(MapTlsConnection.Validate("example.invalid",cert,new()).Contains("doesn’t match"),"wrong host");
        foreach(var flags in new[]{X509ChainStatusFlags.NotTimeValid,X509ChainStatusFlags.PartialChain,
            X509ChainStatusFlags.Revoked,X509ChainStatusFlags.OfflineRevocation}) {
            var text=MapTransport.CertificateError(SslPolicyErrors.RemoteCertificateChainErrors,flags);
            LocalizationSmoke.English(text);
            Check(!text.Contains("Unknown") && text.Length>20,"certificate error translated");
        }
        Check(MapTransport.CheckCertificate(SslPolicyErrors.None,null)==null,"accepted native validation");
    }
    static async Task CancelHandshake(string folder) {
        using var endpoint=new TcpListener(IPAddress.Loopback,0);
        endpoint.Start();
        var address=new Uri("https://127.0.0.1:"+((IPEndPoint)endpoint.LocalEndpoint).Port+"/map");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        string path=Path.Combine(folder,"cancelled.pbf");
        var download=DownloadScreen.Download(address,path,null,stop.Token);
        using var peer=await endpoint.AcceptTcpClientAsync(limit.Token);
        stop.Cancel();
        try { await download.WaitAsync(limit.Token); throw new Exception("Expected cancellation"); }
        catch(OperationCanceledException) when(!limit.IsCancellationRequested) {}
        Check(!File.Exists(path) && Directory.GetFiles(folder,"*.part").Length==0,"cancelled download left no files");
    }
    internal static void Run() {
        string previous=GameLanguage.Code;
        var temp=Directory.CreateTempSubdirectory("AudioDrive-map-transport-");
        try {
            GameLanguage.UseForSession("en");
            Certificates();
            Task.Run(async ()=>{await Responses(temp.FullName);await CancelHandshake(temp.FullName);}).GetAwaiter().GetResult();
            GameLanguage.UseForSession("ru");
            Check(MapTransport.CertificateError(SslPolicyErrors.RemoteCertificateChainErrors,
                X509ChainStatusFlags.NotTimeValid).Contains("часовой пояс"),"localized time advice");
        } finally { GameLanguage.UseForSession(previous); temp.Delete(true); }
    }
}
