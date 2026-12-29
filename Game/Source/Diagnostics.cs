using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace AudioDrive;

internal static class Diagnostics {
    const int Limit=128*1024;
    static readonly object sync=new();

    // Exception messages, source paths and argument values may contain
    // locations, stream URLs or profile data. Keep only code identifiers.
    internal static void Record(string root,string operation,Exception error) {
        try {
            var text=new StringBuilder();
            text.Append(DateTimeOffset.UtcNow.ToString("O")).Append(' ').Append(Updates.VersionText).Append(' ').AppendLine(operation);
            for(int i=0;error!=null && i<3;i++,error=error.InnerException) {
                text.Append(error.GetType().Name).Append(" 0x").AppendLine(error.HResult.ToString("X8"));
                var trace=new StackTrace(error,false);
                for(int frame=0;frame<Math.Min(12,trace.FrameCount);frame++) {
                    var method=trace.GetFrame(frame)?.GetMethod();
                    if(method!=null) text.Append("  ").Append(method.DeclaringType?.Name).Append('.').AppendLine(method.Name);
                }
            }
            lock(sync) {
                string folder=Path.Combine(root,"Diagnostics");
                if((Directory.CreateDirectory(folder).Attributes&FileAttributes.ReparsePoint)!=0) return;
                string path=Path.Combine(folder,"errors.log");
                var file=new FileInfo(path);
                if(file.Exists) {
                    if((file.Attributes&FileAttributes.ReparsePoint)!=0) return;
                    if(file.Length+Encoding.UTF8.GetByteCount(text.ToString())>Limit) File.Move(path,path+".old",true);
                }
                File.AppendAllText(path,text.ToString());
            }
        } catch(Exception) {
            // A read-only installation or full disk must not mask the failure.
        }
    }
}
