using System;
using System.Collections.Generic;

namespace AudioDrive;

internal static class RandomSequence {
    // Fisher-Yates with a sparse prefix for queries that stop after a few hits.
    internal static IEnumerable<int> Indices(int count,Random random) {
        var swaps=new Dictionary<int,int>();
        for(int i=0;i<count;i++) {
            if(swaps.Count>=(count-i)/12 && swaps.Count>32) {
                var tail=new int[count-i];
                for(int j=0;j<tail.Length;j++) tail[j]=swaps.GetValueOrDefault(i+j,i+j);
                swaps.Clear();
                for(int j=0;j<tail.Length;j++) {
                    int pick=random.Next(i+j,count)-i;
                    int value=tail[pick];
                    tail[pick]=tail[j];
                    yield return value;
                }
                yield break;
            }
            int index=random.Next(i,count);
            int result=swaps.GetValueOrDefault(index,index);
            if(index!=i) swaps[index]=swaps.GetValueOrDefault(i,i);
            swaps.Remove(i);
            yield return result;
        }
    }
}
