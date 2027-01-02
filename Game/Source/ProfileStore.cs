using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AudioDrive;

// The UI owns the live objects. Only detached UTF-8 buffers cross into the writer.
internal sealed record ProfileIndex(string ActiveId,Dictionary<string,string> Keys);
internal sealed record ProfileSnapshot(string ActiveId,string[] Ids,byte[][] Drivers,ProfileIndex Prior);

internal static class ProfileStore {
    internal const string Name="Drivers.sqlite";
    internal static readonly object Gate=new();
    // A delayed checkpoint must not recreate a roster after the user cleared it.
    static readonly Dictionary<string,long> epochs=new(StringComparer.OrdinalIgnoreCase);
    internal static long Epoch(string root) {
        lock(Gate) return epochs.GetValueOrDefault(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)));
    }
    internal static void Invalidate(string root) {
        lock(Gate) epochs[Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))]=Epoch(root)+1;
    }
    const int Schema=1;
    sealed record Manifest(string ActiveId,string[] Keys);

    static SqliteConnection Open(string path,bool create=false) {
        var db=new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource=path,Pooling=false,DefaultTimeout=2,
            Mode=create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite
        }.ToString());
        try {
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="PRAGMA trusted_schema=OFF; PRAGMA synchronous=FULL; PRAGMA user_version;";
            int version=Convert.ToInt32(cmd.ExecuteScalar());
            if(version>Schema) throw new NotSupportedException("Сохранение создано в более новой версии игры.");
            if(!create && version!=Schema) throw new InvalidDataException("Неверный формат базы персонажей.");
            return db;
        } catch { db.Dispose(); throw; }
    }

    static bool Corrupt(Exception error) => error is InvalidDataException or JsonException
        or SqliteException { SqliteErrorCode: 11 or 26 };

    internal static DriverProfiles Load(string root) {
        lock(Gate) {
            var path=Path.Combine(root,Name);
            var backup=path+".bak";
            if(!File.Exists(path) && !File.Exists(backup)) return DriverProfiles.ReadLegacy(root);
            if(File.Exists(path)) {
                try { return Read(path); }
                catch(Exception error) when(Corrupt(error) && File.Exists(backup)) { }
            }
            var profiles=Read(backup);
            profiles.Recovered=true;
            profiles.ReplaceDatabase=true;
            return profiles;
        }
    }

    static DriverProfiles Read(string path) {
        using var db=Open(path);
        using var versions=db.CreateCommand();
        // Missing tables and columns both return generic SQLITE_ERROR. Check only on load
        // so a recoverable schema defect uses the backup without slowing every checkpoint.
        versions.CommandText="""
            SELECT (SELECT count(*) FROM sqlite_schema WHERE type='table' AND name IN ('profiles','revisions'))=2
                AND (SELECT count(*) FROM pragma_table_info('profiles') WHERE name IN ('digest','payload'))=2
                AND (SELECT count(*) FROM pragma_table_info('revisions') WHERE name IN ('id','manifest','digest'))=3
            """;
        if(versions.ExecuteScalar() is not 1L) throw new InvalidDataException("Неверный формат базы персонажей.");
        versions.CommandText="SELECT manifest,digest FROM revisions ORDER BY id DESC LIMIT 4";
        using var rows=versions.ExecuteReader();
        bool recovered=false;
        while(rows.Read()) {
            try {
                if(rows[0] is not byte[] bytes) throw new InvalidDataException();
                if(rows[1] is not string expected || Hash(bytes)!=expected) throw new InvalidDataException();
                var manifest=JsonSerializer.Deserialize<Manifest>(bytes);
                if(manifest?.Keys==null) throw new InvalidDataException();
                var profiles=new DriverProfiles {ActiveId=manifest.ActiveId,Recovered=recovered};
                using var get=db.CreateCommand();
                get.CommandText="SELECT payload FROM profiles WHERE digest=$key";
                var key=get.Parameters.Add("$key",SqliteType.Text);
                foreach(var digest in manifest.Keys) {
                    key.Value=digest ?? throw new InvalidDataException();
                    if(get.ExecuteScalar() is not byte[] payload || Hash(payload)!=digest) throw new InvalidDataException();
                    profiles.Drivers.Add(JsonSerializer.Deserialize<DriverProfile>(payload,DriverProfiles.SaveFormat));
                }
                return DriverProfiles.Validate(profiles);
            } catch(Exception error) when(Corrupt(error)) { recovered=true; }
        }
        throw new InvalidDataException("Не удалось восстановить персонажей из истории сохранений.");
    }

    static string Hash(byte[] payload) => Convert.ToHexString(SHA256.HashData(payload));

    // A revision references unchanged profiles by digest. A crash cannot split an
    // active-character switch, a payment and its corresponding order state.
    static ProfileIndex Commit(SqliteConnection db,ProfileSnapshot snapshot,bool create,out bool changed) {
        changed=create;
        using var tx=db.BeginTransaction();
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        if(create) {
            cmd.CommandText="""
                CREATE TABLE profiles(digest TEXT PRIMARY KEY, payload BLOB NOT NULL) STRICT;
                CREATE TABLE revisions(id INTEGER PRIMARY KEY, manifest BLOB NOT NULL, digest TEXT NOT NULL) STRICT;
                PRAGMA user_version=1;
                """;
            cmd.ExecuteNonQuery();
        }
        var keys=new string[snapshot.Drivers.Length];
        var index=new ProfileIndex(snapshot.ActiveId,new(StringComparer.OrdinalIgnoreCase));
        using var exists=db.CreateCommand();
        exists.Transaction=tx;
        exists.CommandText="SELECT 1 FROM profiles WHERE digest=$key";
        var digest=exists.Parameters.Add("$key",SqliteType.Text);
        cmd.CommandText="INSERT INTO profiles VALUES($key,$data) ON CONFLICT(digest) DO UPDATE SET payload=excluded.payload WHERE payload!=excluded.payload";
        var key=cmd.Parameters.Add("$key",SqliteType.Text);
        var data=cmd.Parameters.Add("$data",SqliteType.Blob);
        for(int i=0;i<keys.Length;i++) {
            if(snapshot.Drivers[i]==null) {
                digest.Value=keys[i]=snapshot.Prior.Keys[snapshot.Ids[i]];
                if(exists.ExecuteScalar()==null) throw new InvalidDataException("Не найдено сохранение другого персонажа.");
                index.Keys.Add(snapshot.Ids[i],keys[i]);
                continue;
            }
            key.Value=keys[i]=Hash(snapshot.Drivers[i]);
            index.Keys.Add(snapshot.Ids[i],keys[i]);
            data.Value=snapshot.Drivers[i];
            changed|=cmd.ExecuteNonQuery()!=0;
        }
        var manifest=JsonSerializer.SerializeToUtf8Bytes(new Manifest(snapshot.ActiveId,keys));
        key.Value=Hash(manifest);
        data.Value=manifest;
        if(!changed) {
            cmd.CommandText="SELECT digest=$key AND manifest=$data FROM revisions ORDER BY id DESC LIMIT 1";
            if(cmd.ExecuteScalar() is long same && same==1) {
                tx.Commit();
                return index;
            }
        }
        changed=true;
        cmd.CommandText="""
            INSERT INTO revisions(manifest,digest) VALUES($data,$key);
            DELETE FROM revisions WHERE id <= (SELECT MAX(id)-4 FROM revisions);
            DELETE FROM profiles WHERE digest NOT IN (
                SELECT value FROM revisions,json_each(CASE WHEN json_valid(CAST(manifest AS TEXT))
                    THEN CAST(manifest AS TEXT) ELSE '{}' END,'$.Keys') WHERE type='text');
            """;
        cmd.ExecuteNonQuery();
        tx.Commit();
        return index;
    }

    internal static ProfileIndex Save(string root,ProfileSnapshot snapshot,bool replace) {
        string path=Path.Combine(root,Name);
        ProfileIndex index;
        bool changed;
        bool create=replace || !File.Exists(path);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            try {
                using var db=Open(create ? temp : path,create);
                index=Commit(db,snapshot,create,out changed);
            } catch(SqliteException error) {
                throw new IOException("Не удалось записать данные персонажей. Код SQLite "+error.SqliteErrorCode+".",error);
            }
            if(create) File.Move(temp,path,true);
        } finally { if(File.Exists(temp)) File.Delete(temp); }
        // Secondary copy is independent of SQLite pages and the in-file history.
        // A failed backup must never roll back a payment already committed on disk.
        string backup=path+".bak";
        try {
            if(create || !File.Exists(backup) ||
                (snapshot.Prior==null && (changed || File.GetLastWriteTimeUtc(path)>File.GetLastWriteTimeUtc(backup))) ||
                File.GetLastWriteTimeUtc(backup)<DateTime.UtcNow.AddMinutes(-15)) {
                File.Copy(path,temp);
                File.SetLastWriteTimeUtc(temp,DateTime.UtcNow);
                File.Move(temp,backup,true);
            }
        } catch(Exception error) when(error is IOException or UnauthorizedAccessException) {
            Diagnostics.Record(Path.GetDirectoryName(path),"profile.backup",error);
            try { File.Delete(temp); } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        return index;
    }
}
