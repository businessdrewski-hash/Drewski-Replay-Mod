using System;

namespace Bellum.Cli {
    internal sealed class CliException : Exception {
        public const int Success=0, Usage=2, NotFound=3, Failure=4;
        public readonly int Code;
        public CliException(int code,string message) : base(message) { Code=code; }
    }
}
