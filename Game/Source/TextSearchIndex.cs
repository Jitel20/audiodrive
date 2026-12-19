using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;

namespace AudioDrive {
    // Prefix postings are an inexpensive prefilter. The existing PointSearch still
    // verifies names, translations, house numbers and the geographic street aliases.
    sealed class TextSearchIndex {
        internal const string Suffix=".text-v1.bin";
        const int Magic=0x41545831;
        readonly string path;
        readonly AddressStore store;
        readonly Dictionary<string,Tuple<long,int>> groups=new Dictionary<string,Tuple<long,int>>(StringComparer.OrdinalIgnoreCase);
        TextSearchIndex(string path,AddressStore store) { this.path=path; this.store=store; }
        internal static TextSearchIndex Open(string path,AddressStore store,World world) {
            var result=new TextSearchIndex(path,store);
            try { result.ReadHeader(); return result; }
            catch(InvalidDataException) { result.groups.Clear(); }
            catch(IOException) { result.groups.Clear(); }
            catch(ArgumentException) { result.groups.Clear(); }
            result.Build(world);
            result.ReadHeader();
            return result;
        }
        void ReadHeader() {
            using(var reader=new BinaryReader(File.OpenRead(path))) {
                if(reader.ReadInt32()!=Magic) throw new InvalidDataException("Text index version");
                int count=reader.ReadInt32();
                if(count<0 || count>10000000) throw new InvalidDataException("Text index count");
                for(int i=0;i<count;i++) {
                    string key=reader.ReadString();
                    long offset=reader.ReadInt64(); int length=reader.ReadInt32();
                    if(offset<8 || length<0 || offset>reader.BaseStream.Length-(long)length*8)
                        throw new InvalidDataException("Text index bounds");
                    groups.Add(key,Tuple.Create(offset,length));
                }
            }
        }
        static bool WordCharacter(char value) {
            return char.IsLetterOrDigit(value) || value=='-' || value=='/' ||
                CharUnicodeInfo.GetUnicodeCategory(value)==UnicodeCategory.NonSpacingMark;
        }
        static string[] Prefixes(string value) {
            var prefixes=new List<string>();
            int i=0;
            while(i<value.Length) {
                while(i<value.Length && !WordCharacter(value[i])) i++;
                int start=i;
                while(i<value.Length && WordCharacter(value[i])) i++;
                if(i-start>=3) prefixes.Add(value.Substring(start,3).Replace('ё','е').Replace('Ё','Е'));
            }
            return prefixes.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        static void AddWords(HashSet<string> keys,string value,Dictionary<string,string[]> cache) {
            if(string.IsNullOrEmpty(value)) return;
            string[] prefixes;
            if(!cache.TryGetValue(value,out prefixes)) {
                prefixes=Prefixes(value);
                if(cache.Count>=16384) cache.Clear();
                cache.Add(value,prefixes);
            }
            keys.UnionWith(prefixes);
        }
        void Build(World world) {
            var entries=new Dictionary<string,List<long>>(StringComparer.OrdinalIgnoreCase);
            var streets=new Dictionary<string,string[]>(StringComparer.Ordinal);
            var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var wordCache=new Dictionary<string,string[]>(StringComparer.Ordinal);
            foreach(var record in store.Records()) {
                var point=record.Item2;
                keys.Clear();
                AddWords(keys,point.Name,wordCache); AddWords(keys,point.Address,wordCache);
                if(point.Tags!=null) foreach(var tag in point.Tags)
                    if(MapNames.IsName(tag.Key) || MapNames.IsAddressPart(tag.Key)) AddWords(keys,tag.Value,wordCache);
                if(point.Street!="") {
                    string[] aliases;
                    if(!streets.TryGetValue(point.Street,out aliases)) {
                        List<StreetNames> names;
                        var prefixes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        if(world.StreetAliases.TryGetValue(RoutePlan.StreetKey(point.Street),out names))
                            foreach(var street in names) foreach(string name in street.Names) AddWords(prefixes,name,wordCache);
                        streets.Add(point.Street,aliases=prefixes.ToArray());
                    }
                    keys.UnionWith(aliases);
                }
                foreach(string key in keys) {
                    List<long> group;
                    if(!entries.TryGetValue(key,out group)) entries.Add(key,group=new List<long>());
                    group.Add(record.Item1);
                }
            }
            string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                using(var writer=new BinaryWriter(new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,1048576))) {
                    writer.Write(Magic); writer.Write(entries.Count);
                    var positions=new List<long>();
                    foreach(var group in entries) {
                        writer.Write(group.Key); positions.Add(writer.BaseStream.Position);
                        writer.Write(0L); writer.Write(group.Value.Count);
                    }
                    var offsets=new List<long>();
                    foreach(var group in entries) {
                        offsets.Add(writer.BaseStream.Position);
                        foreach(long item in group.Value) writer.Write(item);
                    }
                    for(int i=0;i<positions.Count;i++) { writer.BaseStream.Position=positions[i]; writer.Write(offsets[i]); }
                }
                if(File.Exists(path)) File.Replace(temporary,path,null); else File.Move(temporary,path);
            } finally { if(File.Exists(temporary)) File.Delete(temporary); }
        }
        internal IEnumerable<Spot> Candidates(string[] words) {
            // Short queries use the sequential index to preserve all matching possibilities.
            var prefixes=words.Where(word=>word.Length>=3 && word.Take(3).All(WordCharacter)).Select(word=>word.Substring(0,3))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(prefixes.Length==0) return store.All();
            Tuple<long,int> best=null;
            foreach(string key in prefixes) {
                Tuple<long,int> group;
                if(!groups.TryGetValue(key,out group)) return Enumerable.Empty<Spot>();
                if(best==null || group.Item2<best.Item2) best=group;
            }
            return store.ReadAt(Offsets(best));
        }
        internal IEnumerable<Spot> RandomCandidates(string[] words,Random random,int limit) {
            var prefixes=words.Where(word=>word.Length>=3 && word.Take(3).All(WordCharacter))
                .Select(word=>word.Substring(0,3)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(prefixes.Length==0) return Enumerable.Empty<Spot>();
            Tuple<long,int> best=null;
            foreach(string prefix in prefixes) {
                Tuple<long,int> group;
                if(!groups.TryGetValue(prefix,out group)) return Enumerable.Empty<Spot>();
                if(best==null || group.Item2<best.Item2) best=group;
            }
            return store.ReadAt(RandomOffsets(best,random,limit));
        }
        IEnumerable<long> RandomOffsets(Tuple<long,int> group,Random random,int limit) {
            using(var reader=new BinaryReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536))) {
                int count=group.Item2;
                var swaps=new Dictionary<int,int>();
                for(int i=0;i<Math.Min(count,limit);i++) {
                    int picked=random.Next(i,count),value,current;
                    if(!swaps.TryGetValue(picked,out value)) value=picked;
                    if(!swaps.TryGetValue(i,out current)) current=i;
                    swaps[picked]=current;
                    reader.BaseStream.Position=group.Item1+(long)value*8;
                    yield return reader.ReadInt64();
                }
            }
        }
        IEnumerable<long> Offsets(Tuple<long,int> group) {
            using(var reader=new BinaryReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536))) {
                reader.BaseStream.Position=group.Item1;
                for(int i=0;i<group.Item2;i++) yield return reader.ReadInt64();
            }
        }
    }
}
