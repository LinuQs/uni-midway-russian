using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.IO.Compression;

namespace UniMidway {
internal sealed class Localization {
    sealed class Row { internal string Key, EnglishHash, Russian; internal bool Addon; }
    readonly List<Row> rows=new List<Row>();
    static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
    const string Entry=@"[ \t]*""([^""\r\n]+)""[ \t]+""((?:[^""\\]|\\.)*)""[ \t]*(?://[^\r\n]*)?";
    static readonly Regex Pair=new Regex(@"\A"+Entry+@"\z",RegexOptions.Compiled);
    // Keep multiline values intact. Non-entry lines still go through the strict table parser.
    static readonly Regex Record=new Regex(@"\G(?:"+Entry+@"|[^\r\n]*)(?=\r?\n|\z)");
    static string[] Records(string text) {
        var lines=new List<string>();
        int start=0;
        while(true) {
            var match=Record.Match(text,start);
            if(!match.Success)throw Table.Invalid();
            lines.Add(match.Value);
            start+=match.Length;
            if(start==text.Length)return lines.ToArray();
            start+=text[start]=='\r'?2:1;
        }
    }
    static string Field(BinaryReader r) {
        int n=r.ReadInt32();
        if(n<1 || n>1048576)throw new InvalidDataException();
        byte[] bytes=r.ReadBytes(n);
        if(bytes.Length!=n)throw new EndOfStreamException();
        return Utf8.GetString(bytes);
    }
    internal Localization() {
        using(var r=new BinaryReader(new GZipStream(Patch.Resource("patch"),CompressionMode.Decompress))) {
            int count=r.ReadInt32();
            if(count<=0 || count>100000)throw new InvalidDataException();
            for(int i=0;i<count;i++) {
                string key=Field(r);
                bool addon=key.StartsWith("addon/",StringComparison.Ordinal);
                rows.Add(new Row{Key=addon?key.Substring(6):key,Addon=addon,EnglishHash=Field(r),Russian=Field(r)});
            }
        }
    }
    sealed class Table {
        internal readonly string[] Lines;
        internal readonly Dictionary<string,int> Positions=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string,string> Values=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        internal int End;
        internal Table(byte[] bytes,string language) {
            Lines=Records(Utf8.GetString(bytes).TrimStart('\uFEFF'));
            int phase=0;
            for(int i=0;i<Lines.Length;i++) {
                string line=Lines[i].Trim();
                if(line.Length==0 || line.StartsWith("//",StringComparison.Ordinal))continue;
                if(phase==0 && line=="\"lang\""){phase++;continue;}
                if((phase==1 || phase==4) && line=="{"){phase++;continue;}
                if(phase==3 && line=="\"Tokens\""){phase++;continue;}
                if(phase==5 && line=="}"){End=i;phase++;continue;}
                if(phase==6 && line=="}"){phase++;continue;}
                Match m=Pair.Match(Lines[i]);
                if(!m.Success)throw Invalid();
                string key=m.Groups[1].Value,value=m.Groups[2].Value;
                if(phase==2 && key=="Language" && value.Equals(language,StringComparison.OrdinalIgnoreCase)){phase++;continue;}
                if(phase!=5 || Values.ContainsKey(key))throw Invalid();
                Positions.Add(key,i);Values.Add(key,value);
            }
            if(phase!=7)throw Invalid();
        }
        internal static InvalidDataException Invalid() {return new InvalidDataException("Формат локализации Dota изменился. Нужна проверка новой версии.");}
    }
    // These are stale English labels in the Russian table of client 7020.
    static bool EnglishFallback(string source,string current) {
        return current.Equals(source,StringComparison.OrdinalIgnoreCase) ||
            (source=="Ghost Ship" && current=="Ghostship") ||
            (source=="Morph: Ghost Ship" && current=="Morph: Ghostship") ||
            (source=="Disposed" && current=="Dispose") ||
            (source=="Swiftslash" && current=="Yurnero's Katana") ||
            (source=="Healing Ward" && current=="Healing Mask");
    }
    internal byte[] Merge(byte[] english,byte[] russian,out int applied,out int changed,out int official,bool addon=false) {
        var en=new Table(english,"English");var ru=new Table(russian,"Russian");
        var additions=new StringBuilder();
        applied=changed=official=0;
        foreach(var row in rows) {
            if(row.Addon!=addon)continue;
            string source,current;
            if(!en.Values.TryGetValue(row.Key,out source))continue;
            bool exists=ru.Values.TryGetValue(row.Key,out current);
            if(exists && !String.IsNullOrWhiteSpace(current) && !EnglishFallback(source,current)){official++;continue;}
            if(Patch.Hash(Utf8.GetBytes(source))!=row.EnglishHash){changed++;continue;}
            if(exists) {
                int i=ru.Positions[row.Key];
                var value=Pair.Match(ru.Lines[i]).Groups[2];
                ru.Lines[i]=ru.Lines[i].Remove(value.Index,value.Length).Insert(value.Index,row.Russian);
            } else additions.Append("\t\t\"").Append(row.Key).Append("\"\t\"").Append(row.Russian).Append("\"\r\n");
            applied++;
        }
        if(applied==0)return null;
        ru.Lines[ru.End]=additions.ToString()+ru.Lines[ru.End];
        return Utf8.GetBytes("\uFEFF"+String.Join("\r\n",ru.Lines));
    }
}
}
