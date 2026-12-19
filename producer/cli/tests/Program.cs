using System;
using System.Collections.Generic;
using System.IO;

namespace Bellum.Cli.Tests {
    // Game locator cases. Run by `dotnet test producer/cli/tests`, which builds
    // this program and executes it through the folder's Directory.Build.targets.
    internal static class Program {
        static int cases;
        static int failures;

        static int Main() {
            string area=Path.Combine(Path.GetTempPath(),"DrewskiLocatorTests-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(area);
            try {
                Case("vdf reads every library path",delegate { VdfPaths(area); });
                Case("vdf unescapes a Windows path",delegate { VdfEscaped(area); });
                Case("vdf without path keys yields nothing",delegate { VdfWithoutPaths(area); });
                Case("probe accepts Addons with anims_f_data.pbo",delegate { ProbeExact(area); });
                Case("probe accepts a lowercase addons folder",delegate { ProbeLowercase(area); });
                Case("probe rejects a folder without anims_f_data.pbo",delegate { ProbeMissingFile(area); });
                Case("probe rejects a missing folder",delegate { ProbeMissingDirectory(area); });
                Case("candidates keep the documented order",delegate { CandidatesOrder(area); });
                Case("explicit game route wins",delegate { FindExplicit(area); });
                Case("ARMA3_PATH route resolves",delegate { FindEnvironment(area); });
                Case("a server install beside the tool resolves",delegate { FindBesideTool(area); });
                Case("a Steam library resolves through libraryfolders.vdf",delegate { FindSteamLibrary(area); });
                Case("no install reports the probe and the routes",delegate { FindNothing(area); });
            } finally {
                string full=Path.GetFullPath(area);
                string parent=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
                if (String.Equals(Path.GetDirectoryName(full),parent,StringComparison.Ordinal) &&
                    System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(full),"^DrewskiLocatorTests-[a-f0-9]{32}$"))
                    Directory.Delete(full,true);
            }
            Console.WriteLine("cases "+cases.ToString());
            if (failures>0) { Console.WriteLine("FAILED: "+failures.ToString()+" of "+cases.ToString()+" cases"); return 1; }
            Console.WriteLine("PASS: "+cases.ToString()+" locator cases.");
            return 0;
        }

        static void Case(string name,Action body) {
            cases++;
            try { body(); }
            catch (Exception error) { failures++; Console.WriteLine("FAIL "+name+": "+error.Message); }
        }

        static void Check(bool condition,string message) {
            if (!condition) throw new InvalidOperationException(message);
        }

        static void VdfPaths(string area) {
            List<string> libraries=GameLocator.Libraries("\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"/ext/SteamLibrary\"\n\t}\n\t\"1\"\n\t{\n\t\t\"path\"\t\t\"/data/Steam\"\n\t}\n}");
            Check(libraries.Count==2,"expected two libraries, got "+libraries.Count.ToString());
            Check(libraries[0]=="/ext/SteamLibrary","first path "+libraries[0]);
            Check(libraries[1]=="/data/Steam","second path "+libraries[1]);
        }

        static void VdfEscaped(string area) {
            List<string> libraries=GameLocator.Libraries("\"path\"\t\t\"D:\\\\Games\\\\Steam\"");
            Check(libraries.Count==1,"expected one library, got "+libraries.Count.ToString());
            Check(libraries[0]=="D:\\Games\\Steam","unescaped path "+libraries[0]);
        }

        static void VdfWithoutPaths(string area) {
            Check(GameLocator.Libraries("\"libraryfolders\" { \"contentstatsid\" \"42\" }").Count==0,"unexpected library");
            Check(GameLocator.Libraries(null).Count==0,"null manifest");
            Check(GameLocator.Libraries(String.Empty).Count==0,"empty manifest");
        }

        static void ProbeExact(string area) {
            string game=MakeGame(area,"Exact","Addons",true);
            Check(GameLocator.Validate(game)==Path.GetFullPath(game),"exact probe rejected");
        }

        static void ProbeLowercase(string area) {
            string game=MakeGame(area,"Lower","addons",true);
            Check(GameLocator.Validate(game)==Path.GetFullPath(game),"lowercase addons rejected");
        }

        static void ProbeMissingFile(string area) {
            string game=MakeGame(area,"Missing","Addons",false);
            Check(GameLocator.Validate(game)==null,"accepted a folder without the probe");
        }

