using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;
using AudioDrive;

static class MemoryProtectionSmoke {
    static void Check(bool ok,string message) {
        if(!ok) throw new Exception(message);
    }

    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool QueryInformationJobObject(SafeFileHandle job,int kind,[Out] byte[] info,uint length,out uint used);

    static void CheckWorkerLimits(long limit) {
        var start=new ProcessStartInfo();
        start.Environment.Remove("DOTNET_GCHeapHardLimit");
        start.Environment.Remove("DOTNET_GCConserveMemory");
        MapPreparation.ConfigureRuntime(start,limit);
        if(limit==0) {
            Check(!start.Environment.ContainsKey("DOTNET_GCHeapHardLimit") &&
                !start.Environment.ContainsKey("DOTNET_GCConserveMemory"),"no game-imposed GC restrictions");
        } else {
            Check(start.Environment["DOTNET_GCHeapHardLimit"]==MapMemory.ManagedHeapLimit(limit).ToString("X",CultureInfo.InvariantCulture) &&
                start.Environment["DOTNET_GCConserveMemory"]=="4","protected worker retains its GC restrictions");
        }
        using var job=MapMemory.CreateJob(limit);
        byte[] info=new byte[144];
        Check(QueryInformationJobObject(job,9,info,(uint)info.Length,out uint used),
            "query the Windows job: "+Marshal.GetLastWin32Error()+", bytes: "+used);
        // JOBOBJECT_EXTENDED_LIMIT_INFORMATION, x64.
        uint flags=BitConverter.ToUInt32(info,16);
        Check((flags&0x2000)!=0 && ((flags&0x100)!=0)==(limit>0) &&
            BitConverter.ToInt64(info,112)==limit,"worker lifetime and native memory limit");
    }

    static void CheckPrompt(string cancel,string confirm) {
        Message key=default;
        using var page=new ChoiceScreen(GameWindow.MemoryWarning,GameWindow.MemoryActions());
        var list=(MenuListBox)page.ActiveControl;
        Check(list.Items.Count==3 && list.SelectedIndex==0 &&
            list.GetItemText(list.Items[0])==GameWindow.MemoryWarning &&
            list.GetItemText(list.Items[1])==cancel && list.GetItemText(list.Items[2])==confirm,
            "readable warning comes before the two actions");
        page.Command(ref key,Keys.Enter);
        Check(page.DialogResult==DialogResult.None && list.SelectedIndex==1,"Enter on warning only selects Cancel");
        page.Command(ref key,Keys.Enter);
        Check(page.DialogResult==DialogResult.OK && page.Choice==0,"default action cancels");
        using var escape=new ChoiceScreen(GameWindow.MemoryWarning,GameWindow.MemoryActions());
        escape.SelectItem(1);
        escape.Command(ref key,Keys.Escape);
        Check(escape.DialogResult==DialogResult.Cancel,"Escape does not confirm");
        using var accepted=new ChoiceScreen(GameWindow.MemoryWarning,GameWindow.MemoryActions());
        accepted.SelectItem(1);
        accepted.Command(ref key,Keys.Enter);
        Check(accepted.DialogResult==DialogResult.OK && accepted.Choice==1,"explicit confirmation");
    }

    internal static void Run() {
        string language=GameLanguage.Code;
        string directory=Directory.CreateTempSubdirectory("AudioDrive-Memory-").FullName;
        string path=Path.Combine(directory,"settings.ini");
        try {
            Check(!MapMemory.IsWorker && MapMemory.Enabled && SpeechSettings.Load(path).ProtectMemory,"default protection");
            File.WriteAllText(path,"GameLanguage=en\nRadioVolume=42\n");
            var settings=SpeechSettings.Load(path);
            Check(settings.ProtectMemory,"legacy settings default to protected");
            File.AppendAllText(path,"ProtectMemory=invalid\n");
            settings=SpeechSettings.Load(path);
            Check(settings.ProtectMemory,"invalid values cannot opt out");
            int prompts=0;
            string original=File.ReadAllText(path);
            Check(!settings.ToggleMemoryProtection(path,()=>{prompts++; return false;}) &&
                prompts==1 && settings.ProtectMemory && MapMemory.Enabled && File.ReadAllText(path)==original,"cancel protection change");
            Check(settings.ToggleMemoryProtection(path,()=>{prompts++; return true;}) && prompts==2 &&
                !settings.ProtectMemory && !MapMemory.Enabled,"confirmed opt out");
            settings=SpeechSettings.Load(path);
            Check(!settings.ProtectMemory && settings.RadioVolume==42 && File.ReadAllText(path).Contains("GameLanguage=en"),
                "preference survives reload alongside other settings");
            Check(settings.ToggleMemoryProtection(path,()=>throw new Exception("unexpected prompt")) &&
                MapMemory.Enabled && SpeechSettings.Load(path).ProtectMemory,"re-enable without prompting");
            Check(!settings.ToggleMemoryProtection(path,()=>{prompts++; return false;}) && prompts==3,
                "warn again on every opt out");
            try {
                settings.ToggleMemoryProtection(Path.Combine(directory,"missing","settings.ini"),()=>true);
                throw new Exception("saving to a missing directory succeeded");
            } catch(IOException) {}
            Check(settings.ProtectMemory && MapMemory.Enabled,"failed save leaves protection on");
            GameLanguage.UseForSession("en");
            Check(GameWindow.PerformanceTitle=="Performance settings" && GameWindow.MemoryOption.Contains("memory") &&
                GameWindow.MemoryWarning.Contains("paging file"),"English performance menu and warning");
            CheckPrompt("Cancel","Turn off protection");
            GameLanguage.UseForSession("ru");
            Check(GameWindow.PerformanceTitle=="Настройки производительности" &&
                GameWindow.MemoryOption.Contains("Предотвращать чрезмерное использование оперативной памяти") &&
                GameWindow.MemoryWarning.Contains("файла подкачки"),"Russian performance menu and warning");
            CheckPrompt("Отмена","Отключить защиту");
            CheckWorkerLimits(512*MapMemory.MiB);
            CheckWorkerLimits(0);
            Console.WriteLine("PASS memory protection defaults, confirmation, persistence, rollback, localization and Windows job limits.");
        } finally {
            GameLanguage.UseForSession(language);
            MapMemory.Enabled=true;
            File.Delete(path);
            Directory.Delete(directory);
        }
    }
}
