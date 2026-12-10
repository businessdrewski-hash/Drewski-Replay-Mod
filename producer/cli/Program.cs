using System;
using System.Globalization;
using System.Reflection;

namespace Bellum.Cli {
    internal sealed class CliException : Exception {
        public readonly int Code;
        public CliException(int code,string message) : base(message) { Code=code; }
    }
    internal static class Program {
        internal const int Success=0, Usage=2, NotFound=3, Failure=4;
        const string UsageText =
@"Usage: drewski-replay <verb> [options]

  decode         --input <recording> --output <directory> [--session <n>] [--recover]
  convert        --input <recording> --out <directory> [--game <path>] [--node <path>]
                 [--session <n>] [--recover] [--bank <directory>]
  prepare        <mission directory> <destination> [--node <path>]
  install-replay <replay PBO> <destination> [--node <path>]
  --version      Print the tool version.";

        static int Main(string[] args) {
            try { return Run(args); }
            catch (CliException error) {
                Console.Error.WriteLine(error.Message);
                if (error.Code==Usage) Console.Error.WriteLine(UsageText);
                return error.Code;
            } catch (Exception error) {
                Console.Error.WriteLine(error.Message);
                return Failure;
            }
        }

        static int Run(string[] args) {
            if (args.Length==0) throw new CliException(Usage,"Choose a verb.");
            string verb = args[0];
            if (verb=="--version" || verb=="-v") { Console.Out.WriteLine("drewski-replay "+ToolVersion()); return Success; }
            if (verb=="decode") return DecodeCommand(args);
            if (verb=="convert") return ConvertCommand(args);
            if (verb=="prepare") return PackCommand(args,"prepare");
            if (verb=="install-replay") return PackCommand(args,"install");
            throw new CliException(Usage,"Unknown verb: "+verb);
        }

        static int DecodeCommand(string[] args) {
            string input=null, output=null;
            int session=0;
            bool recover=false;
            for (int i=1;i<args.Length;i++) {
                string name=Name(args[i]);
                if (name=="--input") input=Value(args,ref i,name);
                else if (name=="--output") output=Value(args,ref i,name);
                else if (name=="--session") session=Session(args,ref i,name);
                else if (name=="--recover") recover=true;
                else throw new CliException(Usage,"Unknown option for decode: "+name);
            }
            if (input==null || output==null) throw new CliException(Usage,"decode needs --input and --output.");
            Decoder.Run(input,output,session,recover);
            return Success;
        }

        static int ConvertCommand(string[] args) {
            string input=null,output=null,game=null,node=null,bank=null;
            int session=0;
            bool recover=false;
            for (int i=1;i<args.Length;i++) {
                string name=Name(args[i]);
                if (name=="--input") input=Value(args,ref i,name);
                else if (name=="--out" || name=="--output") output=Value(args,ref i,name);
                else if (name=="--game") game=Value(args,ref i,name);
                else if (name=="--node") node=Value(args,ref i,name);
                else if (name=="--bank") bank=Value(args,ref i,name);
                else if (name=="--session") session=Session(args,ref i,name);
                else if (name=="--recover") recover=true;
                else throw new CliException(Usage,"Unknown option for convert: "+name);
            }
            if (input==null || output==null) throw new CliException(Usage,"convert needs --input and --out.");
            Converter.Run(input,output,game,node,session,recover,bank);
            return Success;
        }

        static int PackCommand(string[] args,string mode) {
            string node=null;
            var positional=new System.Collections.Generic.List<string>();
            for (int i=1;i<args.Length;i++) {
                string name=Name(args[i]);
                if (name=="--node") node=Value(args,ref i,name);
                else if (name.Length>0 && name[0]=='-') throw new CliException(Usage,"Unknown option for "+mode+": "+name);
                else positional.Add(args[i]);
            }
            if (positional.Count!=2) throw new CliException(Usage,mode+" needs a source and a destination.");
            return Packer.Run(mode,positional[0],positional[1],node);
        }

        // Accepts "--name value" and "--name=value".
        internal static string Name(string argument) {
            int equal=argument.IndexOf('=');
            return equal>0 ? argument.Substring(0,equal) : argument;
        }

        internal static string Value(string[] args,ref int i,string name) {
            string argument=args[i];
            int equal=argument.IndexOf('=');
            if (equal>0) return argument.Substring(equal+1);
            if (i+1>=args.Length) throw new CliException(Usage,"Missing a value for "+name);
            return args[++i];
        }

        internal static int Session(string[] args,ref int i,string name) {
            string text=Value(args,ref i,name);
            int session;
            if (!Int32.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out session) || session<0 || session>65535)
                throw new CliException(Usage,"--session needs a number from 0 to 65535.");
            return session;
        }

        internal static string ToolVersion() {
            Assembly assembly=Assembly.GetEntryAssembly();
            if (assembly==null) return "unknown";
            object[] attributes=assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute),false);
            if (attributes.Length>0 && attributes[0] is AssemblyInformationalVersionAttribute)
                return ((AssemblyInformationalVersionAttribute)attributes[0]).InformationalVersion;
            System.Version version=assembly.GetName().Version;
            return version==null ? "unknown" : version.ToString();
        }
    }
}