        static void ProbeMissingDirectory(string area) {
            Check(GameLocator.Validate(Path.Combine(area,"absent"))==null,"accepted a missing folder");
            Check(GameLocator.Validate(String.Empty)==null,"accepted an empty path");
        }

        static void CandidatesOrder(string area) {
            string previous=Environment.GetEnvironmentVariable("ARMA3_PATH");
            try {
                Environment.SetEnvironmentVariable("ARMA3_PATH",Path.Combine(area,"from-env"));
                string tool=Path.Combine(area,"cli","bin");
                List<string> candidates=GameLocator.Candidates(Path.Combine(area,"explicit"),tool,new string[0]);
                Check(candidates[0]==Path.Combine(area,"explicit"),"explicit is not first: "+candidates[0]);
                Check(candidates.Contains(Path.Combine(area,"from-env")),"ARMA3_PATH missing");
                Check(candidates.Contains(tool),"tool folder missing");
                Check(candidates.Contains(Path.Combine(area,"cli")),"parent of the tool folder missing");
                Check(candidates.IndexOf(Path.Combine(area,"explicit"))<candidates.IndexOf(Path.Combine(area,"from-env")),"explicit must precede the environment");
            } finally {
                Environment.SetEnvironmentVariable("ARMA3_PATH",previous);
            }
        }

        static void FindExplicit(string area) {
            string game=MakeGame(area,"Explicit","Addons",true);
            MakeGame(area,"Ignored","Addons",true);
            Check(GameLocator.Find(game,Path.Combine(area,"bin"),new string[0])==Path.GetFullPath(game),"explicit route lost");
        }

        static void FindEnvironment(string area) {
            string game=MakeGame(area,"FromEnv","Addons",true);
            string previous=Environment.GetEnvironmentVariable("ARMA3_PATH");
            try {
                Environment.SetEnvironmentVariable("ARMA3_PATH",game);
                Check(GameLocator.Find(null,Path.Combine(area,"bin"),new string[0])==Path.GetFullPath(game),"environment route lost");
            } finally {
                Environment.SetEnvironmentVariable("ARMA3_PATH",previous);
            }
        }

        static void FindBesideTool(string area) {
            string server=MakeGame(area,"server","addons",true);
            WithoutEnvironment(delegate {
                Check(GameLocator.Find(null,server,new string[0])==Path.GetFullPath(server),"beside-tool route lost");
            });
        }

        static void FindSteamLibrary(string area) {
            string library=Path.Combine(area,"library");
            string game=MakeGame(Path.Combine(library,"steamapps","common"),"Arma 3","Addons",true);
            string root=Path.Combine(area,"steam-root");
            Directory.CreateDirectory(Path.Combine(root,"steamapps"));
            File.WriteAllText(Path.Combine(root,"steamapps","libraryfolders.vdf"),
                "\"libraryfolders\"\n{\n\t\"1\"\n\t{\n\t\t\"path\"\t\t\""+library.Replace("\\","\\\\")+"\"\n\t}\n}");
            WithoutEnvironment(delegate {
                Check(GameLocator.Find(null,Path.Combine(area,"bin"),new string[]{root})==Path.GetFullPath(game),"steam route lost");
            });
        }

        static void FindNothing(string area) {
            WithoutEnvironment(delegate {
                try {
                    GameLocator.Find(null,Path.Combine(area,"bin"),new string[0]);
                    throw new InvalidOperationException("found a game that is not installed");
                } catch (CliException error) {
                    Check(error.Code==CliException.NotFound,"wrong exit code "+error.Code.ToString());
                    Check(error.Message.IndexOf("Addons/anims_f_data.pbo",StringComparison.Ordinal)>=0,"probe not named: "+error.Message);
                }
            });
        }

        // A host that sets ARMA3_PATH must not change the result of a route test.
        static void WithoutEnvironment(Action body) {
            string previous=Environment.GetEnvironmentVariable("ARMA3_PATH");
            try {
                Environment.SetEnvironmentVariable("ARMA3_PATH",null);
                body();
            } finally {
                Environment.SetEnvironmentVariable("ARMA3_PATH",previous);
            }
        }

        static string MakeGame(string parent,string name,string addons,bool probe) {
            string game=Path.Combine(parent,name);
            string folder=Path.Combine(game,addons);
            Directory.CreateDirectory(folder);
            if (probe) File.WriteAllBytes(Path.Combine(folder,"anims_f_data.pbo"),new byte[]{1});
            return game;
        }
    }
}
