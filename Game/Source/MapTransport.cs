using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AudioDrive {
    static class MapTransport {
        [DllImport("winhttp.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr WinHttpOpen(string agent,uint access,string proxy,string bypass,uint flags);
        [DllImport("winhttp.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr WinHttpConnect(IntPtr session,string server,ushort port,uint reserved);
        [DllImport("winhttp.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr WinHttpOpenRequest(IntPtr connection,string verb,string target,string version,string referer,IntPtr types,uint flags);
        [DllImport("winhttp.dll",SetLastError=true)]
        static extern bool WinHttpSetOption(IntPtr handle,uint option,ref uint value,uint size);
        [DllImport("winhttp.dll",SetLastError=true)]
        static extern bool WinHttpSetTimeouts(IntPtr session,int dns,int connect,int send,int receive);
        [DllImport("winhttp.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool WinHttpSendRequest(IntPtr request,string headers,uint length,IntPtr optional,uint optionalLength,uint total,UIntPtr context);
        [DllImport("winhttp.dll",SetLastError=true)]
        static extern bool WinHttpReceiveResponse(IntPtr request,IntPtr reserved);
        [DllImport("winhttp.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool WinHttpQueryHeaders(IntPtr request,uint level,string name,StringBuilder buffer,ref uint size,IntPtr index);
        [DllImport("winhttp.dll",SetLastError=true)]
        static extern bool WinHttpReadData(IntPtr request,[Out] byte[] buffer,uint count,out uint read);
        [DllImport("winhttp.dll",SetLastError=true)]
        static extern bool WinHttpCloseHandle(IntPtr handle);

        static void Check(bool result,CancellationToken token) {
            int error=Marshal.GetLastWin32Error();
            if(result) return;
            token.ThrowIfCancellationRequested();
            throw new Win32Exception(error);
        }
        static string Query(IntPtr request,uint type) {
            var text=new StringBuilder(120);
            uint size=(uint)text.Capacity*2;
            return WinHttpQueryHeaders(request,type,null,text,ref size,IntPtr.Zero) ? text.ToString() : "";
        }
        public static void Copy(Uri source,string temp,IProgress<string> progress,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            IntPtr session=WinHttpOpen("AudioDrive/"+Updates.VersionText,4,null,null,0);
            Check(session!=IntPtr.Zero,token);
            IntPtr connection=IntPtr.Zero,request=IntPtr.Zero;
            try {
                uint modern=0x800|0x2000; // TLS 1.2 and 1.3
                if(!WinHttpSetOption(session,84,ref modern,4)) {
                    modern=0x800;
                    Check(WinHttpSetOption(session,84,ref modern,4),token);
                }
                Check(WinHttpSetTimeouts(session,15000,25000,25000,35000),token);
                connection=WinHttpConnect(session,source.IdnHost,(ushort)source.Port,0);
                Check(connection!=IntPtr.Zero,token);
                request=WinHttpOpenRequest(connection,"GET",source.PathAndQuery,null,null,IntPtr.Zero,0x00800000);
                Check(request!=IntPtr.Zero,token);
                var handle=request;
                using(token.Register(()=>{
                    var active=Interlocked.Exchange(ref request,IntPtr.Zero);
                    if(active!=IntPtr.Zero) WinHttpCloseHandle(active);
                })) {
                    uint redirect=1; // Disallow HTTPS-to-HTTP redirects.
                    Check(WinHttpSetOption(handle,88,ref redirect,4),token);
                    Check(WinHttpSendRequest(handle,null,0,IntPtr.Zero,0,0,UIntPtr.Zero),token);
                    Check(WinHttpReceiveResponse(handle,IntPtr.Zero),token);
                    int status;
                    if(!int.TryParse(Query(handle,19),out status) || status!=200) {
                        token.ThrowIfCancellationRequested();
                        throw new IOException("Сервер карты вернул код "+status+".");
                    }
                    long total;
                    long.TryParse(Query(handle,5),out total);
                    using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                        var buffer=new byte[65536];
                        long done=0;
                        var clock=System.Diagnostics.Stopwatch.StartNew();
                        while(true) {
                            token.ThrowIfCancellationRequested();
                            uint count;
                            Check(WinHttpReadData(handle,buffer,(uint)buffer.Length,out count),token);
                            if(count==0) break;
                            output.Write(buffer,0,(int)count);
                            done+=count;
                            if(clock.ElapsedMilliseconds<1000) continue;
                            progress.Report(total>0 ? GameLanguage.Text("Загружено ","Downloaded ")+(done*100/total)+GameLanguage.Text(" процентов."," percent.") : GameLanguage.Text("Загружено ","Downloaded ")+(done/1048576)+GameLanguage.Text(" МБ."," MB."));
                            clock.Restart();
                        }
                        if(total>0 && total!=done) throw new IOException("Файл скачался не полностью.");
                    }
                }
            } finally {
                var last=Interlocked.Exchange(ref request,IntPtr.Zero);
                if(last!=IntPtr.Zero) WinHttpCloseHandle(last);
                if(connection!=IntPtr.Zero) WinHttpCloseHandle(connection);
                WinHttpCloseHandle(session);
            }
        }
    }
}
