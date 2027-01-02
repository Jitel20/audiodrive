using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AudioDrive;

static partial class Updates {
    const string Executable="AudioDrive.exe";
    const string Journal="install.pending";
    internal readonly record struct Change(string Name,string Previous,string Next);
    static string Digest(string path) {
        using var input=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }
    static void CheckPath(string path) {
        try {
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("В папке обновления обнаружена ссылка.");
        } catch(FileNotFoundException) {} catch(DirectoryNotFoundException) {}
    }
    static void CheckFolders(string root,string stage) {
        CheckPath(Path.Combine(root,".updates"));
        CheckPath(stage);
        CheckPath(Path.Combine(root,SupportDirectory));
        foreach(string dir in new[]{"payload","backup"}) {
            CheckPath(Path.Combine(stage,dir));
            CheckPath(Path.Combine(stage,dir,SupportDirectory));
        }
    }
    static void ValidateFiles(HashSet<string> files) {
        if(AppFiles.Any(file=>!files.Contains(file)) || files.Count!=AppFiles.Length+DecoderLibraries.Length ||
            DecoderLibraries.Any(lib=>files.Count(file=>file.StartsWith("Support/"+lib+"-",StringComparison.OrdinalIgnoreCase))!=1))
            throw new InvalidDataException("Неполный или неоднозначный состав обновления.");
    }

    // Finish writing the recovery plan before moving the first file. The
    // executable is the last atomic replacement and acts as the commit point.
    internal static Change[] PrepareInstall(string root,string stage) {
        CheckFolders(root,stage);
        var payload=Path.Combine(stage,"payload");
        var backup=Path.Combine(stage,"backup");
        if(Directory.Exists(backup) || File.Exists(Path.Combine(stage,"installed")))
            throw new InvalidDataException("Эта установка уже запускалась.");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var folder in new[]{payload,Path.Combine(payload,SupportDirectory)})
            foreach(var file in Directory.EnumerateFiles(folder)) {
                string name=Path.GetRelativePath(payload,file).Replace('\\','/');
                if(Managed(name)) names.Add(name);
            }
        ValidateFiles(names);
        var changes=new List<Change>();
        foreach(var name in names.OrderBy(n=>n.Equals(Executable,StringComparison.OrdinalIgnoreCase))) {
            var source=Path.Combine(payload,name);
            var target=Path.Combine(root,name);
            CheckPath(source);
            CheckPath(target);
            if(new FileInfo(source).Length==0) throw new InvalidDataException("В обновлении найден пустой файл.");
            string previous=File.Exists(target) ? Digest(target) : "-";
            changes.Add(new(name,previous,Digest(source)));
        }
        Directory.CreateDirectory(Path.Combine(backup,SupportDirectory));
        Directory.CreateDirectory(Path.Combine(root,SupportDirectory));
        string journal=Path.Combine(stage,Journal);
        using(var file=new FileStream(journal+".tmp",FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var writer=new StreamWriter(file)) {
            foreach(var item in changes) writer.WriteLine($"{item.Previous} {item.Next} {item.Name}");
            writer.Flush();
            file.Flush(true);
        }
        File.Move(journal+".tmp",journal);
        return changes.ToArray();
    }
    internal static void ApplyChange(string root,string stage,Change item) {
        string target=Path.Combine(root,item.Name);
        string source=Path.Combine(stage,"payload",item.Name);
        if(item.Previous=="-") File.Move(source,target);
        else File.Replace(source,target,Path.Combine(stage,"backup",item.Name),true);
    }
    static void Finish(string stage) => File.Move(Path.Combine(stage,Journal),Path.Combine(stage,"installed"));

    internal static void Install(string root,string stage) {
        var changes=PrepareInstall(root,stage);
        try {
            foreach(var change in changes) ApplyChange(root,stage,change);
        } catch(Exception error) {
            try { RecoverStage(root,stage); }
            catch(Exception recovery) {
                throw new AggregateException("Не удалось восстановить файлы. Сохраните папку .updates и повторите запуск игры.",error,recovery);
            }
            throw;
        }
        // If renaming fails after commit the next launch will finish cleanup.
        try { Finish(stage); }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException) {
            Diagnostics.Record(root,"update.finish",error);
        }
    }

    internal static void RecoverInstall(string root) {
        string updates=Path.Combine(root,".updates");
        if(!Directory.Exists(updates)) return;
        CheckPath(updates);
        foreach(string stage in Directory.EnumerateDirectories(updates)) {
            if(!Regex.IsMatch(Path.GetFileName(stage),@"\A[0-9a-f]{12}\z")) continue;
            CheckPath(stage);
            if(File.Exists(Path.Combine(stage,Journal))) RecoverStage(root,stage);
        }
    }
    static void RecoverStage(string root,string stage) {
        CheckFolders(root,stage);
        string journal=Path.Combine(stage,Journal);
        CheckPath(journal);
        if(new FileInfo(journal).Length>8192 || File.Exists(Path.Combine(stage,"installed")))
            throw new InvalidDataException("Повреждён журнал обновления.");
        var changes=new List<Change>();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var line in File.ReadLines(journal)) {
            var fields=line.Split(' ');
            if(fields.Length!=3 || !Managed(fields[2]) || !names.Add(fields[2]) ||
                !Regex.IsMatch(fields[0],@"\A(?:-|[A-F0-9]{64})\z") || !Regex.IsMatch(fields[1],@"\A[A-F0-9]{64}\z"))
                throw new InvalidDataException("Повреждён журнал обновления.");
            changes.Add(new(fields[2],fields[0],fields[1]));
        }
        ValidateFiles(names);
        if(!changes[^1].Name.Equals(Executable,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Неверный порядок установки.");
        // The payload can disappear during an interrupted download/installation.
        // Confirm the installed executable before treating the transaction as complete.
        string executable=Path.Combine(root,Executable);
        CheckPath(executable);
        bool committed=!File.Exists(Path.Combine(stage,"payload",Executable)) &&
            File.Exists(executable) && Digest(executable)==changes[^1].Next;
        foreach(var item in changes.AsEnumerable().Reverse()) {
            var target=Path.Combine(root,item.Name);
            var backup=Path.Combine(stage,"backup",item.Name);
            CheckPath(target);
            CheckPath(backup);
            string actual=File.Exists(target) ? Digest(target) : "-";
            if(committed) {
                if(actual!=item.Next) throw new InvalidDataException("Не удалось подтвердить целостность установленной игры.");
                continue;
            }
            if(actual==item.Previous) continue;
            if((actual!=item.Next && actual!="-") || item.Name.Equals(Executable,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Файлы игры изменились после прерывания обновления.");
            if(item.Previous=="-") File.Delete(target);
            else {
                if(Digest(backup)!=item.Previous) throw new InvalidDataException("Повреждена резервная копия обновления.");
                File.Move(backup,target,true);
            }
        }
        Finish(stage);
    }
}
