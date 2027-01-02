using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;

namespace AudioDrive {
    // Windows 10 Schannel cannot negotiate TLS 1.3. The compatibility path
    // provides TLS only. Windows still decides which certificate chains to trust.
    sealed class MapTlsConnection : IDisposable {
        readonly Uri source;
        TcpClient socket;
        HttpClient proxyClient,client;
        HttpResponseMessage tunnel;
        CancellationTokenRegistration stop;
        internal string Rejection {get;private set;}
        internal MapTlsConnection(Uri source) { this.source=source; }

        async Task<Stream> OpenTunnel(CancellationToken token) {
            var proxy=HttpClient.DefaultProxy;
            var via=proxy.IsBypassed(source) ? null : proxy.GetProxy(source);
            if(via==null || via==source) {
                socket=new TcpClient();
                await socket.ConnectAsync(source.IdnHost,source.Port,token).ConfigureAwait(false);
                return socket.GetStream();
            }
            // Never silently bypass an explicitly configured proxy.
            if(via.Scheme!=Uri.UriSchemeHttp && via.Scheme!=Uri.UriSchemeHttps)
                throw new IOException("Unsupported proxy type.");
            proxyClient=new HttpClient(new SocketsHttpHandler {UseProxy=false,UseCookies=false,AllowAutoRedirect=false});
            using var connect=new HttpRequestMessage(HttpMethod.Connect,via);
            connect.Headers.Host=source.IdnHost+":"+source.Port;
            tunnel=await proxyClient.SendAsync(connect,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            tunnel.EnsureSuccessStatusCode();
            return await tunnel.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        }

        internal async Task<HttpResponseMessage> Send(CancellationToken token) {
            if(source.Scheme!=Uri.UriSchemeHttps || source.UserInfo.Length!=0) throw new AuthenticationException();
            var transport=await OpenTunnel(token).ConfigureAwait(false);
            // Bouncy Castle's handshake and record reads are synchronous. Closing
            // the underlying transport also interrupts a blocked handshake/read.
            stop=token.Register(transport.Dispose);
            var tls=new TlsClientProtocol(transport);
            tls.Connect(new MapClient(source.IdnHost,reason=>Rejection=reason));
            token.ThrowIfCancellationRequested();

            // HTTP framing only, over the already authenticated stream. There is
            // no dialer here, no proxy and no automatic redirection. The synthetic
            // URI prevents SocketsHttpHandler from adding a second TLS layer.
            var stream=tls.Stream;
            client=new HttpClient(new SocketsHttpHandler {
                AllowAutoRedirect=false,UseProxy=false,UseCookies=false,
                ConnectCallback=(_,_)=>ValueTask.FromResult(Interlocked.Exchange(ref stream,null)
                    ?? throw new IOException("The map connection was closed."))
            }) {Timeout=Timeout.InfiniteTimeSpan};
            using var request=new HttpRequestMessage(HttpMethod.Get,new Uri("http://localhost"+source.PathAndQuery));
            request.Headers.Host=source.Authority;
            request.Headers.UserAgent.ParseAdd("AudioDrive/"+Updates.VersionText);
            return await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        }

        public void Dispose() {
            stop.Dispose();
            client?.Dispose();
            tunnel?.Dispose();
            proxyClient?.Dispose();
            socket?.Dispose();
        }

        internal static string Validate(string host,X509Certificate2 leaf,X509Certificate2Collection intermediates) {
            if(!leaf.MatchesHostname(host,allowCommonName:false))
                return MapTransport.CheckCertificate(SslPolicyErrors.RemoteCertificateNameMismatch,null);
            using var chain=new X509Chain();
            chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1")); // TLS server authentication
            chain.ChainPolicy.ExtraStore.AddRange(intermediates);
            chain.ChainPolicy.UrlRetrievalTimeout=TimeSpan.FromSeconds(5);
            chain.ChainPolicy.RevocationMode=X509RevocationMode.Online;
            return chain.Build(leaf) ? null : MapTransport.CheckCertificate(SslPolicyErrors.RemoteCertificateChainErrors,chain);
        }

        sealed class MapClient : DefaultTlsClient,TlsAuthentication {
            readonly string host;
            readonly Action<string> reject;
            internal MapClient(string host,Action<string> reject):base(new BcTlsCrypto()) {
                this.host=host;
                this.reject=reject;
            }
            protected override ProtocolVersion[] GetSupportedVersions() => new[]{ProtocolVersion.TLSv13};
            protected override IList<ServerName> GetSniServerNames() =>
                new[]{new ServerName(NameType.host_name,Encoding.ASCII.GetBytes(host))};
            public override TlsAuthentication GetAuthentication() => this;
            public TlsCredentials GetClientCredentials(Org.BouncyCastle.Tls.CertificateRequest request) => null;
            public void NotifyServerCertificate(TlsServerCertificate server) {
                var certs=server.Certificate;
                if(certs==null || certs.IsEmpty) throw new TlsFatalAlert(AlertDescription.bad_certificate);
                var intermediates=new X509Certificate2Collection();
                try {
                    using var leaf=X509CertificateLoader.LoadCertificate(certs.GetCertificateAt(0).GetEncoded());
                    for(int i=1;i<certs.Length;i++)
                        intermediates.Add(X509CertificateLoader.LoadCertificate(certs.GetCertificateAt(i).GetEncoded()));
                    var failure=Validate(host,leaf,intermediates);
                    if(failure==null) return;
                    reject(failure);
                    throw new TlsFatalAlert(AlertDescription.bad_certificate);
                } finally {
                    foreach(var cert in intermediates) cert.Dispose();
                }
            }
        }
    }
}
