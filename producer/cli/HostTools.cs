using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Bellum.Cli {
    // Host services shared by the verbs: the tool folder, the producer tree, the
    // node runtime and child processes that inherit the console.
    internal static class HostTools {
        public static string ToolDirectory() {
            return AppContext.BaseDirectory;
        }

        // Walk up from the tool until the producer file is found, so the same
        // binary works from the build tree and from the release ZIP.
        public static string Producer(string relative) {
            string directory=ToolDirectory();
            for (int depth=0;depth<6 && !String.IsNullOrEmpty(directory);depth++) {
                string candidate=Path.Combine(directory,relative);
                if (File.Exists(candidate)) return candidate;
                directory=Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar));
            }
            throw new CliException(CliException.NotFound,"Cannot find "+relative+" beside the tool. Run drewski-replay from a release or keep the producer folder next to the binary.");
        }

        public static string ProducerDirectory() {
            return Path.GetDirectoryName(Producer("export.cjs"));
        }

        public static string Scripts(string name) {
            string producer=ProducerDirectory();
            string scripts=Path.Combine(Path.GetDirectoryName(producer),"scripts");
            string candidate=Path.Combine(scripts,name);
            if (!File.Exists(candidate)) throw new CliException(CliException.NotFound,"Cannot find "+name+" beside the tool. Run drewski-replay from a release or keep the scripts folder next to the producer folder.");
            return candidate;
        }

        public static string Node(string explicitPath) {
            string node=String.IsNullOrEmpty(explicitPath) ? LocateNode() : Path.GetFullPath(explicitPath);
            if (node==null || !File.Exists(node))
                throw new CliException(CliException.NotFound,"Install Node.js 22 or later on the converting PC, or use the Windows release with Node included.");
            int exitCode;
            string version=Capture(node,new string[]{"--version"},out exitCode);
            Match match=Regex.Match((version==null?"":version).Trim(),"^v(\\d+)\\.");
            int major;
            if (exitCode!=0 || !match.Success || !Int32.TryParse(match.Groups[1].Value,out major) || major<22)
                throw new CliException(CliException.NotFound,"Conversion requires Node.js 22 or later.");
            return node;
        }

        static string LocateNode() {
            // The Windows release ships node.exe under runtime; a Linux bundle
            // ships node there under its own name.
            string name=OperatingSystem.IsWindows() ? "node.exe" : "node";
            string bundled=Path.GetFullPath(Path.Combine(ToolDirectory(),"..","runtime",name));
            if (File.Exists(bundled)) return bundled;
            string path=Environment.GetEnvironmentVariable("PATH");
            if (path==null) return null;
            foreach (string directory in path.Split(Path.PathSeparator)) {
                if (directory.Length==0) continue;
                string candidate=Path.Combine(directory,name);
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        public static int Run(string file,string[] arguments) {
            var start=new ProcessStartInfo(file);
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            start.UseShellExecute=false;
            using (Process process=Process.Start(start)) {
                process.WaitForExit();
                return process.ExitCode;
            }
        }

        public static string Capture(string file,string[] arguments,out int exitCode) {
            var start=new ProcessStartInfo(file);
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            start.UseShellExecute=false;
            start.RedirectStandardOutput=true;
            start.RedirectStandardError=true;
            using (Process process=Process.Start(start)) {
                string output=process.StandardOutput.ReadToEnd();
                process.StandardError.ReadToEnd();
                process.WaitForExit();
                exitCode=process.ExitCode;
                return output;
            }
        }
    }
}
