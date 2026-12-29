using System;

namespace AudioDrive;

internal static class DrivingWarnings {
    // A normal simulation step has no notices. Preserve priority without a LINQ pipeline.
    internal static string Combine(params ReadOnlySpan<string> messages) {
        string result=null;
        foreach(var message in messages)
            if(!string.IsNullOrEmpty(message)) result=result==null ? message : string.Concat(result," ",message);
        return result;
    }
}
