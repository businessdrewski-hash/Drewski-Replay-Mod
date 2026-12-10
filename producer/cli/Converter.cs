using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Bellum.Cli {
    // The conversion driver. Decode, export the mission timeline with the shared
    // MissionExporter, then hand the result to producer/export.cjs, which owns
    // the animation bake and the PBO writer.
    internal static class Converter {
        public static void Run(string input,string output,string game,string node,int session,bool recover,string bank) {
            string source=Path.GetFullPath(input);
            if (!File.Exists(source)) throw new CliException(CliException.NotFound,"Choose a recording file. Not found: "+source);
            string destination=Path.GetFullPath(output);
            if (source.EndsWith(".pbo",StringComparison.OrdinalIgnoreCase)) {
                if (session>1) throw new CliException(CliException.Usage,"A converted mission PBO contains one round.");
                ConvertPbo(source,destination,node,bank);
                return;
            }
            if (!Supported(source)) throw new CliException(CliException.NotFound,"Choose a .rpt, .rpt.gz, .aar.gz, .brl or prepared .pbo file.");
            string executable=HostTools.Node(node);
            string master=GameLocator.Find(game,HostTools.ToolDirectory());
            string tempRoot=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
            string jobName="DrewskiReplay-"+Guid.NewGuid().ToString("N");
            string jobPath=Path.Combine(tempRoot,jobName);
            string job=Directory.CreateDirectory(jobPath).FullName;
            try {
                string recording=source;
                if (source.EndsWith(".brl",StringComparison.OrdinalIgnoreCase)) recording=Unpack(source,job);
                List<Round> rounds=Discover(recording,Path.Combine(job,"decoded"),session,recover);
                if (rounds.Count==0) throw new CliException(CliException.Failure,"No recorder sessions were found. Use the RPT from the machine that hosted the recorded mission.");
                if (session>0) {
                    var found=new List<string>();
                    foreach (Round round in rounds) found.Add(round.Number.ToString(CultureInfo.InvariantCulture));
                    var selected=new List<Round>();
                    foreach (Round round in rounds) if (round.Number==session) selected.Add(round);
                    if (selected.Count==0) throw new CliException(CliException.Failure,"Round "+session.ToString(CultureInfo.InvariantCulture)+" is missing from this file. Available rounds: "+String.Join(", ",found.ToArray()));
                    rounds=selected;
                }
                Directory.CreateDirectory(destination);
                string export=HostTools.Producer("export.cjs");
                foreach (Round round in rounds) {
                    Console.Out.WriteLine("Exporting round "+round.Number.ToString(CultureInfo.InvariantCulture));
                    string stage=Path.Combine(job,"session-"+round.Number.ToString(CultureInfo.InvariantCulture));
                    var exporter=new MissionExporter();
                    exporter.RecoverDamagedRows=recover;
                    exporter.Start(round.File,stage,String.Empty);
                    Wait(exporter);
                    string code=String.Format(CultureInfo.InvariantCulture,"{0}",round.Number);
                    int exitCode=HostTools.Run(executable,new string[]{export,exporter.Result,round.File,destination,stage,code,master});
                    if (exitCode!=0) throw new CliException(CliException.Failure,"Round "+code+" failed verification or packaging. See the message above.");
                    RemoveStage(stage,job);
                }
            } finally {
                RemoveJob(job,tempRoot,jobName);
            }
        }

        static bool Supported(string source) {
            string[] extensions=new string[]{".rpt",".rpt.gz",".aar.gz",".brl"};
            foreach (string extension in extensions)
                if (source.EndsWith(extension,StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // A single compressed round carries its number in the file name; a log or
        // an archive is decoded first, exactly as the PowerShell driver did.
        static List<Round> Discover(string recording,string decoded,int session,bool recover) {
            if (recording.EndsWith(".aar.gz",StringComparison.OrdinalIgnoreCase))
                return new List<Round>{ new Round(Decoder.Number(Path.GetFileName(recording)),recording) };
            return Decoder.Decode(recording,decoded,session,recover);
        }

        static string Unpack(string source,string job) {
            string unpack=Path.Combine(HostTools.ProducerDirectory(),"rpt","BellumArchive.exe");
            if (!File.Exists(unpack))
                throw new CliException(CliException.NotFound,"For legacy .brl files, copy BellumArchive.exe from the original recorder distribution into producer\\rpt or convert the server RPT directly.");
            string recording=Path.Combine(job,"recording.rpt");
            if (HostTools.Run(unpack,new string[]{"unpack",source,recording})!=0)
                throw new CliException(CliException.Failure,"The legacy archive failed its integrity check.");
            return recording;
        }

        static void ConvertPbo(string source,string destination,string node,string bank) {
            string executable=HostTools.Node(node);
            var arguments=new List<string>();
            arguments.Add(HostTools.Producer("portable/pack.cjs"));
            arguments.Add(source);
            arguments.Add("--out");
            arguments.Add(destination);
            if (!String.IsNullOrEmpty(bank)) {
                arguments.Add("--bank-dir");
                arguments.Add(Path.GetFullPath(bank));
            }
            if (HostTools.Run(executable,arguments.ToArray())!=0)
                throw new CliException(CliException.Failure,"Could not convert this PBO. Use a 3.6.5 producer PBO with its original bank. Already-portable replay PBOs can be installed directly.");
        }

        static void Wait(MissionExporter exporter) {
            int next=0;
            while (!exporter.Work.IsCompleted) {
                if (exporter.Clock.Elapsed.TotalSeconds>=next) {
                    Console.Out.WriteLine(String.Format(CultureInfo.InvariantCulture,"Building timeline - {0} - {1}%",exporter.Stage,exporter.Percent));
                    next+=5;
                }
                Thread.Sleep(150);
            }
            exporter.Finish();
        }

        static void RemoveStage(string stage,string job) {
            string owned=Path.GetFullPath(stage);
            if (String.Equals(Path.GetDirectoryName(owned),job,StringComparison.Ordinal) &&
                System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(owned),"^session-\\d+$"))
                Directory.Delete(owned,true);
        }

        static void RemoveJob(string job,string tempRoot,string jobName) {
            string owned=Path.GetFullPath(job);
            if (!Directory.Exists(owned)) return;
            if (String.Equals(Path.GetDirectoryName(owned),tempRoot,StringComparison.Ordinal) &&
                String.Equals(Path.GetFileName(owned),jobName,StringComparison.Ordinal) &&
                System.Text.RegularExpressions.Regex.IsMatch(jobName,"^DrewskiReplay-[a-f0-9]{32}$"))
                Directory.Delete(owned,true);
        }
    }
}
