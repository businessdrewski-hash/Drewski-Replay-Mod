using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Bellum {
    // One JSON reader and writer for both hosts: Windows PowerShell 5.1 compiles
    // these sources with the in-box C# 5 compiler, and the .NET 10 tool compiles
    // the same files. Type fidelity is the contract. Integrals in Int32 range are
    // Int32, larger integrals are Int64, fractions are Decimal, and Write(Read(x))
    // returns the same text for the recorder grammar.
    internal static class FastReplayJson {
        const int MaxDepth=64;

        public static object Read(string text) {
            if(text==null)throw new FormatException("Invalid recorder JSON: no text");
            int index=0;
            object value=Value(text,ref index,0);
            Space(text,ref index);
            if(index!=text.Length)throw Bad(index);
            return value;
        }

        public static string Write(object value) {
            var text=new StringBuilder(256);
            WriteValue(text,value);
            return text.ToString();
        }

        static FormatException Bad(int index) {
            return new FormatException("Invalid recorder JSON at offset "+index.ToString(CultureInfo.InvariantCulture));
        }

        static void Space(string text,ref int i) {
            while(i<text.Length) {
                char c=text[i];
                if(c==' ' || c=='\t' || c=='\r' || c=='\n')i++;
                else return;
            }
        }

        static object Value(string text,ref int i,int depth) {
            Space(text,ref i);
            if(i>=text.Length)throw Bad(i);
            char c=text[i];
            if(c=='[')return ArrayValue(text,ref i,depth+1);
            if(c=='{')return ObjectValue(text,ref i,depth+1);
            if(c=='"')return StringValue(text,ref i);
            if(c=='t'){Literal(text,ref i,"true");return true;}
            if(c=='f'){Literal(text,ref i,"false");return false;}
            if(c=='n'){Literal(text,ref i,"null");return null;}
            return NumberValue(text,ref i);
        }

        static object ArrayValue(string text,ref int i,int depth) {
            if(depth>MaxDepth)throw new FormatException("Recorder JSON is nested too deeply");
            i++;Space(text,ref i);
            if(i<text.Length && text[i]==']'){i++;return new object[0];}
            var items=new List<object>();
            while(true) {
                items.Add(Value(text,ref i,depth));
                Space(text,ref i);
                if(i>=text.Length)throw Bad(i);
                char end=text[i++];
                if(end==']')return items.ToArray();
                if(end!=',')throw Bad(i-1);
            }
        }

        static object ObjectValue(string text,ref int i,int depth) {
            if(depth>MaxDepth)throw new FormatException("Recorder JSON is nested too deeply");
            i++;Space(text,ref i);
            var members=new Dictionary<string,object>();
            if(i<text.Length && text[i]=='}'){i++;return members;}
            while(true) {
                Space(text,ref i);
                if(i>=text.Length || text[i]!='"')throw Bad(i);
                string key=StringValue(text,ref i);
                Space(text,ref i);
                if(i>=text.Length || text[i++]!=':')throw Bad(i-1);
                members[key]=Value(text,ref i,depth);
                Space(text,ref i);
                if(i>=text.Length)throw Bad(i);
                char end=text[i++];
                if(end=='}')return members;
                if(end!=',')throw Bad(i-1);
            }
        }

        static string StringValue(string text,ref int i) {
            i++;
            var value=new StringBuilder();
            while(i<text.Length) {
                char c=text[i++];
                if(c=='"')return value.ToString();
                if(c!='\\'){value.Append(c);continue;}
                if(i>=text.Length)throw Bad(i);
                char escape=text[i++];
                switch(escape) {
                    case '"': value.Append('"');break;
                    case '\\': value.Append('\\');break;
                    case '/': value.Append('/');break;
                    case 'b': value.Append('\b');break;
                    case 'f': value.Append('\f');break;
                    case 'n': value.Append('\n');break;
                    case 'r': value.Append('\r');break;
                    case 't': value.Append('\t');break;
                    case 'u': {
                        int code=0;
                        for(int digit=0;digit<4;digit++) {
                            if(i>=text.Length)throw Bad(i);
                            int hex=Hex(text[i++]);
                            if(hex<0)throw Bad(i-1);
                            code=code*16+hex;
                        }
                        value.Append((char)code);
                        break;
                    }
                    default: throw Bad(i-1);
                }
            }
            throw Bad(i);
        }

        static int Hex(char c) {
            if(c>='0' && c<='9')return c-'0';
            if(c>='a' && c<='f')return c-'a'+10;
            if(c>='A' && c<='F')return c-'A'+10;
            return -1;
        }

        static void Literal(string text,ref int i,string word) {
            if(i+word.Length>text.Length || String.CompareOrdinal(text,i,word,0,word.Length)!=0)throw Bad(i);
            i+=word.Length;
        }

        static object NumberValue(string text,ref int i) {
            int start=i;
            if(i<text.Length && text[i]=='-')i++;
            int whole=i;
            if(i<text.Length && text[i]=='0' && i+1<text.Length && text[i+1]>='0' && text[i+1]<='9')throw Bad(start);
            while(i<text.Length && text[i]>='0' && text[i]<='9')i++;
            if(i==whole)throw Bad(start);
            bool fraction=false, exponent=false;
            if(i<text.Length && text[i]=='.') {
                fraction=true;i++;
                int part=i;
                while(i<text.Length && text[i]>='0' && text[i]<='9')i++;
                if(i==part)throw Bad(start);
            }
            if(i<text.Length && (text[i]=='e' || text[i]=='E')) {
                exponent=true;i++;
                if(i<text.Length && (text[i]=='+' || text[i]=='-'))i++;
                int part=i;
                while(i<text.Length && text[i]>='0' && text[i]<='9')i++;
                if(i==part)throw Bad(start);
            }
            string raw=text.Substring(start,i-start);
            if(!fraction && !exponent) {
                long integral;
                if(Int64.TryParse(raw,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out integral)) {
                    if(integral>=Int32.MinValue && integral<=Int32.MaxValue)return (int)integral;
                    return integral;
                }
            }
            decimal number;
            if(!Decimal.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out number))throw Bad(start);
            return number;
        }

        static void WriteValue(StringBuilder text,object value) {
            if(value==null){text.Append("null");return;}
            var text1=value as string;
            if(text1!=null){WriteString(text,text1);return;}
            if(value is bool){text.Append((bool)value?"true":"false");return;}
            var array=value as object[];
            if(array!=null){WriteArray(text,array);return;}
            var list=value as List<object>;
            if(list!=null){WriteArray(text,list);return;}
            var members=value as Dictionary<string,object>;
            if(members!=null) {
                text.Append('{');
                bool first=true;
                foreach(KeyValuePair<string,object> member in members) {
                    if(!first)text.Append(',');
                    first=false;
                    WriteString(text,member.Key);
                    text.Append(':');
                    WriteValue(text,member.Value);
                }
                text.Append('}');
                return;
            }
            var sequence=value as System.Collections.IEnumerable;
            if(sequence!=null) {
                text.Append('[');
                bool first=true;
                foreach(object item in sequence) {
                    if(!first)text.Append(',');
                    first=false;
                    WriteValue(text,item);
                }
                text.Append(']');
                return;
            }
            if(value is int || value is long) {
                text.Append(Convert.ToString(value,CultureInfo.InvariantCulture));
                return;
            }
            if(value is decimal) {
                text.Append(((decimal)value).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if(value is double) {
                text.Append(((double)value).ToString("R",CultureInfo.InvariantCulture));
                return;
            }
            if(value is float) {
                text.Append(((float)value).ToString("R",CultureInfo.InvariantCulture));
                return;
            }
            var formattable=value as IFormattable;
            if(formattable!=null){
                text.Append(formattable.ToString(null,CultureInfo.InvariantCulture));
                return;
            }
            throw new FormatException("Cannot write "+value.GetType().Name+" as recorder JSON");
        }

        static void WriteArray(StringBuilder text,object[] items) {
            text.Append('[');
            for(int i=0;i<items.Length;i++) {
                if(i>0)text.Append(',');
                WriteValue(text,items[i]);
            }
            text.Append(']');
        }

        static void WriteArray(StringBuilder text,List<object> items) {
            text.Append('[');
            for(int i=0;i<items.Count;i++) {
                if(i>0)text.Append(',');
                WriteValue(text,items[i]);
            }
            text.Append(']');
        }

        static void WriteString(StringBuilder text,string value) {
            text.Append('"');
            for(int i=0;i<value.Length;i++) {
                char c=value[i];
                if(c=='"')text.Append("\\\"");
                else if(c=='\\')text.Append("\\\\");
                else if(c=='\b')text.Append("\\b");
                else if(c=='\f')text.Append("\\f");
                else if(c=='\n')text.Append("\\n");
                else if(c=='\r')text.Append("\\r");
                else if(c=='\t')text.Append("\\t");
                else if(c<0x20 || c>0x7e) {
                    text.Append("\\u").Append(((int)c).ToString("x4",CultureInfo.InvariantCulture));
                } else text.Append(c);
            }
            text.Append('"');
        }
    }
}
