using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace Bellum.Cli {
    // Finds an Arma 3 install without the Windows registry on Linux. Every route
    // is validated the same way: an Addons folder holding anims_f_data.pbo,
    // matched case-insensitively because a server install may use lower case.
    internal static class GameLocator {
        internal const string Probe=@"Addons/anims_f_data.pbo";

        public static string Find(string explicitPath,string executableDirectory) {
            return Find(explicitPath,executableDirectory,SteamRoots());
        }

        public static string Find(string explicitPath,string executableDirectory,string[] steamRoots) {
            if (explicitPath!=null && explicitPath.Length>0) {
                string chosen=Validate(explicitPath);
                if (chosen==null) throw new CliException(CliException.NotFound,"Choose your installed Arma 3 game folder. It should contain "+Probe+", which the producer reads to build replay animations. Not found: "+Path.GetFullPath(explicitPath));
                return chosen;
            }
            List<string> candidates=Candidates(explicitPath,executableDirectory,steamRoots);
            foreach (string candidate in candidates) {
                string chosen=Validate(candidate);
                if (chosen!=null) return chosen;
            }
            throw new CliException(CliException.NotFound,"Choose your installed Arma 3 game folder. It should contain "+Probe+", which the producer reads to build replay animations. Set --game or ARMA3_PATH, or install Arma 3 under a Steam library. Tried: "+String.Join(", ",candidates.ToArray())+".");
        }

        // Ordered routes: the tool's own folder, ARMA3_PATH, a server install
        // beside the tool, then each Steam library.
        public static List<string> Candidates(string explicitPath,string executableDirectory,string[] steamRoots) {
            var candidates=new List<string>();
            Add(candidates,explicitPath);
            Add(candidates,Environment.GetEnvironmentVariable("ARMA3_PATH"));
            Add(candidates,executableDirectory);
            if (!String.IsNullOrEmpty(executableDirectory)) Add(candidates,Path.GetDirectoryName(Path.GetFullPath(executableDirectory)));
            if (!String.IsNullOrEmpty(executableDirectory)) Add(candidates,Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(executableDirectory))));
            if (steamRoots!=null) {
                foreach (string root in steamRoots) {
                    if (String.IsNullOrEmpty(root)) continue;
                    Add(candidates,Path.Combine(root,"steamapps","common","Arma 3"));
                    string manifest=Path.Combine(root,"steamapps","libraryfolders.vdf");
                    if (!File.Exists(manifest)) continue;
                    foreach (string library in Libraries(File.ReadAllText(manifest)))
                        Add(candidates,Path.Combine(library,"steamapps","common","Arma 3"));
                }
            }
            if (OperatingSystem.IsWindows()) {
                Add(candidates,RegistryGame(@"SOFTWARE\WOW6432Node\bohemia interactive\arma 3"));
                Add(candidates,RegistryGame(@"SOFTWARE\bohemia interactive\arma 3"));
            }
            return candidates;
        }

        // Steam keeps the same "path" key for the root and for each library.
        public static List<string> Libraries(string manifest) {
            var libraries=new List<string>();
            if (String.IsNullOrEmpty(manifest)) return libraries;
            foreach (Match match in Regex.Matches(manifest,"\"path\"\\s+\"([^\"]+)\"")) {
                string path=match.Groups[1].Value.Replace("\\\\","\\").Replace("//","/");
                if (path.Length>0 && !libraries.Contains(path)) libraries.Add(path);
            }
            return libraries;
        }

        // Case-insensitive probe: a server install may ship addons/ in lower case.
        public static string Validate(string directory) {
            if (String.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return null;
            string addons=null;
            foreach (string child in Directory.GetDirectories(directory)) {
                if (String.Equals(Path.GetFileName(child),"Addons",StringComparison.OrdinalIgnoreCase)) { addons=child; break; }
            }
            if (addons==null) return null;
            foreach (string file in Directory.GetFiles(addons)) {
                if (String.Equals(Path.GetFileName(file),"anims_f_data.pbo",StringComparison.OrdinalIgnoreCase))
                    return Path.GetFullPath(directory);
            }
            return null;
        }

        public static string[] SteamRoots() {
            string home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (String.IsNullOrEmpty(home)) home=Environment.GetEnvironmentVariable("HOME");
            var roots=new List<string>();
            Add(roots,Path.Combine(home,".steam","steam"));
            Add(roots,Path.Combine(home,".local","share","Steam"));
            string programFiles=Environment.GetEnvironmentVariable("ProgramFiles(x86)");
            if (!String.IsNullOrEmpty(programFiles)) Add(roots,Path.Combine(programFiles,"Steam"));
            return roots.ToArray();
        }

        static string RegistryGame(string key) {
#pragma warning disable CA1416 // The caller checks OperatingSystem.IsWindows().
            object value=Microsoft.Win32.Registry.GetValue("HKEY_LOCAL_MACHINE\\"+key,"main",null);
#pragma warning restore CA1416
            return value as string;
        }

        static void Add(List<string> candidates,string candidate) {
            if (String.IsNullOrEmpty(candidate)) return;
            if (!candidates.Contains(candidate)) candidates.Add(candidate);
        }
    }
}
