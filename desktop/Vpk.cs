using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;

namespace UniMidway {
// Dota VPK v2. The supplied index stays read-only for the lifetime of this object.
// Offsets below are absolute byte positions within pak01_dir.vpk.
internal sealed class Vpk {
    const int Header=28, Entry=18, Block=28, Sums=48, Signature=20;
    const int Inline=0x7fff, Chunk=1<<20, MaxLocale=16<<20;
    const uint Magic=0x55AA1234;
    readonly byte[] bytes;
    readonly int treeEnd, tableEnd;
    readonly HashSet<int> used=new HashSet<int>();
    int english, russian;

    internal int Next {get;private set;}
    internal int RussianArchive {get{return U16(russian+6);}}
    internal bool Uses(int number) {return used.Contains(number);}

    static void Need(bool ok,string message) {
        if(!ok) throw new InvalidDataException(message);
    }
    int U16(int p) {return BitConverter.ToUInt16(bytes,p);}
    uint U32(int p) {return BitConverter.ToUInt32(bytes,p);}
    static void Put(byte[] dst,int pos,uint value) {
        Buffer.BlockCopy(BitConverter.GetBytes(value),0,dst,pos,4);
    }
    void Track(int archive) {
        Need(archive<Inline,"Неподдерживаемый номер части VPK.");
        used.Add(archive);
        Next=Math.Max(Next,archive+1);
    }

    internal Vpk(byte[] index) {
        bytes=index;
        Need(BitConverter.IsLittleEndian && bytes!=null && bytes.Length>=Header+Sums+Signature &&
             U32(0)==Magic && U32(4)==2 && U32(12)==0 && U32(20)==Sums && U32(24)==Signature,
             "Эта версия формата VPK не поддерживается.");
        Need(Header+(long)U32(8)+U32(16)+Sums+Signature==bytes.Length && U32(16)%Block==0,
             "Неверный размер разделов индекса VPK.");
        treeEnd=Header+(int)U32(8);
        tableEnd=treeEnd+(int)U32(16);
        int sig=tableEnd+Sums;
        Need(U32(sig)==Magic && U32(sig+4)==1 && U32(sig+8)==0 && U32(sig+12)==0 && U32(sig+16)==0,
             "Индекс подписан или использует неизвестный формат подписи. Изменение недоступно.");
        using(var md5=MD5.Create()) {
            Verify(tableEnd,md5.ComputeHash(bytes,Header,treeEnd-Header));
            Verify(tableEnd+16,md5.ComputeHash(bytes,treeEnd,tableEnd-treeEnd));
            Verify(tableEnd+32,md5.ComputeHash(bytes,0,tableEnd+32));
        }
        ParseTree();
        for(int p=treeEnd;p<tableEnd;p+=Block) {
            uint length=U32(p+8);
            Need(U16(p+2)<=1 && length>0 && length<=Chunk && U32(p+4)+(long)length<=1L<<32,
                 "Неизвестный формат блока VPK.");
            Track(U16(p));
        }
    }
    void Verify(int pos,byte[] sum) {
        for(int i=0;i<sum.Length;i++)
            Need(bytes[pos+i]==sum[i],"Контрольная сумма индекса VPK не совпадает. Проверьте файлы игры в Steam.");
    }

