using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Collections.Generic;

namespace UniMidway {
internal enum Status { Ready, Installed, Partial, CleanUp, Conflict, Missing, Current, Retire }
internal sealed class Patch {
    internal const string Index="pak01_dir.vpk", Backup="pak01_dir.uni-midway.original", Info="pak01_dir.uni-midway.info";
    readonly Localization dictionary=new Localization();
    internal string Version="—",Shard="",Detail="";
    internal int Applied,Changed,Official;
    internal bool Previous,LegacyInstalled;
    string inspected;
    internal static Stream Resource(string name) {return Assembly.GetExecutingAssembly().GetManifestResourceStream(name);}
    internal static string Hash(byte[] bytes) {
        using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
    }
    static byte[] Read(string path) {
        var f=new FileInfo(path);
        Require((f.Attributes&FileAttributes.ReparsePoint)==0 && f.Length<=128*1024*1024);
        return File.ReadAllBytes(path);
    }
    static string Sum(string path) {return File.Exists(path)?Hash(Read(path)):"";}
    static string Client(string dir) {
        var match=Regex.Match(File.ReadAllText(Path.Combine(dir,"steam.inf")),@"(?m)^ClientVersion=(\d+)\s*$");
        if(!match.Success)throw new InvalidDataException("Не найдена версия клиента в steam.inf.");
        return match.Groups[1].Value;
    }
    static string Archive(int n) {return "pak01_"+n.ToString("000")+".vpk";}
    sealed class Receipt {
        internal string Client,Original,Patched,Archive,Content,Addon="",Translated="";
        internal int Number {get{return int.Parse(Archive.Substring(6,Archive.Length-10));}}
        internal string Encode() {
            return "client="+Client+"\r\noriginal="+Original+"\r\npatched="+Patched+"\r\narchive="+Archive+"\r\ncontent="+Content+"\r\n"+(Addon==""?"":"addon="+Addon+"\r\ntranslated="+Translated+"\r\n");
        }
        internal static Receipt Parse(string path) {
            var fields=new Dictionary<string,string>();
            foreach(var line in File.ReadAllLines(path)) {
                int p=line.IndexOf('=');
                Require(p>0 && !fields.ContainsKey(line.Substring(0,p)));
                fields.Add(line.Substring(0,p),line.Substring(p+1));
            }
            foreach(string key in new[]{"client","original","patched","archive","content"})Require(fields.ContainsKey(key));
            foreach(string key in new[]{"original","patched","content"})Require(Regex.IsMatch(fields[key],"^[0-9a-f]{64}$"));
            Require(Regex.IsMatch(fields["client"],"^[0-9]+$") && Regex.IsMatch(fields["archive"],@"^pak01_[0-9]{3,5}\.vpk$"));
            var record=new Receipt{Client=fields["client"],Original=fields["original"],Patched=fields["patched"],Archive=fields["archive"],Content=fields["content"]};
            Require(record.Number<32767 && Patch.Archive(record.Number)==record.Archive);
            if(fields.ContainsKey("addon") || fields.ContainsKey("translated")) {
                record.Addon=fields["addon"];record.Translated=fields["translated"];
                Require(Regex.IsMatch(record.Addon,"^[0-9a-f]{64}$") && Regex.IsMatch(record.Translated,"^[0-9a-f]{64}$") && record.Addon!=record.Translated);
            }
            return record;
        }
        // The first independent release predates receipts. Recognise only its exact files.
        internal static Receipt Legacy(string dir,string index,string backup,string client) {
            const string original="89a3f4b85dcee23c82c0ab00c1e1d47b695dcb5ce9f89488de468b404990f767";
            const string patched="c18c59007aa1115c83279697e06fff417015656733f5dd512d1af3d9468c95ae";
            const string content="1a2fec2b73f997ac3366444dc934e5595f531d1214a74a2ba55b942d34eb0204";
            if(backup!=original)return null;
            if(index!=patched && client=="7010" && Sum(Path.Combine(dir,"pak01_711.vpk"))!=content)return null;
            return new Receipt{Client="7010",Original=original,Patched=patched,Archive="pak01_711.vpk",Content=content};
        }
    }
    const string AddonBackup="addon_russian.uni-midway.original";
    static string Addon(string dir,string lang) {
        string path=Directory.GetParent(Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar)).FullName;
        foreach(string part in new[]{"dota_addons","dark_carnival","resource"}) {
            path=Path.Combine(path,part);
            if(Directory.Exists(path))Require((File.GetAttributes(path)&FileAttributes.ReparsePoint)==0);
        }
        return Path.Combine(path,"addon_"+lang+".txt");
    }
    static void ReplaceChecked(string path,byte[] data,string before,Action guard) {
        string temp=path+"."+Guid.NewGuid().ToString("N");
        try {
            Write(temp,data);guard();Require(Sum(path)==before && Sum(temp)==Hash(data));
            File.Replace(temp,path,null);
        } finally {File.Delete(temp);}
    }
    sealed class Plan {
        internal string Ru="",En="",Saved="";
        internal byte[] Extra;
        internal bool ActiveAddon;
        internal Status State;
        internal string Client,IndexHash,BackupHash,InfoHash;
        internal byte[] Original,Data,Patched;
        internal Receipt Old,Next;
        internal bool Retire,OwnShard;
        internal string Fingerprint {get{return String.Join("|",State.ToString(),Ru,En,Saved,Client,IndexHash,BackupHash,InfoHash,OwnShard.ToString(),Next==null?"":Next.Encode());}}
    }
    Plan Scan(string dir) {
        var p=new Plan{State=Status.Missing};
        if(String.IsNullOrEmpty(dir) || !File.Exists(Path.Combine(dir,Index)))return p;
        p.Client=Client(dir);
        p.Original=Read(Path.Combine(dir,Index));p.IndexHash=Hash(p.Original);
        var current=new Vpk(p.Original);
        string backup=Path.Combine(dir,Backup),info=Path.Combine(dir,Info);
        p.BackupHash=Sum(backup);p.InfoHash=Sum(info);
        p.Old=p.InfoHash!=""?Receipt.Parse(info):Receipt.Legacy(dir,p.IndexHash,p.BackupHash,p.Client);
        if(p.Old==null && p.BackupHash!="")throw new InvalidDataException("Найдена неизвестная резервная копия. Сохраните её и проверьте файлы через Steam. Инструкция есть на странице русификатора.");
        string ru=Addon(dir,"russian"),en=Addon(dir,"english");
        p.Ru=Sum(ru);p.En=Sum(en);p.Saved=Sum(Path.Combine(dir,AddonBackup));
        Require(p.Saved=="" || (p.Old!=null && p.Old.Addon==p.Saved));
        if(p.Old!=null) {
            p.ActiveAddon=p.Old.Translated!="" && p.Ru==p.Old.Translated;
            Require(!p.ActiveAddon || p.Saved==p.Old.Addon);
            var old=p.Old;
            bool saved=p.BackupHash==old.Original;
            Require(saved || p.BackupHash=="");
            string part=Path.Combine(dir,old.Archive);
            bool active=p.IndexHash==old.Patched;
            bool restored=p.IndexHash==old.Original;
            if(active && p.Client!=old.Client)
                throw new InvalidDataException("Версия игры изменилась, но остался индекс перевода. Проверьте целостность файлов Dota 2 в Steam, затем откройте русификатор снова.");
            if(active || (restored && p.Client==old.Client)) {
                Require(!active || saved);
                bool present=File.Exists(part);
                Require(!present || (saved && Sum(part)==old.Content));
                var original=new Vpk(active?Read(backup):p.Original);
                Require(!original.Uses(old.Number));
                if(present)Require(Hash(original.Redirect(old.Number,Read(part)))==old.Patched);
                p.OwnShard=present;
                p.State=active?(present && (old.Addon=="" || p.ActiveAddon)?Status.Installed:Status.Partial):Status.CleanUp;
                return p;
            }
            // Steam may reuse the archive number. Never move a file referenced by its new index.
            if(Hash(current.Read(dir,true))==old.Content)
                throw new InvalidDataException("Новый индекс всё ещё использует прежний перевод. Сначала проверьте целостность игры через Steam.");
            p.Retire=true;
            p.OwnShard=saved && !current.Uses(old.Number) && File.Exists(part) &&
                new FileInfo(part).Length<=16*1024*1024 && Sum(part)==old.Content &&
                Hash(new Vpk(Read(backup)).Redirect(old.Number,Read(part)))==old.Patched;
        }
        if(p.Retire && p.ActiveAddon){p.State=Status.Retire;return p;}
        if(p.En!="" || p.Ru!="" || int.Parse(p.Client)>=7020) {
            if(p.En=="" || p.Ru=="")throw new InvalidDataException("Не найдены файлы события. Проверьте целостность игры в Steam.");
            int a,c,o;
            p.Extra=dictionary.Merge(Read(en),Read(ru),out a,out c,out o,true);
            Applied=a;Changed=c;Official=o;
        }
        int count,changed,official;
        p.Data=dictionary.Merge(current.Read(dir,false),current.Read(dir,true),out count,out changed,out official);
        Applied+=count;Changed+=changed;Official+=official;
        if(p.Extra!=null && p.Data==null)throw new InvalidDataException("Изменилась основная таблица события. Проверьте обновления Uni.");
        if(p.Data==null){p.State=p.Retire?Status.Retire:Status.Current;return p;}
        int number=current.Next;
        while(number<32767 && (File.Exists(Path.Combine(dir,Archive(number))) || Directory.Exists(Path.Combine(dir,Archive(number)))))number++;
        Require(number<32767);
        p.Patched=current.Redirect(number,p.Data);
        p.Next=new Receipt{Client=p.Client,Original=p.IndexHash,Patched=Hash(p.Patched),Archive=Archive(number),Content=Hash(p.Data)};
        if(p.Extra!=null){p.Next.Addon=p.Ru;p.Next.Translated=Hash(p.Extra);}
        p.State=Status.Ready;
        return p;
    }
    internal Status Inspect(string dir) {
        Version="—";Shard=Detail="";Applied=Changed=Official=0;Previous=LegacyInstalled=false;inspected=null;
        try {
            var p=Scan(dir);inspected=p.Fingerprint;Version=p.Client??"—";Previous=p.Retire;
            LegacyInstalled=p.State==Status.Installed && p.En!="" && p.Old.Addon=="";
            Shard=p.Next!=null?p.Next.Archive:p.Old!=null?p.Old.Archive:"";
            return p.State;
        } catch(Exception e) {
            Detail=e.Message;return Status.Conflict;
        }
    }
    internal static bool Relevant(string dir,string exe,IEnumerable<string> steamRoots) {
        string path=Path.GetFullPath(exe);
        string game=Path.GetFullPath(Path.Combine(dir,"..")).TrimEnd('\\')+"\\";
        if(Path.GetFileName(path).Equals("dota2.exe",StringComparison.OrdinalIgnoreCase))
            return path.StartsWith(game,StringComparison.OrdinalIgnoreCase);
        foreach(string root in steamRoots)
            if(!String.IsNullOrWhiteSpace(root) && String.Equals(path,Path.GetFullPath(Path.Combine(root,"steam.exe")),StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }
    internal static string Blocker(string dir) {
        var roots=new List<string>{
            Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam","SteamPath",null) as string,
            Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam","InstallPath",null) as string,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam")
        };
        for(var parent=new DirectoryInfo(dir);parent!=null;parent=parent.Parent)
            if(parent.Name.Equals("steamapps",StringComparison.OrdinalIgnoreCase) && parent.Parent!=null)
                roots.Add(parent.Parent.FullName);
        foreach(string name in new[]{"dota2","steam"}) {
            var processes=Process.GetProcessesByName(name);
            try {
                foreach(var p in processes) {
                    string path;
                    try { path=p.MainModule.FileName; }
                    catch(InvalidOperationException) { if(p.HasExited) continue; throw; }
                    catch(System.ComponentModel.Win32Exception) {
                        if(p.HasExited) continue;
                        return "Не удалось проверить "+name+".exe (PID "+p.Id+"). Проверьте процесс в диспетчере задач.";
                    }
                    if(!Relevant(dir,path,roots)) continue;
                    return (name=="steam"?"Выйдите из Steam через «Steam → Выход».":"Закройте Dota 2.")+" Нажмите «Проверить».\n"+path+" (PID "+p.Id+")";
                }
            } finally { foreach(var p in processes) p.Dispose(); }
        }
        try { using(File.Open(Path.Combine(dir,Index),FileMode.Open,FileAccess.Read,FileShare.None)) {} }
        catch(IOException ex) { return "Индекс игры недоступен. Закройте программы, работающие с файлами Dota 2, и нажмите «Проверить».\n"+ex.Message; }
        return null;
    }
    static void Closed(string dir) {
        string reason=Blocker(dir);
        if(reason!=null) throw new IOException(reason);
    }
    static void Require(bool ok) { if(!ok) throw new IOException("Файлы изменились. Обновите состояние и проверьте версию игры."); }
    static void Write(string path,byte[] bytes) {
        using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { f.Write(bytes,0,bytes.Length); f.Flush(true); }
    }

    internal void Change(string dir,Status expected,Action checkClosed=null) {
        Action guard=checkClosed??delegate {Closed(dir);};
        guard();
        using(var mutex=new System.Threading.Mutex(false,@"Local\Uni.Midway.V1")) {
            try {if(!mutex.WaitOne(0))throw new IOException("Уже работает другой экземпляр русификатора.");}
            catch(System.Threading.AbandonedMutexException) {}
            try {
                var plan=Scan(dir);
                Require(plan.State==expected && (checkClosed!=null || inspected==plan.Fingerprint));
                guard();
                if(plan.Retire)Retire(dir,plan,guard);
                if(expected==Status.Ready)Install(dir,plan,guard);
                else if(expected!=Status.Retire)Restore(dir,plan,guard);
            } finally {mutex.ReleaseMutex();}
        }
    }
    static void Same(string dir,Plan p) {
        Require(Client(dir)==p.Client && Sum(Path.Combine(dir,Index))==p.IndexHash &&
            Sum(Path.Combine(dir,Backup))==p.BackupHash && Sum(Path.Combine(dir,Info))==p.InfoHash &&
            Sum(Addon(dir,"russian"))==p.Ru && Sum(Addon(dir,"english"))==p.En && Sum(Path.Combine(dir,AddonBackup))==p.Saved);
    }
    static void RestoreAddon(string dir,Plan p,Action guard) {
        if(!p.ActiveAddon)return;
        byte[] data=Read(Path.Combine(dir,AddonBackup));
        Require(Hash(data)==p.Old.Addon);
        ReplaceChecked(Addon(dir,"russian"),data,p.Old.Translated,delegate{guard();Same(dir,p);});
        p.Ru=p.Old.Addon;p.ActiveAddon=false;
    }
    static void Retire(string dir,Plan p,Action guard) {
        guard();Same(dir,p);RestoreAddon(dir,p,guard);
        Same(dir,p);
        string dest=Path.Combine(dir,"Uni-Midway-previous-"+p.Old.Client+"-"+Guid.NewGuid().ToString("N").Substring(0,12));
        Directory.CreateDirectory(dest);
        if(p.OwnShard) {
            string part=Path.Combine(dir,p.Old.Archive);
            Require(Sum(part)==p.Old.Content && !new Vpk(p.Original).Uses(p.Old.Number));
            File.Move(part,Path.Combine(dest,p.Old.Archive));
        }
        if(p.Saved!=""){File.Move(Path.Combine(dir,AddonBackup),Path.Combine(dest,AddonBackup));p.Saved="";}
        if(p.BackupHash!="")File.Move(Path.Combine(dir,Backup),Path.Combine(dest,Backup));
        if(p.InfoHash!="")File.Move(Path.Combine(dir,Info),Path.Combine(dest,Info));
        p.BackupHash=p.InfoHash="";
    }
    static void Install(string dir,Plan p,Action guard) {
        string idx=Path.Combine(dir,Index),bak=Path.Combine(dir,Backup),info=Path.Combine(dir,Info);
        string part=Path.Combine(dir,p.Next.Archive),temp=idx+"."+Guid.NewGuid().ToString("N");
        byte[] receipt=Encoding.UTF8.GetBytes(p.Next.Encode());
        bool recorded=false,saved=false,placed=false;
        try {
            Write(temp,p.Patched);Write(temp+".bak",p.Original);Write(temp+".part",p.Data);Write(temp+".info",receipt);
            Require(Sum(temp)==p.Next.Patched && Sum(temp+".bak")==p.IndexHash &&
                    Sum(temp+".part")==p.Next.Content && Sum(temp+".info")==Hash(receipt));
            guard();Same(dir,p);
            File.Move(temp+".info",info);recorded=true;
            File.Move(temp+".bak",bak);saved=true;
            File.Move(temp+".part",part);placed=true;
            guard();
            Require(Client(dir)==p.Client && Sum(idx)==p.IndexHash && Sum(bak)==p.IndexHash &&
                    Sum(part)==p.Next.Content && Sum(info)==Hash(receipt));
            if(p.Extra!=null) {
                string path=Addon(dir,"russian"),copy=Path.Combine(dir,AddonBackup);
                byte[] original=Read(path);Require(Hash(original)==p.Ru);
                Write(copy,original);Require(Sum(copy)==p.Ru);
                ReplaceChecked(path,p.Extra,p.Ru,delegate{guard();Require(Client(dir)==p.Client && Sum(Addon(dir,"english"))==p.En);});
                guard();Require(Sum(idx)==p.IndexHash && Client(dir)==p.Client && Sum(path)==p.Next.Translated);
            }
            File.Replace(temp,idx,null);
            Require(Sum(idx)==p.Next.Patched);
        } catch {
            if(Sum(idx)==p.IndexHash) {
                if(recorded && p.Extra!=null) {
                    string path=Addon(dir,"russian"),copy=Path.Combine(dir,AddonBackup);
                    if(Sum(path)==p.Next.Translated) {
                        byte[] original=Read(copy);Require(Hash(original)==p.Ru);
                        ReplaceChecked(path,original,p.Next.Translated,guard);
                    }
                    if(Sum(copy)==p.Ru)File.Delete(copy);
                }
                if(placed && Sum(part)==p.Next.Content)File.Delete(part);
                if(saved && Sum(bak)==p.IndexHash)File.Delete(bak);
                if(recorded && Sum(info)==Hash(receipt))File.Delete(info);
            }
            throw;
        } finally {
            foreach(string suffix in new[]{"",".bak",".part",".info"})File.Delete(temp+suffix);
        }
    }
    static void Restore(string dir,Plan p,Action guard) {
        Require(p.State==Status.Installed || p.State==Status.Partial || p.State==Status.CleanUp);
        string idx=Path.Combine(dir,Index),bak=Path.Combine(dir,Backup),info=Path.Combine(dir,Info);
        string part=Path.Combine(dir,p.Old.Archive);
        guard();Same(dir,p);
        RestoreAddon(dir,p,guard);
        if(p.State!=Status.CleanUp) {
            string temp=idx+"."+Guid.NewGuid().ToString("N");
            try {
                Write(temp,Read(bak));Require(Sum(temp)==p.Old.Original);
                guard();Same(dir,p);
                File.Replace(temp,idx,null);
            } finally {File.Delete(temp);}
        }
        Require(Sum(idx)==p.Old.Original);
        if(p.Saved!=""){Require(Sum(Path.Combine(dir,AddonBackup))==p.Saved);File.Delete(Path.Combine(dir,AddonBackup));}
        if(p.OwnShard){Require(Sum(part)==p.Old.Content);File.Delete(part);}
        if(p.BackupHash!=""){Require(Sum(bak)==p.Old.Original);File.Delete(bak);}
        if(p.InfoHash!=""){Require(Sum(info)==p.InfoHash);File.Delete(info);}
    }
}
}
