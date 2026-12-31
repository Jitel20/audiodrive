using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;

namespace AudioDrive {
    // Prefix postings are an inexpensive prefilter. The existing PointSearch still
    // verifies names, translations, house numbers and the geographic street aliases.
    sealed class TextSearchIndex {
        internal const string Suffix=".text-v2.bin";
        internal const string NameSuffix=".text-v1.bin";
        const string LocalityPrefix="\0locality:";
        internal static bool IsLocality(string key) {
            if(!key.StartsWith("addr:",StringComparison.Ordinal)) return false;
            var field=key.AsSpan(5);
            int separator=field.IndexOf(':');
            if(separator>=0) field=field[..separator];
            return field is "city" or "town" or "village" or "hamlet";
        }
        const int Magic=0x41545831;
        readonly string path;
        readonly AddressStore store;
        readonly Dictionary<string,IndexRange> groups=new Dictionary<string,IndexRange>(StringComparer.OrdinalIgnoreCase);
        TextSearchIndex(string path,AddressStore store) { this.path=path; this.store=store; }
        TextSearchIndex[] parts;
        Dictionary<string,HashSet<string>> extraPrefixes;
        internal static TextSearchIndex Join(RegionalMap[] regions,Func<World,TextSearchIndex> get,
            Dictionary<string,HashSet<string>> extra) {
            if(regions.Any(r=>get(r.Map)==null)) return null;
            var combined=new TextSearchIndex(null,null) {parts=regions.SelectMany(r=>get(r.Map).parts).ToArray()};
            foreach(var part in combined.parts) part.extraPrefixes=extra;
            return combined;
        }
        internal static Dictionary<string,HashSet<string>> Aliases(World world) {
            // A neighbouring extract may supply a translation for a previously
            // indexed street. Widen only the affected prefix lists. The normal
            // address matcher verifies the full name and geographic proximity.
            var extra=new Dictionary<string,HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach(var street in world.StreetAliases.Values.SelectMany(s=>s).Where(s=>s.Names.Length>1).Distinct()) {
                var keys=street.Names.SelectMany(Prefixes).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                foreach(var key in keys) {
                    if(!extra.TryGetValue(key,out var options)) extra.Add(key,options=new(StringComparer.OrdinalIgnoreCase));
                    options.UnionWith(keys);
                }
            }
            return extra;
        }
        internal static TextSearchIndex Open(string path,AddressStore store,World world) =>
            Open(path,store,world,store==world.DiskAddresses);
        static TextSearchIndex Open(string path,AddressStore store,World world,bool addresses) {
            var result=new TextSearchIndex(path,store);
            if(store.Parts!=null) {
                result.parts=store.Parts.Select(p=>Open(p.FilePath+(addresses ? Suffix : NameSuffix),p,world,addresses)).ToArray();
                return result;
            }
            try { result.ReadHeader(); return result; }
            catch(InvalidDataException) { result.groups.Clear(); }
            catch(IOException) { result.groups.Clear(); }
            catch(ArgumentException) { result.groups.Clear(); }
            catch(FormatException) { result.groups.Clear(); }
            result.Build(world,addresses);
            result.ReadHeader();
            return result;
        }
        void ReadHeader() => IndexDirectory.Read(path,Magic,sizeof(long),groups);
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
        void Build(World world,bool addresses) {
            using(var entries=new IndexBuilder<long>(path,StringComparer.OrdinalIgnoreCase,
                (writer,value)=>writer.Write(value),reader=>reader.ReadInt64(),null,1048576)) {
                var streets=new Dictionary<string,string[]>(StringComparer.Ordinal);
                var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var wordCache=new Dictionary<string,string[]>(StringComparer.Ordinal);
                foreach(var record in store.Records()) {
                    var point=record.Point;
                    keys.Clear();
                    AddWords(keys,point.Name,wordCache); AddWords(keys,point.Address,wordCache);
                    if(point.Tags!=null) foreach(var tag in point.Tags) {
                        if(MapNames.IsName(tag.Key) || MapNames.IsAddressPart(tag.Key)) AddWords(keys,tag.Value,wordCache);
                        if(addresses && IsLocality(tag.Key) && !string.IsNullOrWhiteSpace(tag.Value))
                            keys.Add(LocalityPrefix+tag.Value);
                    }
                    if(point.Street!="") {
                        string[] aliases;
                        if(!streets.TryGetValue(point.Street,out aliases)) {
                            List<StreetNames> names;
                            var prefixes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            if(world.StreetAliases.TryGetValue(RoutePlan.StreetKey(point.Street),out names))
                                foreach(var street in names) foreach(string name in street.Names) AddWords(prefixes,name,wordCache);
                            if(streets.Count>=16384) streets.Clear();
                            streets.Add(point.Street,aliases=prefixes.ToArray());
                        }
                        keys.UnionWith(aliases);
                    }
                    foreach(string key in keys) entries.Add(key,record.Offset);
                }
                entries.Save(Magic,8);
            }
        }
        internal IEnumerable<Spot> Candidates(string[] words) {
            if(parts!=null) return parts.SelectMany(p=>p.Candidates(words));
            // Short queries use the sequential index to preserve all matching possibilities.
            var prefixes=words.Where(word=>word.Length>=3 && word.Take(3).All(WordCharacter)).Select(word=>word.Substring(0,3))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(prefixes.Length==0) return store.All();
            if(extraPrefixes!=null && prefixes.Any(extraPrefixes.ContainsKey)) {
                var options=prefixes.Select(key=>extraPrefixes.TryGetValue(key,out var keys) ?
                    keys.Where(groups.ContainsKey).Select(k=>groups[k]).ToArray() :
                    groups.TryGetValue(key,out var only) ? new[]{only} : Array.Empty<IndexRange>())
                    .MinBy(group=>group.Sum(g=>(long)g.Count));
                return store.ReadAt(options.SelectMany(Offsets).Distinct());
            }
            var lists=new List<IndexRange>();
            foreach(string key in prefixes) {
                IndexRange group;
                if(!groups.TryGetValue(key,out group)) return Enumerable.Empty<Spot>();
                lists.Add(group);
            }
            // All prefixes are necessary. Avoid opening an unbounded number of
            // streams or scanning a huge list to test a handful of rare hits.
            var ordered=lists.OrderBy(g=>g.Count).Take(4).ToArray();
            IEnumerable<long> hits=Offsets(ordered[0]);
            for(int i=1;i<ordered.Length && ordered[i].Count<=32L*ordered[0].Count;i++)
                hits=IntersectSorted(hits,Offsets(ordered[i]));
            return store.ReadAt(hits);
        }
        static IEnumerable<long> IntersectSorted(IEnumerable<long> left,IEnumerable<long> right) {
            using(var other=right.GetEnumerator()) {
                long current=-1;
                foreach(long offset in left) {
                    while(current<offset) {
                        if(!other.MoveNext()) yield break;
                        current=other.Current;
                    }
                    if(current==offset) yield return offset;
                }
            }
        }
        internal IEnumerable<Spot> RandomLocality(string query,Random random,System.Threading.CancellationToken cancel) {
            if(parts==null) return LocalityMatches(query,random,cancel).Items;
            var matches=new List<(int,IEnumerable<Spot>)>();
            foreach(var part in parts) matches.Add(part.LocalityMatches(query,random,cancel));
            return AddressStore.ShuffleParts(matches,random).Where(p=>p!=null);
        }
        (int Count,IEnumerable<Spot> Items) LocalityMatches(string query,Random random,System.Threading.CancellationToken cancel) {
            // Use complete locality names so short names, translations and names
            // sharing a prefix cannot be crowded out by unrelated street postings.
            var ranges=new List<(int End,long Offset)>();
            int count=0;
            foreach(var pair in groups) {
                cancel.ThrowIfCancellationRequested();
                if(!pair.Key.StartsWith(LocalityPrefix,StringComparison.Ordinal) ||
                    pair.Key.IndexOf(query,LocalityPrefix.Length,StringComparison.CurrentCultureIgnoreCase)<0) continue;
                count=checked(count+pair.Value.Count);
                ranges.Add((count,pair.Value.Offset));
            }
            return (count,count==0 ? Enumerable.Empty<Spot>() : store.ReadAt(Pick(),preserveCount:true));

            IEnumerable<long> Pick() {
                using var reader=new BinaryReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,4096,FileOptions.RandomAccess));
                foreach(int index in RandomSequence.Indices(count,random)) {
                    cancel.ThrowIfCancellationRequested();
                    int lo=0,hi=ranges.Count-1;
                    while(lo<hi) {
                        int mid=lo+(hi-lo)/2;
                        if(index<ranges[mid].End) hi=mid; else lo=mid+1;
                    }
                    int start=lo==0 ? 0 : ranges[lo-1].End;
                    reader.BaseStream.Position=ranges[lo].Offset+(long)(index-start)*8;
                    yield return reader.ReadInt64();
                }
            }
        }
        IEnumerable<long> Offsets(IndexRange group) {
            using(var reader=new BinaryReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536))) {
                reader.BaseStream.Position=group.Offset;
                for(int i=0;i<group.Count;i++) yield return reader.ReadInt64();
            }
        }
    }
}