    // Walk the extension / path / name tree without decoding hundreds of thousands
    // of unrelated names. A zero byte terminates each string and each sibling list.
    bool Word(ref int p) {
        int start=p;
        int end=Array.IndexOf(bytes,(byte)0,start,treeEnd-start);
        Need(end>=0,"Обрывается список файлов в индексе VPK.");
        p=end+1;
        return end!=start;
    }
    bool Is(int start,int end,string ascii) {
        if(end-start!=ascii.Length+1)return false;
        for(int i=0;i<ascii.Length;i++) if(bytes[start+i]!=ascii[i])return false;
        return true;
    }
    void ParseTree() {
        int p=Header;
        for(;;) {
            int ext=p;if(!Word(ref p))break;
            bool text=Is(ext,p,"txt");
            for(;;) {
                int folder=p;if(!Word(ref p))break;
                bool locale=text && Is(folder,p,"resource/localization");
                for(;;) {
                    int name=p;if(!Word(ref p))break;
                    Need(treeEnd-p>=Entry && U16(p+16)==0xffff && U16(p+4)<=treeEnd-p-Entry,
                         "Повреждена запись файла в индексе VPK.");
                    int preload=U16(p+4), archive=U16(p+6);
                    if(archive==Inline) Need(U32(p+12)==0,"Встроенные данные VPK не поддерживаются.");
                    else Track(archive);
                    if(locale) {
                        bool en=Is(name,p,"dark_carnival_game_mode_english");
                        if(en || Is(name,p,"dark_carnival_game_mode_russian")) {
                            Need((en?english:russian)==0 && preload==0 && archive<Inline &&
                                 U32(p+12)>0 && U32(p+12)<=MaxLocale,
                                 "Не удалось однозначно определить файл перевода события.");
                            if(en)english=p;else russian=p;
                        }
                    }
                    p+=Entry+preload;
                }
            }
        }
        Need(p==treeEnd,"В конце каталога VPK обнаружены неизвестные данные.");
        Need(english!=0 && russian!=0,"В этой версии игры нет одной из таблиц перевода «Балагана безумия».");
    }

    static readonly uint[] crcTable=MakeCrcTable();
    static uint[] MakeCrcTable() {
        var table=new uint[256];
        for(uint i=0;i<table.Length;i++) {
            uint x=i;
            for(int bit=0;bit<8;bit++)x=(x>>1)^((x&1)==0?0u:0xedb88320u);
            table[i]=x;
        }
        return table;
    }
    static uint Crc(byte[] data) {
        uint x=uint.MaxValue;
        foreach(byte b in data)x=(x>>8)^crcTable[(x^b)&255];
        return ~x;
    }
    internal byte[] Read(string dir,bool russian) {
        int p=russian?this.russian:english;
        string name="pak01_"+U16(p+6).ToString("D3",CultureInfo.InvariantCulture)+".vpk";
        string file=Path.Combine(dir,name);
        Need(File.Exists(file),"Не найдена часть архива "+name+". Проверьте файлы игры в Steam.");
        int length=(int)U32(p+12);
        long offset=U32(p+8);
        using(var reader=new BinaryReader(File.OpenRead(file))) {
            Need(offset+length<=reader.BaseStream.Length,"Файл локализации выходит за границы "+name+".");
            reader.BaseStream.Position=offset;
            var data=reader.ReadBytes(length);
            Need(data.Length==length && Crc(data)==U32(p),"Повреждена локализация в "+name+". Проверьте файлы игры в Steam.");
            return data;
        }
    }

    internal byte[] Redirect(int number,byte[] payload) {
        Need(number>=Next && number<Inline && !Uses(number),"Номер новой части VPK занят или недоступен.");
        Need(payload!=null && payload.Length>0 && payload.Length<=MaxLocale,"Недопустимый размер русского перевода.");
        int added=((payload.Length+Chunk-1)/Chunk)*Block;
        Need(bytes.Length<=int.MaxValue-added,"Слишком большой индекс VPK.");
        var result=new byte[bytes.Length+added];
        Buffer.BlockCopy(bytes,0,result,0,tableEnd);
        Buffer.BlockCopy(bytes,tableEnd+Sums,result,tableEnd+added+Sums,Signature);
        Put(result,16,(uint)(tableEnd-treeEnd+added));
        Put(result,russian,Crc(payload));
        result[russian+6]=(byte)(number&255);
        result[russian+7]=(byte)(number>>8);
        Put(result,russian+8,0);
        Put(result,russian+12,(uint)payload.Length);
        using(var md5=MD5.Create()) {
            int p=tableEnd;
            for(int offset=0;offset<payload.Length;offset+=Chunk,p+=Block) {
                int n=Math.Min(Chunk,payload.Length-offset);
                Put(result,p,(uint)number); // low 16 bits: archive, high 16 bits: type 0 (MD5)
                Put(result,p+4,(uint)offset);
                Put(result,p+8,(uint)n);
                md5.ComputeHash(payload,offset,n).CopyTo(result,p+12);
            }
            md5.ComputeHash(result,Header,treeEnd-Header).CopyTo(result,p);
            md5.ComputeHash(result,treeEnd,p-treeEnd).CopyTo(result,p+16);
            md5.ComputeHash(result,0,p+32).CopyTo(result,p+32);
        }
        return result;
    }
}
}
