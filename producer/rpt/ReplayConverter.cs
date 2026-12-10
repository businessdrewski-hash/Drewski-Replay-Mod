// Windows PowerShell 5.1 / .NET Framework; no external runtime installation.
// Ordered parsing preserves delta/session state; bounded blocks feed a gzip worker.
using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
namespace Bellum {
public sealed class ReplayConverter {
    public long BytesRead, TotalBytes, Records;
    public volatile string Stage = "Starting";
    public readonly ConcurrentQueue<string> Messages = new ConcurrentQueue<string>();
    public Task Work;
    public readonly Stopwatch Clock = new Stopwatch();
    private readonly CancellationTokenSource cancel = new CancellationTokenSource();
    private Session current;
    private long malformed;
    private int serial, outputs;
    public int RequestedSession;
    public bool RecoverDamagedRows;
    public sealed class Damage {
        public long Count;
        public int? FirstMs, LastMs;
        public readonly SortedSet<int> Actors=new SortedSet<int>();
        public bool MoreActors;
        // Same field names and order as the framework serializer wrote, so a
        // recorded report keeps its shape without a reflection-based writer.
        public Dictionary<string,object> ToJson(){
            return new Dictionary<string,object>{
                {"Count",Count},{"FirstMs",FirstMs},{"LastMs",LastMs},{"Actors",Actors},{"MoreActors",MoreActors}};
        }
        public void Note(object[] row){
            Count++;
            if(row.Length<2 || !(row[0] is string))return;
            string tag=(string)row[0];
            if(tag=="buildingDef" || tag=="missionObject" || tag=="session")return;
            if(row[1] is int && (int)row[1]>=0){
                int t=(int)row[1];
                if(!FirstMs.HasValue || FirstMs>t)FirstMs=t;
                if(!LastMs.HasValue || LastMs<t)LastMs=t;
            }
            if(row.Length<3 || !(row[2] is int) || (int)row[2]<0 ||
               !new[]{"rd","rm","rs","rr","p","entity","gone","killed","v"}.Contains(tag))return;
            int id=(int)row[2];
            if(Actors.Count<64)Actors.Add(id);else if(!Actors.Contains(id))MoreActors=true;
        }
    }
    private sealed class Session {
        public string File, Partial;
        public readonly Damage DamageRows=new Damage();
        public long Last, Gaps, Conflicts, Records, Dropped, BadStart, PrecisionPackets;
        public double LastLow, LastHigh;
        public int HeightCount;
        public bool TerrainDone;
        public readonly Dictionary<string,object[]> Positions=new Dictionary<string,object[]>();
        public readonly WireDecoder Wire=new WireDecoder();
        public readonly Dictionary<string,double[]> Projectiles=new Dictionary<string,double[]>();
        public readonly Dictionary<string,long> OwnerLoss=new Dictionary<string,long>();
        public readonly HashSet<int> Heights=new HashSet<int>();
        public readonly HashSet<string> Recent=new HashSet<string>();
        public readonly Queue<string> RecentOrder=new Queue<string>();
        public readonly BlockingCollection<string> Blocks=new BlockingCollection<string>(8);
        public readonly StringBuilder Buffer=new StringBuilder(262144);
        public Task Compression;
    }
    public void Start(string input,string output) {
        if(Work!=null)throw new InvalidOperationException("Already started");
        Clock.Start(); Work=Task.Run(()=>Run(input,output));
    }
    public void Cancel(){cancel.Cancel();}
    public void Finish(){Work.GetAwaiter().GetResult();}
    private static long Int(object x){return Convert.ToInt64(x,CultureInfo.InvariantCulture);}
    private static double Num(object x){return Convert.ToDouble(x,CultureInfo.InvariantCulture);}
    private static bool Finite(object x){
        if(!(x is int || x is long || x is double || x is decimal || x is float))return false;
        double v=Num(x);return !Double.IsNaN(v) && !Double.IsInfinity(v) && Math.Abs(v)<1e10;
    }
    private static string Key(object x){return Convert.ToString(x,CultureInfo.InvariantCulture);}
    private static string Text(object x){
        var a=x as object[];
        if(a==null || a.Length>256)throw new FormatException("Invalid recorder text");
        var b=new StringBuilder();
        foreach(var v in a){
            if(!Finite(v) || Num(v)!=Math.Floor(Num(v)) || Num(v)<0 || Num(v)>1114111)throw new FormatException("Invalid recorder text");
            b.Append(Char.ConvertFromUtf32((int)Int(v)));
        }
        return b.ToString();
    }
    private static string Safe(string s){s=Regex.Replace(s,"[^a-zA-Z0-9_-]+","_");return s.Length==0?"mission":s.Substring(0,Math.Min(70,s.Length));}
    private void FlushBlock(){
        if(current.Buffer.Length==0)return;
        string block=current.Buffer.ToString();current.Buffer.Clear();
        // Observe worker failure while blocked on output; disk errors cannot deadlock the queue.
        while(true){
            cancel.Token.ThrowIfCancellationRequested();
            if(current.Compression.IsCompleted){current.Compression.GetAwaiter().GetResult();throw new IOException("Compression ended unexpectedly");}
            if(current.Blocks.TryAdd(block,100,cancel.Token))return;
        }
    }
    private void Write(object[] row){
        if(Key(row[0])=="b" && (row.Length==8 || row.Length==9)){
            string key=Key(row[2])+":"+Key(row[3])+":"+Key(row[7]);double[] track;
            if(!current.Projectiles.TryGetValue(key,out track)){
                track=new double[]{current.Projectiles.Count,Num(row[7]),0,0,0};current.Projectiles.Add(key,track);
                Write(new object[]{"pr",track[0],row[2],row[3],row[7]});
            }
            double t=Num(row[1]),x=Num(row[4]),y=Num(row[5]),z=Num(row[6]);
            row=new object[]{"pt",track[0],t-track[1],x-track[2],y-track[3],z-track[4],row.Length==9?row[8]:0};
            track[1]=t;track[2]=x;track[3]=y;track[4]=z;
        }
        current.Buffer.Append(FastReplayJson.Write(row)).Append('\n');
        current.Records++;Interlocked.Increment(ref Records);
        if(current.Buffer.Length>=262144)FlushBlock();
    }
    private void Open(object[] r,long sequence,string output){
        Close(false);
        serial++;
        if(RequestedSession>0 && RequestedSession!=serial)return;
        if(Int(r[1])!=1 && Int(r[1])!=2)throw new FormatException("Unsupported recorder version");
        string world=Text(r[2]),mission=Text(r[3]);
        var date=r[5] as object[];
        string stamp=date==null?"unknown-date":String.Join("-",Array.ConvertAll(date,Key));
        string file=Path.Combine(output,Safe(stamp)+"_"+Safe(world)+"_"+Safe(mission)+"_"+serial+".aar.gz");
        if(System.IO.File.Exists(file) || System.IO.File.Exists(file+".partial"))throw new IOException("Output already exists: "+file);
        var s=new Session{File=file,Partial=file+".partial",Last=sequence,LastLow=sequence,LastHigh=sequence,BadStart=malformed};
        var stream=new FileStream(s.Partial,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536);
        current=s;
        s.Compression=Task.Run(()=>{
            using(stream)
            using(var gzip=new GZipStream(stream,CompressionLevel.Optimal))
            using(var writer=new StreamWriter(gzip,new UTF8Encoding(false),65536)){
                foreach(string block in s.Blocks.GetConsumingEnumerable(cancel.Token))writer.Write(block);
            }
        });
        Write(new object[]{"aar",2,new Dictionary<string,object>{
            {"world",world},{"mission",mission},{"worldSize",r[4]},{"utc",r[5]},
            {"interval",r[6]},{"projectileSampling",r[7]},{"units","decimetres-ASL"},
            {"camera","engine-optics-radians; approximate cone"}}});
        Messages.Enqueue("Recording: "+mission);
    }
    private void Close(bool complete){
        if(current==null)return;
        long ownerDropped=0;foreach(long n in current.OwnerLoss.Values)ownerDropped+=n;
        Write(new object[]{"quality",new Dictionary<string,object>{
            {"decoderDamage",current.DamageRows.ToJson()},{"partial",malformed>current.BadStart},
            {"complete",complete},{"sequenceGaps",current.Gaps},{"malformed",malformed-current.BadStart},
            {"sequenceConflicts",current.Conflicts},{"sequencePrecisionPackets",current.PrecisionPackets},{"serverDropped",current.Dropped},{"ownerDropped",ownerDropped},
            {"records",current.Records},{"terrainComplete",current.TerrainDone && current.HeightCount>0 && current.Heights.Count==current.HeightCount}}});
        Stage="Finalizing compressed replay";
        FlushBlock();current.Blocks.CompleteAdding();current.Compression.GetAwaiter().GetResult();
        System.IO.File.Move(current.Partial,current.File);
        Messages.Enqueue("Saved: "+current.File+" ("+current.Records.ToString("N0")+" records)");
        current.Blocks.Dispose();current=null;outputs++;Stage="Converting";
    }
    private void Packet(string line,string output){
        int marker=line.IndexOf("BAR1|",StringComparison.Ordinal);if(marker<0)return;
        // A session marker is always literal text in both SQF RPT quoting formats.
        // Ignore other packets until the selected session starts. No delta dictionary
        // or sequence state crosses a session boundary.
        if(RequestedSession>0 && current==null && line.IndexOf("session",marker,StringComparison.Ordinal)<0)return;
        object[] envelope,payload;long seq; double step=1;
        try{
            string raw=line.Substring(marker+5).Trim();int end=raw.LastIndexOf(']');
            if(end<0)throw new FormatException();raw=raw.Substring(0,end+1);
            // The RPT wrapper doubles the quotes around the first packet tag.
            // Detect that unambiguous prefix instead of throwing once per packet.
            int tag=raw.IndexOf("[\"\"",StringComparison.Ordinal);
            bool wrapped=tag>=0 && tag==raw.IndexOf('[',1) && tag+3<raw.Length && Char.IsLetter(raw[tag+3]);
            if(wrapped) raw=raw.Replace("\"\"","\"");
            try{envelope=FastReplayJson.Read(raw) as object[];}
            catch{if(wrapped)throw;envelope=FastReplayJson.Read(raw.Replace("\"\"","\"")) as object[];}
            if(envelope==null || envelope.Length!=2 || !(envelope[1] is object[]) || !Finite(envelope[0]) || Num(envelope[0])!=Math.Floor(Num(envelope[0])))throw new FormatException();
            var token=Regex.Match(raw,@"^\[\s*([^,]+),").Groups[1].Value;
            var scientific=Regex.Match(token,@"^[0-9]+(?:\.([0-9]+))?[eE]\+?([0-9]+)$");
            if(scientific.Success)step=Math.Max(1,Math.Pow(10,Int32.Parse(scientific.Groups[2].Value)-Math.Max(5,scientific.Groups[1].Value.Length)));
            seq=Int(envelope[0]);payload=(object[])envelope[1];if(payload.Length==0)throw new FormatException();
        }catch{malformed++;return;}
        if(Key(payload[0])!="session"){
            if(current==null)return;
            // Rounded old counters cannot prove duplicate identity; preserve their payloads.
            string key=FastReplayJson.Write(envelope);if(step==1 && !current.Recent.Add(key))return;
            current.RecentOrder.Enqueue(key);if(current.RecentOrder.Count>256)current.Recent.Remove(current.RecentOrder.Dequeue());
            if(step>1)current.PrecisionPackets++;
            double low=seq-(step>1?step/2:0), high=seq+(step>1?step/2:0);
            if(high<=current.LastLow)current.Conflicts++;
            if(low>current.LastHigh+1)current.Gaps+=(long)(low-current.LastHigh-1);
            current.LastLow=Math.Max(current.LastLow,low);current.LastHigh=Math.Max(current.LastHigh,high);
            current.Last=Math.Max(current.Last,seq);
        }
        object[] rows;
        if(Key(payload[0])=="batch"){
            if(payload.Length!=2 || !(payload[1] is object[]) || ((object[])payload[1]).Length>64){malformed++;return;}
            rows=(object[])payload[1];
        }else rows=new object[]{payload};
        for(int rowIndex=0;rowIndex<rows.Length;rowIndex++){
            var value=rows[rowIndex];
            var r=value as object[];if(r==null || r.Length==0){malformed++;continue;}
            string tag=Key(r[0]);
            if(tag=="session"){Open(r,seq,output);continue;}
            if(current==null)continue;
            // Recovery applies to individual rows only. Session headers stay strict.
                try
                {
                    r=current.Wire.Decode(r,seq.ToString(CultureInfo.InvariantCulture)+":"+rowIndex.ToString(CultureInfo.InvariantCulture));
                    tag=Key(r[0]);
                    if(tag=="entity"){r[5]=Text(r[5]);r[6]=Text(r[6]);}
                    else if(tag=="buildingDef" || tag=="buildingState"){if(r.Length!=5){current.DamageRows.Note(r);malformed++;continue;}r[3]=Text(r[3]);}
                    else if(tag=="missionObject"){if(r.Length!=8){current.DamageRows.Note(r);malformed++;continue;}r[1]=Text(r[1]);r[2]=Text(r[2]);}
                    else if(tag=="p"){
                        bool valid=r.Length==10;for(int i=1;valid && i<r.Length;i++)valid=Finite(r[i]);
                        if(!valid){current.DamageRows.Note(r);malformed++;continue;}
                        string id=Key(r[2]);object[] previous;
                        current.Positions.TryGetValue(id,out previous);current.Positions[id]=(object[])r.Clone();
                        if(previous!=null && Num(r[1])>=Num(previous[1]) && Math.Floor(Num(r[1])/30000)==Math.Floor(Num(previous[1])/30000)){
                            Write(new object[]{"d",r[2],Num(r[1])-Num(previous[1]),Num(r[3])-Num(previous[3]),Num(r[4])-Num(previous[4]),Num(r[5])-Num(previous[5]),Num(r[6])-Num(previous[6]),r[7],r[8],r[9]});continue;
                        }
                    }else if(tag=="stats")current.Dropped=Math.Max(current.Dropped,Int(r[2]));
                    else if(tag=="ownerLoss"){
                        string id=Key(r[2]);long old;current.OwnerLoss.TryGetValue(id,out old);current.OwnerLoss[id]=Math.Max(old,Int(r[3]));
                    }else if(tag=="terrain"){
                        long resolution=Int(r[1]);current.HeightCount=resolution>=2 && resolution<=1025?(int)(resolution*resolution):0;
                        current.Heights.Clear();current.TerrainDone=false;
                    }else if(tag=="height" && r[2] is object[]){
                        var a=(object[])r[2];long offset=Int(r[1]);
                        for(int i=0;i<a.Length;i++){long index=offset+i;if(index>=0 && index<current.HeightCount && Finite(a[i]))current.Heights.Add((int)index);}
                    }else if(tag=="terrainEnd")current.TerrainDone=true;
                    else if(tag=="end"){current.Dropped=Math.Max(current.Dropped,Int(r[2]));Write(r);Close(true);continue;}
                    Write(r);
                }
                catch(Exception ex){
                    if(!RecoverDamagedRows || !(ex is FormatException || ex is InvalidCastException ||
                       ex is IndexOutOfRangeException || ex is OverflowException || ex is ArgumentException) ||
                       current==null || ex.Message.IndexOf("limit",StringComparison.OrdinalIgnoreCase)>=0 ||
                       ex.Message.IndexOf("conflict",StringComparison.OrdinalIgnoreCase)>=0)throw;
                    current.DamageRows.Note(r);malformed++;
                }
        }
    }
    private void Run(string input,string output){
        try{
            Directory.CreateDirectory(output);
            using(var file=new FileStream(input,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan))
            using(Stream inputStream=input.EndsWith(".rpt.gz",StringComparison.OrdinalIgnoreCase) ? (Stream)new GZipStream(file,CompressionMode.Decompress,true) : file)
            using(var reader=new StreamReader(inputStream,Encoding.UTF8,true,65536)){
                Interlocked.Exchange(ref TotalBytes,file.Length);Stage="Converting";string line;
                while((line=reader.ReadLine())!=null){
                    cancel.Token.ThrowIfCancellationRequested();Packet(line,output);Interlocked.Exchange(ref BytesRead,file.Position);
                    if(RequestedSession>0 && outputs>0)break;
                }
                Close(false);
            }
            if(outputs==0 && serial>0 && RequestedSession>0)throw new FormatException("Round "+RequestedSession+" is missing. This file contains "+serial+" recorded round(s).");
            if(outputs==0)throw new FormatException("No Drewski Replay recording was found in this RPT.");
            Stage="Complete";
        }finally{
            cancel.Cancel();
            if(current!=null){current.Blocks.CompleteAdding();try{current.Compression.GetAwaiter().GetResult();}catch{}current.Blocks.Dispose();current=null;}
            Clock.Stop();
        }
    }
}
// Transport-only reconstruction. No changes to AAR schema or actor playback.
public sealed class WireDecoder {
    private sealed class Base {public object[] Row; public string Token;}
    private readonly Dictionary<string,Base> motion=new Dictionary<string,Base>();
    private readonly Dictionary<int,Base> slots=new Dictionary<int,Base>();
    private static string S(object x){return Convert.ToString(x,CultureInfo.InvariantCulture);}
    private static long N(object x){return Convert.ToInt64(x,CultureInfo.InvariantCulture);}
    private static bool Integer(object x){
        if(!(x is int || x is long || x is double || x is decimal || x is float))return false;
        double n=Convert.ToDouble(x,CultureInfo.InvariantCulture);return !Double.IsNaN(n)&&!Double.IsInfinity(n)&&Math.Abs(n)<1e10&&n==Math.Floor(n);
    }
    private static void Need(bool ok,string token){if(!ok)throw new FormatException("Damaged compact recording at "+token+": missing/invalid base. Keep the original RPT.");}
    private static object[] RestoreShot(object[] row,string token){
        string error="Invalid compact shot identity at "+token+". Keep the original RPT.";
        if(row.Length!=12 || !(row[11] is string))throw new FormatException(error);
        for(int i=1;i<=10;i++)if(!Integer(row[i]))throw new FormatException(error);
        if(N(row[10])!=-1 && N(row[10])!=-2)throw new FormatException(error);
        string encoded=(string)row[11];
        if(encoded.Length>640 || !Regex.IsMatch(encoded,@"\A(?:[A-Za-z0-9+/]{4})*(?:[A-Za-z0-9+/]{2}==|[A-Za-z0-9+/]{3}=)?\z"))throw new FormatException(error);
        byte[] bytes=Convert.FromBase64String(encoded);
        int separators=0;
        foreach(byte b in bytes){
            if(b<32 || b>126)throw new FormatException(error);
            if(b==124)separators++;
        }
        if(separators!=4 || bytes.Length>480)throw new FormatException(error);
        var restored=new object[11+(bytes.Length+1)/2];
        Array.Copy(row,restored,11);
        restored[0]="s";
        for(int i=0;i<bytes.Length;i+=2)restored[11+i/2]=bytes[i]*128+(i+1<bytes.Length?bytes[i+1]:0);
        return restored;
    }
    public object[] Decode(object[] row,string token){
        var r=row;string tag=S(r[0]);
        if(tag=="sx")return RestoreShot(row,token);
        if(tag=="rd"){
            Need(r.Length>=6,token);Base old;
            Need(motion.TryGetValue(S(r[2]),out old)&&old.Token==S(r[3])&&Integer(r[1]),token);
            for(int i=4;i<r.Length;i++)Need(Integer(r[i]),token);
            Need(N(r[4])>=0&&N(r[4])<16384&&N(r[5])>=0&&N(r[5])<16384,token);
            var restored=(object[])old.Row.Clone();restored[1]=r[1];int j=6;
            for(int bit=0;bit<28;bit++)if((N(r[4+bit/14])&(1L<<(bit%14)))!=0){
                Need(bit+3<restored.Length&&j<r.Length,token);
                restored[bit+3]=N(restored[bit+3])+N(r[j++]);Need(Integer(restored[bit+3]),token);
            }
            Need(j==r.Length,token);r=restored;
        }else if(tag=="rc"||tag=="rt"||tag=="ra"||tag=="rr"){
            Need(r.Length==10,token);for(int i=1;i<9;i++)Need(Integer(r[i]),token);
            Need(N(r[8])>=0&&N(r[8])<4096&&(tag=="ra"||r[9] is string),token);int slot=(int)N(r[8]);object[] bytes;
            if(tag=="ra"){
                bytes=r[9] as object[];Need(bytes!=null&&bytes.Length<=128,token);
                foreach(object c in bytes)Need(Integer(c)&&N(c)>=0&&N(c)<=255,token);
                slots[slot]=new Base{Row=(object[])bytes.Clone(),Token=token};
            }else if(tag=="rt"){
                string text=S(r[9]);Need(text.Length<=256,token);
                foreach(char c in text)Need(c>=32&&c<=126,token);
                bytes=Array.ConvertAll(text.ToCharArray(),x=>(object)(int)x);slots[slot]=new Base{Row=bytes,Token=token};
            }else if(tag=="rc"){
                string encoded=S(r[9]);Need(encoded.Length<=344&&Regex.IsMatch(encoded,@"\A(?:[A-Za-z0-9+/]{4})*(?:[A-Za-z0-9+/]{2}==|[A-Za-z0-9+/]{3}=)?\z"),token);
                byte[] data=Convert.FromBase64String(encoded);Need(data.Length<=256,token);
                bytes=Array.ConvertAll(data,x=>(object)(int)x);slots[slot]=new Base{Row=bytes,Token=token};
            }else{Base entry;Need(slots.TryGetValue(slot,out entry)&&entry.Token==S(r[9]),token);bytes=entry.Row;}
            var restored=new object[9];Array.Copy(r,restored,8);restored[0]="rs";restored[8]=(object[])bytes.Clone();r=restored;
        }
        if(S(r[0])=="rm"){
            Need(Array.IndexOf(new int[]{18,21,26,29,31},r.Length)>=0,token);
            for(int i=1;i<r.Length;i++)Need(Integer(r[i]),token);
            motion[S(r[2])]=new Base{Row=(object[])r.Clone(),Token=token};
        }
        if(S(r[0])=="gone")motion.Remove(S(r[2]));return r;
    }
}
}
