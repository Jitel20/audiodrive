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
        internal sealed record Alias(int Region,StreetNames Street,string[] Keys);
        Dictionary<string,List<Alias>> extraPrefixes;
        internal static TextSearchIndex Join(RegionalMap[] regions,Func<World,TextSearchIndex> get,
            Dictionary<string,List<Alias>> extra) {
            if(regions.Any(r=>get(r.Map)==null)) return null;
            var combined=new TextSearchIndex(null,null) {parts=regions.SelectMany(r=>get(r.Map).parts).ToArray()};
            foreach(var part in combined.parts) part.extraPrefixes=extra;
            return combined;
        }
        // Capture ownership before Include merges the street dictionaries. Each
        // region's own aliases are already in its on-disk postings.
        internal static Dictionary<string,List<Alias>> Aliases(World[] maps) {
            var extra=new Dictionary<string,List<Alias>>(StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<maps.Length;i++)
                foreach(var street in maps[i].StreetAliases.Values.SelectMany(s=>s).Where(s=>s.Names.Length>1).Distinct()) {
                    var keys=street.Names.SelectMany(Prefixes).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    var alias=new Alias(i,street,keys);
                    foreach(var key in keys) {
                        if(!extra.TryGetValue(key,out var options)) extra.Add(key,options=new());
                        options.Add(alias);
                    }
                }
            return extra;
        }
        HashSet<string> NeighbourKeys(string key) {
            if(extraPrefixes==null || !extraPrefixes.TryGetValue(key,out var aliases)) return null;
            HashSet<string> keys=null;
            foreach(var alias in aliases) {
                if(alias.Region==store.Region.Number || !store.Near(alias.Street)) continue;
                keys??=new(StringComparer.OrdinalIgnoreCase);
                keys.UnionWith(alias.Keys);
            }
            return keys;
        }
        internal static TextSearchIndex Open(string path,AddressStore store,World world,Action<int> progress=null) =>
            Open(path,store,world,store==world.DiskAddresses,progress);
        static TextSearchIndex Open(string path,AddressStore store,World world,bool addresses,Action<int> progress) {
            var result=new TextSearchIndex(path,store);
            if(store.Parts!=null) {
                result.parts=store.IndexParts((p,report)=>Open(p.FilePath+(addresses ? Suffix : NameSuffix),p,world,addresses,report),progress);
                return result;
            }
            if(!CacheReadGuard.Invalid(path)) try { result.ReadHeader(); return result; }
            catch(InvalidDataException) { result.groups.Clear(); }
            catch(IOException error) when(CacheBusyException.Locked(error)) { throw new CacheBusyException(error); }
            catch(IOException) { result.groups.Clear(); }
            catch(ArgumentException) { result.groups.Clear(); }
            catch(FormatException) { result.groups.Clear(); }
            MapPreparation.Current?.MissingIndex(path);
            result.Build(world,addresses,progress);
            result.ReadHeader();
            CacheReadGuard.Replaced(path);
            return result;
        }
        void ReadHeader() => IndexDirectory.Read(path,Magic,sizeof(long),groups,PackedCache.Open);
        static bool WordCharacter(char value) {
            return char.IsLetterOrDigit(value) || value=='-' || value=='/' ||
                CharUnicodeInfo.GetUnicodeCategory(value)==UnicodeCategory.NonSpacingMark;
        }
        static IEnumerable<string> Prefixes(string value) {
            var result=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddWords(result,value,null);
            return result;
        }
        static char Fold(char c) => c=='ё' ? 'е' : c=='Ё' ? 'Е' : c;
        // A house number makes most full addresses unique. Cache only the
        // three UTF-16 code units actually used by the search index.
        static void AddWords(HashSet<string> keys,string value,Dictionary<ulong,string> cache) {
            if(value==null || value.Length<3) return;
            int i=0;
            while(i<value.Length) {
                while(i<value.Length && !WordCharacter(value[i])) i++;
                int start=i;
                while(i<value.Length && WordCharacter(value[i])) i++;
                if(i-start<3) continue;
                char a=Fold(value[start]),b=Fold(value[start+1]),c=Fold(value[start+2]);
                ulong code=((ulong)a<<32)|((ulong)b<<16)|c;
                if(cache==null || !cache.TryGetValue(code,out string prefix)) {
                    prefix=new string([a,b,c]);
                    if(cache!=null) {
                        if(cache.Count>=16384 && MapMemory.Enabled) cache.Clear();
                        cache.Add(code,prefix);
                    }
                }
                keys.Add(prefix);
            }
        }
        internal sealed class Builder : IDisposable {
            readonly IndexBuilder<long> entries;
            readonly World world;
            readonly bool addresses;
            readonly Dictionary<string,string[]> streets=new(StringComparer.Ordinal);
            readonly HashSet<string> keys=new(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<ulong,string> prefixes=new();
            readonly Dictionary<string,string> localities=new(StringComparer.Ordinal);
            internal Builder(string path,World world,bool addresses,int limit=1048576) {
                this.world=world; this.addresses=addresses;
                entries=new IndexBuilder<long>(path,StringComparer.OrdinalIgnoreCase,
                    (writer,value)=>writer.Write(value),reader=>reader.ReadInt64(),null,limit);
            }
            internal void Append(long offset,Spot point) {
                keys.Clear();
                AddWords(keys,point.Name,prefixes);
                AddWords(keys,point.Address,prefixes);
                if(point.Tags!=null) foreach(var tag in point.Tags) {
                    if((MapNames.IsName(tag.Key) || MapNames.IsAddressPart(tag.Key)) &&
                        tag.Value!=point.Name && tag.Value!=point.Address) AddWords(keys,tag.Value,prefixes);
                    if(addresses && IsLocality(tag.Key) && !string.IsNullOrWhiteSpace(tag.Value)) {
                        if(!localities.TryGetValue(tag.Value,out var locality)) {
                            if(localities.Count>=1024 && MapMemory.Enabled) localities.Clear();
                            localities.Add(tag.Value,locality=LocalityPrefix+tag.Value);
                        }
                        keys.Add(locality);
                    }
                }
                if(point.Street!="" && world.StreetAliases.Count!=0) {
                    if(!streets.TryGetValue(point.Street,out var aliases)) {
                        aliases=Array.Empty<string>();
                        if(world.StreetAliases.TryGetValue(RoutePlan.StreetKey(point.Street),out var names)) {
                            var translated=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            foreach(var street in names) foreach(string name in street.Names)
                                AddWords(translated,name,prefixes);
                            aliases=translated.ToArray();
                        }
                        if(streets.Count>=16384 && MapMemory.Enabled) streets.Clear();
                        streets.Add(point.Street,aliases);
                    }
                    foreach(string alias in aliases) keys.Add(alias);
                }
                foreach(string key in keys) entries.Add(key,offset);
            }
            internal void Save() => entries.Save(Magic,sizeof(long),PackedCache.Create);
            public void Dispose() => entries.Dispose();
        }
        void Build(World world,bool addresses,Action<int> progress) {
            using var builder=new Builder(path,world,addresses);
            store.ScanForIndex(builder.Append,progress);
            builder.Save();
        }
        internal IEnumerable<Spot> Candidates(string[] words) {
            if(parts!=null) return parts.SelectMany(p=>p.Candidates(words));
            // Short queries use the sequential index to preserve all matching possibilities.
            var prefixes=words.Where(word=>word.Length>=3 && word.Take(3).All(WordCharacter)).Select(word=>word.Substring(0,3))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(prefixes.Length==0) return store.All();
            var extra=extraPrefixes==null?null:prefixes.Select(NeighbourKeys).ToArray();
            if(extra!=null && extra.Any(keys=>keys!=null)) {
                var options=prefixes.Select((key,i)=>extra[i] is {} keys ?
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
                using var reader=new BinaryReader(PackedCache.Open(path));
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
            using(var reader=new BinaryReader(PackedCache.Open(path))) {
                reader.BaseStream.Position=group.Offset;
                for(int i=0;i<group.Count;i++) yield return reader.ReadInt64();
            }
        }
    }
}
