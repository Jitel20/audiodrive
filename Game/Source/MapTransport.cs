using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace AudioDrive {
    // A certificate rejection is final. Only a handshake failure before the
    // response can switch TLS implementations, never the selected map provider.
    static class MapTransport {
        const int MaxRedirects=6;
        static readonly TimeSpan IdleTimeout=TimeSpan.FromSeconds(40);
        internal static string ProviderHint => GameLanguage.Text(
            " Другой источник можно выбрать в настройках игры в разделе «Источник карт».",
            " To try another provider, open Settings and choose Map provider.");

        internal static string CertificateError(SslPolicyErrors errors,X509ChainStatusFlags status) {
            if((errors&SslPolicyErrors.RemoteCertificateNameMismatch)!=0)
                return GameLanguage.Text("Сертификат не соответствует адресу сервера карт. Проверьте подключение к сети.",
                    "The certificate doesn’t match the map server’s address. Check your network connection.");
            if((status&X509ChainStatusFlags.Revoked)!=0)
                return GameLanguage.Text("Сертификат сервера карт отозван.","The map server’s certificate has been revoked.");
            if((status&X509ChainStatusFlags.NotTimeValid)!=0)
                return GameLanguage.Text("Срок действия сертификата не соответствует системному времени. Проверьте дату, время и часовой пояс Windows.",
                    "The certificate isn’t valid at the current system time. Check the date, time and time zone in Windows.");
            if((status&(X509ChainStatusFlags.UntrustedRoot|X509ChainStatusFlags.PartialChain))!=0)
                return GameLanguage.Text("Windows не доверяет сертификату сервера карт. Проверьте обновления Windows и настройки сетевого фильтра или прокси.",
                    "Windows doesn’t trust the map server’s certificate. Check Windows Update and your network filter or proxy settings.");
            if((status&(X509ChainStatusFlags.OfflineRevocation|X509ChainStatusFlags.RevocationStatusUnknown))!=0)
                return GameLanguage.Text("Не удалось проверить, отозван ли сертификат сервера карт. Проверьте доступ к сети.",
                    "Couldn’t check whether the map server’s certificate has been revoked. Check your internet connection.");
            return GameLanguage.Text("Не удалось проверить сертификат сервера карт.","Couldn’t verify the map server’s certificate.");
        }

        internal static string CheckCertificate(SslPolicyErrors errors,X509Chain chain) {
            if(errors==SslPolicyErrors.None) return null;
            X509ChainStatusFlags status=0;
            if(chain!=null) foreach(var item in chain.ChainStatus) status|=item.Status;
            return CertificateError(errors,status)+ProviderHint;
        }

        static Uri Secure(Uri uri) {
            if(uri==null || !uri.IsAbsoluteUri || uri.Scheme!=Uri.UriSchemeHttps || uri.UserInfo.Length!=0)
                throw new InvalidDataException(GameLanguage.Text("Источник карты требует защищённого соединения.",
                    "The map provider must use HTTPS."));
            return uri;
        }

        internal static Uri Redirect(Uri current,Uri location,int count) {
            if(location==null || count>=MaxRedirects || !Uri.TryCreate(current,location,out var next))
                throw new InvalidDataException(GameLanguage.Text("Некорректное перенаправление на сервере карт.",
                    "The map server returned an invalid redirect."));
            return Secure(next);
        }

        internal static bool HandshakeFailure(HttpRequestException error) =>
            error.HttpRequestError==HttpRequestError.SecureConnectionError || error.InnerException is AuthenticationException;

        internal static async Task Copy(Uri source,string temp,IProgress<string> progress,CancellationToken token) {
            string rejection=null;
            using var handler=new SocketsHttpHandler {
                AllowAutoRedirect=false,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(25),
                SslOptions=new SslClientAuthenticationOptions {
                    RemoteCertificateValidationCallback=(_,_,chain,errors)=>{
                        rejection=CheckCertificate(errors,chain);
                        return errors==SslPolicyErrors.None;
                    }
                }
            };
            using var native=new HttpClient(handler) {Timeout=Timeout.InfiniteTimeSpan};
            await Download(Secure(source),temp,progress,token,native,()=>rejection).ConfigureAwait(false);
        }

        internal static async Task Download(Uri source,string temp,IProgress<string> progress,CancellationToken token,
            HttpClient native,Func<string> certificateFailure) {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            try {
                for(int hop=0;;hop++) {
                    token.ThrowIfCancellationRequested();
                    timeout.CancelAfter(IdleTimeout);
                    using var request=new HttpRequestMessage(HttpMethod.Get,Secure(source));
                    request.Headers.UserAgent.ParseAdd("AudioDrive/"+Updates.VersionText);
                    using var alternate=new MapTlsConnection(source);
                    HttpResponseMessage response;
                    try {
                        response=await native.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
                    } catch(HttpRequestException ex) when(HandshakeFailure(ex)) {
                        token.ThrowIfCancellationRequested();
                        var reason=certificateFailure();
                        if(reason!=null) throw new IOException(reason,ex);
                        progress?.Report(GameLanguage.Text("Повторяю подключение к тому же серверу через TLS 1.3.",
                            "Retrying the same map server using TLS 1.3."));
                        timeout.CancelAfter(IdleTimeout);
                        try {
                            response=await alternate.Send(timeout.Token).ConfigureAwait(false);
                        } catch(Exception e) when(e is IOException or HttpRequestException or AuthenticationException or SocketException or CryptographicException) {
                            throw new IOException(alternate.Rejection ?? GameLanguage.Text(
                                "Не удалось установить защищённое соединение с сервером карт. Проверьте подключение и настройки прокси.",
                                "Couldn’t establish a secure connection to the map server. Check your internet connection and proxy settings.")+ProviderHint,e);
                        }
                    }
                    using(response) {
                        if((int)response.StatusCode is 301 or 302 or 303 or 307 or 308) {
                            source=Redirect(source,response.Headers.Location,hop);
                            continue;
                        }
                        if(response.StatusCode!=HttpStatusCode.OK)
                            throw new IOException(GameLanguage.Text("Сервер карты вернул код ","Map server returned HTTP status ")+(int)response.StatusCode+".");
                        await Save(response.Content,temp,progress,timeout).ConfigureAwait(false);
                        return;
                    }
                }
            } catch(Exception ex) when(timeout.IsCancellationRequested) {
                token.ThrowIfCancellationRequested();
                throw new IOException(GameLanguage.Text("Сервер карт не отвечает. Повторите попытку позже.",
                    "The map server timed out. Try again later.")+ProviderHint,ex);
            } catch(HttpRequestException ex) {
                throw new IOException(GameLanguage.Text("Не удалось подключиться к серверу карт. Проверьте подключение к интернету.",
                    "Couldn’t reach the map server. Check your internet connection.")+ProviderHint,ex);
            }
        }

        static async Task Save(HttpContent content,string temp,IProgress<string> progress,CancellationTokenSource timeout) {
            var token=timeout.Token;
            long total=content.Headers.ContentLength??-1,done=0;
            using var input=await content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous);
            var buffer=new byte[65536];
            var clock=Stopwatch.StartNew();
            while(true) {
                timeout.CancelAfter(IdleTimeout);
                int count;
                try { count=await input.ReadAsync(buffer,token).ConfigureAwait(false); }
                catch(IOException error) {
                    throw new IOException(GameLanguage.Text("Соединение прервалось. Повторите загрузку карты.",
                        "The connection was interrupted. Please download the map again."),error);
                }
                if(count==0) break;
                await output.WriteAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);
                done+=count;
                if(clock.ElapsedMilliseconds<1000) continue;
                progress?.Report(total>0 ? GameLanguage.Text("Загружено ","Downloaded ")+(done*100/total)+GameLanguage.Text(" процентов."," percent.") :
                    GameLanguage.Text("Загружено ","Downloaded ")+(done/1048576)+GameLanguage.Text(" МБ."," MB."));
                clock.Restart();
            }
            if(total>=0 && total!=done) throw new IOException(GameLanguage.Text("Файл скачался не полностью.","The download was incomplete."));
        }
    }
}
