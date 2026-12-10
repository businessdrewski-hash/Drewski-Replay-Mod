// Windows PowerShell 5.1/.NET Framework. No external runtime required.
using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Threading.Tasks;
namespace Bellum {
public sealed partial class MissionExporter {
    public bool RecoverDamagedRows;
    readonly ReplayConverter.Damage damageRows=new ReplayConverter.Damage();
    public volatile string Stage="Preparing";
    public volatile int Percent;
    public long Records;
    public string Result;
    public Task Work;
    public readonly Stopwatch Clock=new Stopwatch();
    const int Interval=15000, PageSize=256, MaxTime=604800000, MaxBucketRows=250000;
    readonly Dictionary<int,StreamWriter> writers=new Dictionary<int,StreamWriter>();
    readonly Dictionary<int,object[]> previous=new Dictionary<int,object[]>();
    readonly HashSet<int> rich=new HashSet<int>();
    readonly Dictionary<int,object[]> identities=new Dictionary<int,object[]>();
    readonly Dictionary<int,object[]> definitions=new Dictionary<int,object[]>();
    readonly Dictionary<string,Assembly> fragments=new Dictionary<string,Assembly>();
    readonly List<object> page=new List<object>();
    readonly List<string> warnings=new List<string>();
    readonly List<object> buildingRows=new List<object>();
    readonly List<object> missionObjects=new List<object>();
    readonly HashSet<string> classes=new HashSet<string>();
    string temp,spool,states,world,mission;
    string positionReference="ASL";
    long order,fragmentBytes,unsupportedProjectiles;
    int duration,stateCount,incomplete,recoveredFragmentTimes;
    object quality,recordedUtc;
    object[] origin;
    bool header;
    sealed class Assembly {public int Time,Id,Kind,Total,Size;public bool RoundedTime;public readonly Dictionary<int,int[]> Parts=new Dictionary<int,int[]>();}
    sealed class Event {public long Order;public object[] Row;}
    sealed class Actor {
        public object[] Definition,Motion;
        public int[] Refs=new[]{-1,-1,-1,-1,-1};
        public bool Dead;
        public int DeadSince=-1;
        public object[] Export(int id){return new object[]{id,Definition??new object[0],Motion??new object[0],(int[])Refs.Clone(),Dead,DeadSince};}
    }
    public void Start(string input,string output,string template){
        if(Work!=null)throw new InvalidOperationException("Already started");
        Clock.Start();Work=Task.Run(()=>Run(input,output,template));
    }
    public void Finish(){Work.GetAwaiter().GetResult();}
    static double Num(object o){
        if(!(o is int||o is long||o is double||o is decimal||o is float))throw new FormatException("Expected number");
        double n=Convert.ToDouble(o,CultureInfo.InvariantCulture);if(Double.IsNaN(n)||Double.IsInfinity(n)||Math.Abs(n)>1e12)throw new FormatException("Invalid number");return n;
    }
    static int Int(object o){double n=Num(o);if(n!=Math.Floor(n)||n<Int32.MinValue||n>Int32.MaxValue)throw new FormatException("Expected integer");return (int)n;}
    static object[] Arr(object o){var a=o as object[];if(a==null)throw new FormatException("Expected array");return a;}
    static string Str(object o){var s=o as string;if(s==null||s.Length>65536)throw new FormatException("Expected text");return s;}
    static string Safe(string s){s=Regex.Replace(s,"[^A-Za-z0-9_]+","_");return s.Substring(0,Math.Min(60,s.Length));}
    static int Id(object o){int id=Int(o);if(id<0||id>10000000)throw new FormatException("Invalid entity ID");return id;}
    static int Time(object o){int t=Int(o);if(t<0)throw new FormatException("Negative replay time");if(t>MaxTime)throw new FormatException("Replay time outside seven-day export limit");return t;}
    public static string Sqf(object v){
        if(!(v is IEnumerable))return FormatScalar(v);
        var buffer=new StringBuilder();
        AppendSqf(buffer,v);
        return buffer.ToString();
    }
    static string FormatScalar(object v){
        if(v is bool)return (bool)v?"true":"false";
        return FormatNumber(Num(v));
    }
    static void AppendSqf(StringBuilder buffer,object v){
        var text=v as string;
        if(text!=null){buffer.Append('"').Append(text.Replace("\"","\"\"")).Append('"');return;}
        var sequence=v as IEnumerable;
        if(sequence==null){buffer.Append(FormatScalar(v));return;}
        buffer.Append('[');
        bool first=true;
        foreach(object item in sequence){
            if(!first)buffer.Append(',');
            AppendSqf(buffer,item);
            first=false;
        }
        buffer.Append(']');
    }
    [ThreadStatic] static Dictionary<double,string> numberText;
    static string FormatNumber(double number){
        if(numberText==null)numberText=new Dictionary<double,string>();
        string s;
        if(numberText.TryGetValue(number,out s))return s;
        s=number.ToString("R",CultureInfo.InvariantCulture);
        if(numberText.Count>=32768)numberText.Clear();
        numberText[number]=s;return s;
    }
    static void Data(string path,object value){File.WriteAllText(path,Sqf(value),new UTF8Encoding(false));}
    IEnumerable<string> Lines(TextReader reader){
        var buffer=new char[65536];var s=new StringBuilder();int n;
        while((n=reader.Read(buffer,0,buffer.Length))>0){
            int start=0;
            while(start<n){
                int end=Array.IndexOf(buffer,'\n',start,n-start);
                int count=(end<0?n:end)-start;
                if(s.Length+count>1048576)throw new FormatException("Replay record exceeds 1 MB");
                if(end<0){s.Append(buffer,start,count);break;}
                string line;
                if(s.Length==0)line=new string(buffer,start,count);
                else {s.Append(buffer,start,count);line=s.ToString();s.Clear();}
                yield return line.TrimEnd('\r');
                start=end+1;
            }
        }
        if(s.Length>0)yield return s.ToString();
    }
    void Emit(object[] row){
        int t=Time(row[1]);duration=Math.Max(duration,t);int b=t/Interval;
        StreamWriter writer;
        if(!writers.TryGetValue(b,out writer)){
            if(writers.Count>=8){int first=writers.Keys.First();writers[first].Dispose();writers.Remove(first);}
            writer=new StreamWriter(Path.Combine(spool,b+".jsonl"),true,new UTF8Encoding(false),65536);writers.Add(b,writer);
        }
        writer.WriteLine(FastReplayJson.Write(new object[]{order++,row}));
    }
    // Exact, bounded state interning. No quantization or dropped state events.
    readonly Dictionary<string,int> stateIntern=new Dictionary<string,int>(StringComparer.Ordinal);
    readonly Queue<string> stateInternOrder=new Queue<string>();
    long stateInternChars,stateInternHits;
    int StoreState(object value){
        string key=FastReplayJson.Write(value); int known;
        if(stateIntern.TryGetValue(key,out known)){stateInternHits++;return known;}
        int id=stateCount++;page.Add(value);if(page.Count==PageSize)FlushPage();
        stateIntern.Add(key,id);stateInternOrder.Enqueue(key);stateInternChars+=key.Length;
        while(stateIntern.Count>32768 || stateInternChars>16777216){string old=stateInternOrder.Dequeue();stateInternChars-=old.Length;stateIntern.Remove(old);}
        return id;
    }
    readonly List<object> channelLayouts=new List<object>();
    readonly Dictionary<string,int> channelLayoutIds=new Dictionary<string,int>(StringComparer.Ordinal);
    // Keep every channel value; name layouts are immutable and shared across the mission.
    object CompactPage(){
        var indexes=new List<int>();var entries=new List<object>();
        foreach(object value in page){
            var pair=value as object[];
            var names=pair!=null && pair.Length==2 ? pair[0] as object[] : null;
            var values=pair!=null && pair.Length==2 ? pair[1] as object[] : null;
            if(names!=null && values!=null && names.All(x=>x is string) && values.All(x=>x is int || x is long || x is double || x is decimal)){
                string key=FastReplayJson.Write(names);int layout;
                if(!channelLayoutIds.TryGetValue(key,out layout)){layout=channelLayouts.Count;channelLayoutIds.Add(key,layout);channelLayouts.Add(names);}
                indexes.Add(entries.Count);entries.Add(new object[]{layout,values});
            }else entries.Add(value);
        }
        return indexes.Count==0 ? (object)page.ToArray() : new object[]{"BSP82G",indexes.ToArray(),entries.ToArray()};
    }
    void FlushPage(){if(page.Count==0)return;int number=(stateCount-1)/PageSize;File.WriteAllText(Path.Combine(spool,"states-"+number+".json"),FastReplayJson.Write(CompactPage()));page.Clear();}
    static object CompactChunk(object[] input){
        // Clone row containers: checkpoint/director construction still owns original rows.
        var d=(object[])input.Clone();var motions=new List<object[]>();
        d[1]=Arr(d[1]).Select(v=>{var b=(object[])Arr(v).Clone();var m=(object[])Arr(b[2]).Clone();b[2]=m;if(m.Length>0)motions.Add(m);return (object)b;}).ToArray();
        d[3]=Arr(d[3]).Select(v=>{var r=Arr(v);if(Str(r[0])=="m" || Str(r[0])=="l"){r=(object[])r.Clone();motions.Add(r);}return (object)r;}).ToArray();
        d[4]=Arr(d[4]).Select(v=>{var r=(object[])Arr(v).Clone();motions.Add(r);return (object)r;}).ToArray();
        var counts=new Dictionary<string,int>(StringComparer.Ordinal);var vectors=new Dictionary<string,object>(StringComparer.Ordinal);
        foreach(var row in motions)for(int i=3;i<row.Length;i++){if(!(row[i] is object[]))throw new FormatException("Invalid motion vector");string key=Sqf(row[i]);int n;counts.TryGetValue(key,out n);counts[key]=n+1;vectors[key]=row[i];}
        var ids=new Dictionary<string,int>(StringComparer.Ordinal);var values=new List<object>();
        foreach(var pair in counts)if(pair.Value>=2 && pair.Key.Length>=9 && (long)pair.Value*(pair.Key.Length-6)>pair.Key.Length+8){ids.Add(pair.Key,values.Count);values.Add(vectors[pair.Key]);}
        foreach(var row in motions)for(int i=3;i<row.Length;i++){int id;if(ids.TryGetValue(Sqf(row[i]),out id))row[i]=id;}
        return BuildTracks(input,d,values.ToArray());
    }
    static int LegacyTimestamp(int t){
        if(t<1000000)return t;
        double step=Math.Pow(10,Math.Floor(Math.Log10(t))-5);
        return checked((int)(Math.Round(t/step,MidpointRounding.ToEven)*step));
    }
    void RichState(object[] r){
        if(r.Length!=9)throw new FormatException("Invalid state header");
        int t=Time(r[1]),id=Int(r[2]),owner=Int(r[3]),rev=Int(r[4]),kind=Int(r[5]),part=Int(r[6]),total=Int(r[7]);
        object[] raw=Arr(r[8]);
        if(id< -1||owner<0||rev<0||kind<0||kind>5||part<0||total<1||total>1024||part>=total||raw.Length>256||((kind==3)!=(id==-1)))throw new FormatException("Invalid state fragment");
        int[] chars=raw.Select(Int).ToArray();if(chars.Any(c=>c<0||c>1114111))throw new FormatException("Invalid state characters");
        bool roundedTime=chars.Length<=12||chars.Any(c=>c>255);
        string key=owner+":"+id+":"+rev+":"+kind;Assembly a;
        if(!fragments.TryGetValue(key,out a)){
            while(fragments.Count>=2048||fragmentBytes+chars.Length>2097152){var first=fragments.First();fragmentBytes-=first.Value.Size;fragments.Remove(first.Key);incomplete++;}
            a=new Assembly{Time=t,Id=id,Kind=kind,Total=total,RoundedTime=roundedTime};fragments.Add(key,a);
        }
        if(a.Total!=total)throw new FormatException("Conflicting state revision length: "+key);
        if(a.Time!=t){
            // Legacy rs used six significant digits, while rc/rr used exact ints.
            // Accept only that encoding relationship, never arbitrary time drift.
            if(roundedTime && !a.RoundedTime && t==LegacyTimestamp(a.Time)){recoveredFragmentTimes++;}
            else if(a.RoundedTime && !roundedTime && a.Time==LegacyTimestamp(t)){a.Time=t;a.RoundedTime=false;recoveredFragmentTimes++;}
            else throw new FormatException("Conflicting state revision: "+key+" times "+a.Time+" / "+t);
        } else if(!roundedTime){a.RoundedTime=false;}
        int[] old;if(a.Parts.TryGetValue(part,out old)){if(!old.SequenceEqual(chars))throw new FormatException("Conflicting state fragment");return;}
        if(fragmentBytes+chars.Length>2097152){fragmentBytes-=a.Size;fragments.Remove(key);incomplete++;return;}
        a.Parts.Add(part,chars);a.Size+=chars.Length;fragmentBytes+=chars.Length;
        if(a.Parts.Count!=total)return;
        fragments.Remove(key);fragmentBytes-=a.Size;var text=new StringBuilder();
        for(int p=0;p<total;p++)foreach(int c in a.Parts[p])text.Append(Char.ConvertFromUtf32(c));
        object[] value=Arr(new SimpleParser(text.ToString()).Parse());
        if(kind==0 && (value.Length<23 || !(value[0] is bool)))throw new FormatException("Invalid visual state");
        if(kind==3 && value.Length!=8)throw new FormatException("Invalid environment state");
        if(kind==4){if(value.Length!=3)throw new FormatException("Invalid identity state");Str(value[0]);Str(value[1]);identities[id]=value;}
        if(kind==5){
            if(value.Length!=2)throw new FormatException("Invalid vehicle animation state");
            var names=Arr(value[0]);var phases=Arr(value[1]);
            // The capture limit only applies to the base list. Doors, gear and other
            // mechanical channels are appended. Bound the complete state by the wire limit.
            if(a.Size>65536)throw new FormatException("Vehicle animation state exceeds 65536 characters for entity "+id+" at "+a.Time+" ms");
            if(names.Length!=phases.Length)throw new FormatException("Vehicle animation count mismatch for entity "+id+" at "+a.Time+" ms: "+names.Length+" names, "+phases.Length+" phases");
            foreach(var name in names)if(Str(name).Length>256)throw new FormatException("Invalid animation name");
            foreach(var phase in phases)if(Math.Abs(Num(phase))>1e9)throw new FormatException("Invalid vehicle phase");
        }
        int reference=StoreState(value); RememberEquipment(reference,kind,value);Emit(new object[]{"s",a.Time,id,kind,reference});
    }
    void Motion(object[] r,bool full){
        int t=Time(r[1]),id=Id(r[2]);object[] pos,dir,up,vel,eye;
        if(full){if(r.Length!=18 && r.Length!=21 && r.Length!=26 && r.Length!=29 && r.Length!=31)throw new FormatException("Invalid rich motion");rich.Add(id);
            pos=r.Skip(3).Take(3).Select(v=>(object)(Num(v)/100)).ToArray();vel=r.Skip(6).Take(3).Select(v=>(object)(Num(v)/100)).ToArray();
            dir=r.Skip(9).Take(3).Select(v=>(object)(Num(v)/10000)).ToArray();up=r.Skip(12).Take(3).Select(v=>(object)(Num(v)/10000)).ToArray();eye=r.Skip(15).Take(3).Select(v=>(object)(Num(v)/10000)).ToArray();
        }else{if(r.Length!=10)throw new FormatException("Invalid legacy motion");
            pos=r.Skip(3).Take(3).Select(v=>(object)(Num(v)/10)).ToArray();double yaw=Num(r[6])*Math.PI/180;
            dir=new object[]{Math.Sin(yaw),Math.Cos(yaw),0};up=new object[]{0,0,1};vel=new object[]{0,0,0};eye=dir;
            Emit(new object[]{"a",t,id,Int(r[8])==1});
        }
        if(origin==null)origin=pos;
        var motion=new List<object>(new object[]{full?"m":"l",t,id,pos,dir,up,vel,eye});
        if(full && r.Length>=21){
            double phase=Num(r[18]),gesture=Num(r[19]),speed=Num(r[20]);
            if(phase< -1||phase>10000||gesture< -1||gesture>10000||speed<0||speed>100000)throw new FormatException("Invalid animation phase");
            motion.Add(new object[]{phase<0?-1:phase/10000,gesture<0?-1:gesture/10000,speed/1000});
        }
        if(full && r.Length>=26){
            double blend=Num(r[24]),gestureBlend=Num(r[25]);
            if(blend<0||blend>1000||gestureBlend<0||gestureBlend>1000)throw new FormatException("Invalid animation blend");
            motion.Add(r.Skip(21).Take(3).Select(v=>(object)(Num(v)/10000)).ToArray());
            motion.Add(new object[]{blend/1000,gestureBlend/1000});
        }
        if(full && r.Length>=29)motion.Add(r.Skip(26).Take(3).Select(v=>(object)(Num(v)/100)).ToArray());
        if(full && r.Length==31)motion.Add(new object[]{Num(r[29]),Num(r[30])/1000});
        Emit(motion.ToArray());
    }
    void Row(object[] r){
        if(r.Length==0)throw new FormatException("Empty row");string tag=Str(r[0]);
        if(tag=="aar"){
            if(header||r.Length!=3||!(Int(r[1])==1||Int(r[1])==2))throw new FormatException("Expected one AAR1/2 session");
            var meta=r[2] as Dictionary<string,object>;if(meta==null)throw new FormatException("Invalid AAR metadata");
            world=Str(meta["world"]);mission=Str(meta["mission"]);if(!Regex.IsMatch(world,"^[A-Za-z0-9_]{1,80}$"))throw new FormatException("Invalid terrain name");
            meta.TryGetValue("utc",out recordedUtc);
            if(meta.ContainsKey("positionReference"))positionReference=Str(meta["positionReference"]);
            if(positionReference!="ASL" && positionReference!="ATL")throw new FormatException("Unsupported position reference");
            header=true;return;
        }
        if(!header)throw new FormatException("AAR header missing");
        switch(tag){
            case "buildingDef":
                if(r.Length!=5 || !(r[2] is bool) || Arr(r[4]).Length!=3)throw new FormatException("Invalid building definition");
                Int(r[1]);Str(r[3]);foreach(var n in Arr(r[4]))Num(n);buildingRows.Add(r);break;
            case "buildingState":
                if(r.Length!=5)throw new FormatException("Invalid building state");
                Time(r[1]);Int(r[2]);Str(r[3]);Num(r[4]);if(Str(r[3])!="#damage")buildingRows.Add(r);break;
            case "missionObject":
                if(r.Length!=8 || !(r[3] is bool))throw new FormatException("Invalid mission object");
                Str(r[1]);Str(r[2]);
                for(int v=4;v<=6;v++){var vec=Arr(r[v]);if(vec.Length!=3)throw new FormatException("Invalid object vector");foreach(var n in vec)Num(n);}
                if(Num(r[7])<=0)throw new FormatException("Invalid object scale");
                missionObjects.Add(r.Skip(1).ToArray());break;
            case "entity":
                if(r.Length!=8)throw new FormatException("Invalid entity");int id=Id(r[2]);
                var def=new object[]{"e",Time(r[1]),id,Str(r[6]),Str(r[5]),Int(r[3]),Int(r[4]),r[7]};
                if(!(r[7] is bool))throw new FormatException("Invalid player flag");definitions[id]=def;if(definitions.Count>20000)throw new FormatException("20,000 entity export limit exceeded");Emit(def);break;
            case "p": previous[Id(r[2])]=(object[])r.Clone();Motion(r,false);break;
            case "d":
                if(r.Length!=10)throw new FormatException("Invalid delta");int did=Id(r[1]);object[] p;
                if(!previous.TryGetValue(did,out p))throw new FormatException("Delta without base position");
                var next=new object[]{"p",Num(p[1])+Num(r[2]),did,Num(p[3])+Num(r[3]),Num(p[4])+Num(r[4]),Num(p[5])+Num(r[5]),Num(p[6])+Num(r[6]),r[7],r[8],r[9]};previous[did]=next;Motion(next,false);break;
            case "rm":Motion(r,true);break;
            case "rs":RichState(r);break;
            case "gone":Emit(new object[]{"g",Time(r[1]),Id(r[2])});break;
            case "killed":
                if(r.Length<4 || (r.Length>4 && !(r[4] is bool)))throw new FormatException("Invalid killed effects flag");
                Emit(new object[]{"k",Time(r[1]),Id(r[2]),r.Length>4?r[4]:true});break;
            case "respawn":Emit(new object[]{"r",Time(r[1]),Id(r[2]),Int(r[3])});break;
            case "quality":quality=r[1];break;
            case "end":duration=Math.Max(duration,Time(r[1]));break;
            case "s":case "b":case "pr":case "pt":case "q":case "x":case "e":case "gt":Combat(r);break;
        }
    }
    List<Event> Bucket(int n){
        var list=new List<Event>();string file=Path.Combine(spool,n+".jsonl");if(!File.Exists(file))return list;
        using(var reader=new StreamReader(file))foreach(string line in Lines(reader)){
            object[] outer=Arr(FastReplayJson.Read(line)),r=Arr(outer[1]);string tag=Str(r[0]);int id=Int(r[2]);
            if((tag=="l"||tag=="a")&&rich.Contains(id))continue;
            if(tag=="l")r[0]="m";
            if(tag=="e"){object[] full;if(identities.TryGetValue(id,out full)){r[3]=full[0];r[4]=full[1];}classes.Add(Str(r[3]));}
            list.Add(new Event{Order=Convert.ToInt64(outer[0]),Row=r});
            if(list.Count>MaxBucketRows)throw new FormatException("A 15-second chunk exceeds 250,000 actor events; reduce capture rate/entity count");
        }
        var throws=new HashSet<string>(list.Where(e=>Str(e.Row[0])=="f" && Str(e.Row[3])=="throw").Select(e=>Str(e.Row[4])));
        list.RemoveAll(e=>Str(e.Row[0])=="f" && (Str(e.Row[3])=="throw" || (Str(e.Row[3])=="shot" && throws.Contains(Str(e.Row[4])))));
        list.Sort((a,b)=>{int c=Int(a.Row[1]).CompareTo(Int(b.Row[1]));return c!=0?c:a.Order.CompareTo(b.Order);});return list;
    }
    void Apply(Dictionary<int,Actor> actors,object[] r,ref int environment){
        string tag=Str(r[0]);int id=Int(r[2]);
        if(tag=="f")return;
        if(tag=="s"&&id==-1){environment=Int(r[4]);return;}
        if(tag=="g"){actors.Remove(id);return;}
        Actor a;if(!actors.TryGetValue(id,out a)){a=new Actor();actors.Add(id,a);}
        if(tag=="e")a.Definition=r;
        if(tag=="m")a.Motion=r;
        if(tag=="k"){if(!a.Dead)a.DeadSince=Int(r[1]);a.Dead=true;}
        if(tag=="a"){bool dead=!(bool)r[3];if(dead&&!a.Dead)a.DeadSince=Int(r[1]);if(!dead)a.DeadSince=-1;a.Dead=dead;}
        if(tag=="s"){int kind=Int(r[3]);if(kind!=3)a.Refs[kind>=4?kind-1:kind]=Int(r[4]);}
    }
    void WriteChunk(int n,object[] baseline,int env,List<Event> events,List<Event> next){
        QueueStateBlock(n,baseline,env,events);
        var ahead=new Dictionary<int,object[]>();foreach(var e in next)if(Str(e.Row[0])=="m"&&!ahead.ContainsKey(Int(e.Row[2])))ahead.Add(Int(e.Row[2]),e.Row);
        Data(Path.Combine(temp,"replay","chunks",n+".sqf"),CompactChunk(new object[]{n*Interval,baseline,env,events.Select(e=>(object)e.Row).ToArray(),ahead.Values.Cast<object>().ToArray()}));
    }
    void Run(string input,string output,string template){
        output=Path.GetFullPath(output);Directory.CreateDirectory(output);
        temp=Path.Combine(output,".bellum-export-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        spool=Path.Combine(temp,"work");states=Path.Combine(temp,"replay","states");Directory.CreateDirectory(spool);Directory.CreateDirectory(states);Directory.CreateDirectory(Path.Combine(temp,"replay","chunks"));
        try{
            Stage="Reading recording and sorting to disk";
            using(var file=new FileStream(input,FileMode.Open,FileAccess.Read,FileShare.Read,65536)){
                Stream stream=file;if(input.EndsWith(".gz",StringComparison.OrdinalIgnoreCase))stream=new GZipStream(file,CompressionMode.Decompress,true);
                using(stream)using(var reader=new StreamReader(stream,Encoding.UTF8,true,65536))foreach(string line in Lines(reader)){
                    if(String.IsNullOrWhiteSpace(line))continue;
                    var row=Arr(FastReplayJson.Read(line));
                    try {Row(row);Records++;}
                    catch(FormatException ex){
                        if(!RecoverDamagedRows || !new[]{"Invalid entity","Invalid player flag","Non-data state value",
                            "Invalid killed effects flag","Negative replay time","Invalid object vector"}.Contains(ex.Message))throw;
                        damageRows.Note(row);
                    }
                    Percent=(int)Math.Min(70,70.0*file.Position/Math.Max(1,file.Length));
                }
            }
            if(!header||definitions.Count==0)throw new FormatException("Recording has no entities");
            FinishCombat();
            foreach(var writer in writers.Values)writer.Dispose();writers.Clear();FlushPage();
            Data(Path.Combine(temp,"replay","state-layouts.sqf"),channelLayouts.ToArray());
            Data(Path.Combine(temp,"replay","mission-objects.sqf"),missionObjects.ToArray());
            Data(Path.Combine(temp,"replay","building-states.sqf"),buildingRows.ToArray());
            incomplete+=fragments.Count;fragments.Clear();
            if(recoveredFragmentTimes>0)warnings.Add("Recovered legacy rounded state-fragment timestamps: "+recoveredFragmentTimes+". Used exact timestamp from matching revision fragments; payload unchanged.");
            if(incomplete>0)warnings.Add("Incomplete state revisions: "+incomplete+". Affected state may be missing.");
            if(rich.Count<definitions.Count)warnings.Add("Legacy fallback for "+(definitions.Count-rich.Count)+" entities: position/yaw only; absent equipment and animation history cannot be recovered.");
            warnings.Add("Combat playback uses native firearm effects where supported: ordinary bullets are immediately removed by FiredMan. Unsupported weapons use sound-only fallback. Flight highlights interpolate recorded points. Material-specific impacts are unavailable in legacy recordings. Confirmed collision points produce neutral dust. Grenades follow recorded paths and detonate the recorded ammo class locally. Replay actors and nearby scenery are protected; third-party scripted effects are not deterministic.");
            if(quality==null)warnings.Add("Source recording has no quality summary; completeness is unknown.");
            else {
                var q=quality as Dictionary<string,object>;
                if(q!=null){
                    q["exportDamage"]=damageRows.ToJson();
                    long bad=(q.ContainsKey("malformed")?Convert.ToInt64(q["malformed"]):0)+damageRows.Count;
                    q["malformed"]=bad;
                    q["partial"]=bad>0 || incomplete>0 || !Object.Equals(q["complete"],true) ||
                        new[]{"sequenceGaps","sequenceConflicts","serverDropped","ownerDropped"}.Any(k=>q.ContainsKey(k)&&Num(q[k])>0);
                    if(bad>0)warnings.Add("PARTIAL replay. Skipped "+bad+" malformed records. See decoderDamage and exportDamage in the report. Keep the original recording.");
                }
                if(q==null||!q.ContainsKey("complete")||!(q["complete"] is bool)||!(bool)q["complete"])warnings.Add("Source recording ended without a clean completion marker.");
                if(q!=null)foreach(string k in new[]{"sequenceGaps","sequenceConflicts","sequencePrecisionPackets","serverDropped","ownerDropped","malformed"})if(q.ContainsKey(k)&&Num(q[k])>0)warnings.Add("Source quality "+k+": "+q[k]);
            }
            Stage="Building checkpoints and playback chunks";
            int chunks=duration/Interval+1,environment=-1;var actors=new Dictionary<int,Actor>();
            List<Event> current=Bucket(0);
            for(int n=0;n<chunks;n++){
                var baseline=actors.OrderBy(x=>x.Key).Select(x=>(object)x.Value.Export(x.Key)).ToArray();int env=environment;
                foreach(var e in current){ResolveLegacyEffect(actors,e.Row);Apply(actors,e.Row,ref environment);}
                var next=n+1<chunks?Bucket(n+1):new List<Event>();WriteChunk(n,baseline,env,current,next);current=next;
                Percent=70+(int)(25.0*(n+1)/chunks);
            }
            if(classes.Count==0)throw new FormatException("No playable entity definitions");
            Stage="Writing standalone mission";
            object[] start=origin??new object[]{100,100,10};
            Data(Path.Combine(temp,"replay","manifest.sqf"),new object[]{1,world,mission,duration,Interval,chunks,classes.OrderBy(s=>s).ToArray(),start,warnings.ToArray(),rich.Count>0,positionReference});
            File.WriteAllText(Path.Combine(temp,"export-report.json"),FastReplayJson.Write(new Dictionary<string,object>{{"source",Path.GetFileName(input)},{"world",world},{"mission",mission},{"utc",recordedUtc},{"durationMs",duration},{"chunks",chunks},{"states",stateCount},{"internedStateEvents",stateInternHits},{"entities",definitions.Count},{"richEntities",rich.Count},{"warnings",warnings},{"sourceQuality",quality},{"ignoredProjectileRecords",unsupportedProjectiles},{"combatEffects",combatEffects},{"grenadePaths",grenadePaths}}),new UTF8Encoding(false));
            // Only this job's verified private spool is removed, never input files.
            if(Path.GetFullPath(spool)!=Path.Combine(Path.GetFullPath(temp),"work"))throw new IOException("Invalid work path");
            Directory.Delete(spool,true);
            string stem=Path.GetFileName(input);if(stem.EndsWith(".gz"))stem=Path.GetFileNameWithoutExtension(stem);stem=Path.GetFileNameWithoutExtension(stem);
            string final=Path.Combine(output,"Bellum_v2_8_102_"+Safe(stem)+"."+world);
            if(Directory.Exists(final)||File.Exists(final))throw new IOException("Output already exists; choose another output folder: "+final);
            Directory.Move(temp,final);Result=final;Percent=100;Stage="Finished";
        }catch{Stage="Failed; incomplete export left at "+temp;throw;}
        finally{foreach(var writer in writers.Values)writer.Dispose();writers.Clear();}
    }
    // Strict simple-array parser; SQF code, identifiers and null are not accepted.
    sealed class SimpleParser {
        static readonly Regex Token=new Regex(@"\G(true|false|-?(?:\d+(?:\.\d*)?|\.\d+)(?:e[+-]?\d+)?)",RegexOptions.IgnoreCase|RegexOptions.Compiled);
        readonly string text;int at,nodes;
        public SimpleParser(string s){if(s.Length>131072)throw new FormatException("State too large");text=s;}
        void Space(){while(at<text.Length&&Char.IsWhiteSpace(text[at]))at++;}
        public object Parse(){object v=Value(0);Space();if(at!=text.Length)throw new FormatException("Trailing state data");return v;}
        object Value(int depth){
            if(depth>32||++nodes>65536)throw new FormatException("State nesting limit");Space();if(at>=text.Length)throw new FormatException("Truncated state");char c=text[at++];
            if(c=='['){var a=new List<object>();Space();if(at<text.Length&&text[at]==']'){at++;return a.ToArray();}
                while(true){a.Add(Value(depth+1));Space();if(at>=text.Length)throw new FormatException("Truncated array");c=text[at++];if(c==']')return a.ToArray();if(c!=',')throw new FormatException("Invalid array");}}
            if(c=='"'){var s=new StringBuilder();while(at<text.Length){c=text[at++];if(c=='"'){if(at<text.Length&&text[at]=='"'){s.Append('"');at++;}else return s.ToString();}else s.Append(c);}throw new FormatException("Truncated string");}
            at--;var m=Token.Match(text,at);
            if(!m.Success)throw new FormatException("Non-data state value");at+=m.Length;if(m.Value.ToLowerInvariant()=="true")return true;if(m.Value.ToLowerInvariant()=="false")return false;
            double n;if(!Double.TryParse(m.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out n)||Double.IsNaN(n)||Double.IsInfinity(n))throw new FormatException("Invalid numeric state");return n;
        }
    }
}
}

