using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;

namespace Bellum.Cli {
    // Mirrors the PowerShell decode step: start, wait with the same progress
    // cadence, then report the malformed count the decoder recorded.
    internal static class Decoder {
        const long Megabyte=1048576;

        public static void Run(string input,string output,int session,bool recover) {
            string source=Path.GetFullPath(input);
            if (!File.Exists(source)) throw new CliException(Program.NotFound,"Choose a recording file. Not found: "+source);
            string destination=Path.GetFullPath(output);
            var converter=new ReplayConverter();
            converter.RecoverDamagedRows=recover;
            converter.RequestedSession=session;
            converter.Start(source,destination);
            try { Wait(converter); } finally { converter.Cancel(); }
            string message;
            while (converter.Messages.TryDequeue(out message)) Console.Out.WriteLine(message);
            long malformed=0;
            string[] files=Directory.GetFiles(destination,"*.aar.gz");
            Array.Sort(files,StringComparer.Ordinal);
            foreach (string file in files) malformed+=Malformed(file);
            if (malformed>0)
                throw new CliException(Program.Failure,"The decoder reported "+malformed.ToString(CultureInfo.InvariantCulture)+" malformed row(s). Keep the original recording.");
        }

        static void Wait(ReplayConverter converter) {
            int next=0;
            while (!converter.Work.IsCompleted) {
                if (converter.Clock.Elapsed.TotalSeconds>=next) {
                    Console.Out.WriteLine(String.Format(CultureInfo.InvariantCulture,
                        "Reading server log - {0} - {1:N0} / {2:N0} MiB",
                        converter.Stage,converter.BytesRead/(double)Megabyte,converter.TotalBytes/(double)Megabyte));
                    next+=5;
                }
                Thread.Sleep(150);
            }
            converter.Finish();
        }

        // The quality record is the decoder's own report; read it back with the
        // same reader that wrote it instead of adding a second counter.
        static long Malformed(string file) {
            using (var stream=new GZipStream(File.OpenRead(file),CompressionMode.Decompress))
            using (var reader=new StreamReader(stream,Encoding.UTF8,true,65536)) {
                string line;
                while ((line=reader.ReadLine())!=null) {
                    if (line.Length==0 || line[0]!='[' || line.IndexOf("\"quality\"",StringComparison.Ordinal)<0) continue;
                    var row=FastReplayJson.Read(line) as object[];
                    if (row==null || row.Length<2 || !(row[0] is string) || (string)row[0]!="quality") continue;
                    var report=row[1] as Dictionary<string,object>;
                    if (report==null) continue;
                    object count;
                    if (report.TryGetValue("malformed",out count) && count!=null)
                        return Convert.ToInt64(count,CultureInfo.InvariantCulture);
                }
            }
            return 0;
        }
    }
}
