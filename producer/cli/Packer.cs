using System;
using System.IO;

namespace Bellum.Cli {
    // Thin spawn of the mission packer. The packer owns the PBO format, the
    // overwrite contract and every message, so nothing is duplicated in C#.
    internal static class Packer {
        public static int Run(string mode,string input,string destination,string node) {
            string source=Path.GetFullPath(input);
            string target=Path.GetFullPath(destination);
            if (mode=="prepare" ? !Directory.Exists(source) : !File.Exists(source))
                throw new CliException(CliException.NotFound,"Not found: "+source);
            string executable=HostTools.Node(node);
            string script=HostTools.Scripts("mission-files.cjs");
            int exitCode=HostTools.Run(executable,new string[]{script,mode,source,target});
            return exitCode==0 ? CliException.Success : CliException.Failure;
        }
    }
}
