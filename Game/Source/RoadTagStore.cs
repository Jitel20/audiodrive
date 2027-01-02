using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AudioDrive {
    sealed class RoadTagStore : IDisposable {
        internal const string Suffix=".road-tags-v2.bin";
        const int Magic=0x41525431,HeaderSize=16;
        readonly string path,temporary;
        readonly Dictionary<long,long> offsets=new Dictionary<long,long>();
        BinaryWriter writer;
        long indexStart;
        int count;
        internal bool IsBuilding { get { return writer!=null; } }
        internal RoadTagStore(string path) {
            this.path=path;
            if(File.Exists(path) && !CacheReadGuard.Invalid(path)) try {
                using(var reader=Open()) {
                    if(reader.ReadInt32()!=Magic) throw new InvalidDataException();
                    indexStart=reader.ReadInt64(); count=reader.ReadInt32();
                    if(indexStart<HeaderSize || count<0 || indexStart+(long)count*16!=reader.BaseStream.Length)
                        throw new InvalidDataException();
                }
                return;
            } catch(IOException error) when(CacheBusyException.Locked(error)) { throw new CacheBusyException(error); }
              catch(IOException) {} catch(InvalidDataException) {}
            temporary=GameData.CacheTemporary(path);
            writer=new BinaryWriter(PackedCache.Create(temporary));
            writer.Write(Magic); writer.Write(0L); writer.Write(0);
        }
        BinaryReader Open() {
            return new BinaryReader(PackedCache.Open(path));
        }
        internal void Add(long id,Dictionary<string,string> tags) {
            if(writer==null || tags==null || offsets.ContainsKey(id)) return;
            offsets.Add(id,writer.BaseStream.Position);
            writer.Write(tags.Count);
            foreach(var tag in tags) { writer.Write(tag.Key); writer.Write(tag.Value); }
        }
        internal void Complete() {
            if(writer==null) return;
            indexStart=writer.BaseStream.Position; count=offsets.Count;
            foreach(var entry in offsets.OrderBy(pair=>pair.Key)) { writer.Write(entry.Key); writer.Write(entry.Value); }
            writer.BaseStream.Position=4; writer.Write(indexStart); writer.Write(count);
            writer.Dispose(); writer=null; offsets.Clear();
            if(File.Exists(path)) File.Replace(temporary,path,null); else File.Move(temporary,path);
            CacheReadGuard.Replaced(path);
        }
        internal Dictionary<string,string> Read(long id) {
            using(var reader=Open()) {
                int low=0,high=count-1;
                while(low<=high) {
                    int mid=low+(high-low)/2;
                    reader.BaseStream.Position=indexStart+mid*16L;
                    long key=reader.ReadInt64(),offset=reader.ReadInt64();
                    if(key<id) low=mid+1;
                    else if(key>id) high=mid-1;
                    else {
                        if(offset<HeaderSize || offset>=indexStart) throw new InvalidDataException("Road tag offset");
                        reader.BaseStream.Position=offset;
                        int number=reader.ReadInt32();
                        if(number<0 || number>65536) throw new InvalidDataException("Road tag count");
                        var tags=new Dictionary<string,string>(number);
                        for(int i=0;i<number;i++) tags.Add(reader.ReadString(),reader.ReadString());
                        return tags;
                    }
                }
            }
            return null;
        }
        public void Dispose() {
            if(writer!=null) { writer.Dispose(); writer=null; }
            if(temporary!=null && File.Exists(temporary)) File.Delete(temporary);
        }
    }
    sealed partial class GameWindow {
        void ShowCurrentRoadTags() {
            var road=MapVehicle.RidingFerry??MapVehicle.Lane;
            Dictionary<string,string> tags;
            try { tags=world.RoadTags(road.WayId); }
            catch(Exception error) { ShowResult("Не удалось прочитать теги дороги. "+error.Message); return; }
            if(transitObserver!=null) {
                DetailScreen.Show(ActiveScreen,road.Name,tags==null||tags.Count==0?new[]{"Нет исходных тегов OSM для этого участка."}:
                    tags.OrderBy(tag=>tag.Key,StringComparer.Ordinal).Select(tag=>tag.Key+" = "+tag.Value));
                return;
            }
            var screen=trip;
            screen.SetMenu(true);
            try {
                DetailScreen.Show(ActiveScreen,road.Name,
                    tags==null || tags.Count==0 ? new[]{"Нет исходных тегов OSM для этой дороги."} :
                    tags.OrderBy(tag=>tag.Key,StringComparer.Ordinal).Select(tag=>tag.Key+" = "+tag.Value));
            } finally { if(trip==screen) screen.SetMenu(false); }
        }
    }
}
