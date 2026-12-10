using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace Bellum {
public sealed partial class MissionExporter {
    // Temporary JSON pages permit random reads while building checkpoints.
    // Only IDs and serialized payloads for the current 16 chunks stay in memory.
    readonly List<SortedDictionary<int,string>> blockGroup=new List<SortedDictionary<int,string>>();
    readonly Dictionary<int,object[]> pageCache=new Dictionary<int,object[]>();
    readonly Queue<int> pageOrder=new Queue<int>();
    string StateEntry(int id) {
        int n=id/PageSize;
        object[] entries;
        if(!pageCache.TryGetValue(n,out entries)) {
            var page=Arr(FastReplayJson.Read(File.ReadAllText(Path.Combine(spool,"states-"+n+".json"))));
            bool compact=page.Length>0 && page[0] is string && (string)page[0]=="BSP82G";
            var indexes=compact?new HashSet<int>(Arr(page[1]).Select(Int)):new HashSet<int>();
            var values=compact?Arr(page[2]):page;
            entries=new object[values.Length];
            for(int i=0;i<values.Length;i++) {
                if(indexes.Contains(i)){var pair=Arr(values[i]);entries[i]=new object[]{true,pair[0],pair[1]};}
                else entries[i]=new object[]{false,values[i]};
            }
            pageCache.Add(n,entries);pageOrder.Enqueue(n);
            if(pageOrder.Count>128)pageCache.Remove(pageOrder.Dequeue());
        }
        int slot=id%PageSize;
        string encoded=entries[slot] as string;
        if(encoded==null){encoded=Sqf(entries[slot]);entries[slot]=encoded;}
        return encoded;
    }
    void QueueStateBlock(int n,object[] baseline,int env,List<Event> events) {
        var ids=new SortedSet<int>();
        if(env>=0)ids.Add(env);
        foreach(object b in baseline)foreach(object v in (System.Collections.IEnumerable)Arr(b)[3])if(Int(v)>=0)ids.Add(Int(v));
        foreach(var e in events)if(Str(e.Row[0])=="s")ids.Add(Int(e.Row[4]));
        var block=new SortedDictionary<int,string>();
        foreach(int id in ids)block[id]=StateEntry(id);
        blockGroup.Add(block);
        if(blockGroup.Count==16 || n==duration/Interval)FlushStateGroup(n+1-blockGroup.Count);
    }
    void FlushStateGroup(int first) {
        string directory=Path.Combine(temp,"replay","state-blocks");Directory.CreateDirectory(directory);
        var counts=new Dictionary<string,int>(StringComparer.Ordinal);
        foreach(var block in blockGroup)foreach(string s in block.Values){int count;counts.TryGetValue(s,out count);counts[s]=count+1;}
        var pool=counts.Where(k=>(long)(k.Value-1)*k.Key.Length>5L*k.Value+1).Select(k=>k.Key).ToList();
        var ids=new Dictionary<string,int>(StringComparer.Ordinal);
        for(int i=0;i<pool.Count;i++)ids.Add(pool[i],i);
        File.WriteAllText(Path.Combine(directory,"pool"+(first/16)+".sqf"),"["+String.Join(",",pool)+"]",new System.Text.UTF8Encoding(false));
        for(int i=0;i<blockGroup.Count;i++){
            var runs=new List<string>();var values=new List<string>();int start=-1,last=-2;
            foreach(var item in blockGroup[i]){
                if(item.Key!=last+1){
                    if(values.Count>0)runs.Add("["+start+",["+String.Join(",",values)+"]]");
                    start=item.Key;values.Clear();
                }
                int entry;values.Add(ids.TryGetValue(item.Value,out entry)?entry.ToString(System.Globalization.CultureInfo.InvariantCulture):item.Value);
                last=item.Key;
            }
            if(values.Count>0)runs.Add("["+start+",["+String.Join(",",values)+"]]");
            File.WriteAllText(Path.Combine(directory,(first+i)+".sqf"),"["+String.Join(",",runs)+"]",new System.Text.UTF8Encoding(false));
        }
        blockGroup.Clear();
    }
}}
