using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Threading;
namespace UniMidway {
internal static class Check {
    static void Assert(bool ok) { if(!ok)throw new Exception("Invariant failed"); }
    static void Block(Action action) { try{action();}catch(IOException){return;}catch(InvalidDataException){return;} throw new Exception("Expected refusal"); }
    static void Finish(Program app) {
        var timeout=DateTime.UtcNow.AddSeconds(12);
        while(app.Busy && DateTime.UtcNow<timeout) {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background,new Action(delegate{}));
            System.Threading.Thread.Sleep(5);
        }
        Assert(!app.Busy);
    }
    static void Press(Program app,string name) {
        var b=(Button)app.Window.FindName(name);Assert(b.IsEnabled);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Finish(app);
    }
    static void Render(Program app,string state,string output,int width=620,int height=560) {
        var root=(FrameworkElement)app.Window.Content;
        var size=new Size(width,height);
        root.Measure(size);root.Arrange(new Rect(size));root.UpdateLayout();
        var page=(FrameworkElement)app.Window.FindName("Page");
        var button=(Button)app.Window.FindName("Action");
        var edge=button.TranslatePoint(new Point(0,button.ActualHeight),page);
        if(edge.Y>page.ActualHeight-76 || button.ActualHeight<44)
            throw new Exception("Action layout: "+edge.Y+" / "+page.ActualHeight);
        double right=0;
        foreach(string name in new[]{"Telegram","Site","GitHub","Overlay"}) {
            var link=(Button)app.Window.FindName(name);
            double left=link.TranslatePoint(new Point(0,0),page).X;
            Assert(left>=right+9 && left+link.ActualWidth<=page.ActualWidth-23);
            right=left+link.ActualWidth;
            if(link.ActualWidth+1<link.DesiredSize.Width-link.Margin.Left-link.Margin.Right || link.ActualHeight<40)
                throw new Exception(name+" layout: "+link.RenderSize+" / "+link.DesiredSize);
            Assert(((string)link.ToolTip).StartsWith("https://"));
        }
        var bmp=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bmp.Render(root);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
        using(var file=File.Create(Path.Combine(output,state+".png"))) png.Save(file);
    }
    static void CopyFixture(string root,string name,string dir) {
        foreach(string file in Directory.GetFiles(Path.Combine(root,name)))File.Copy(file,Path.Combine(dir,Path.GetFileName(file)),true);
    }
    static void UpdatedClient(Patch patch,string root,string dir,Action idle) {
        string idx=Path.Combine(dir,Patch.Index),bak=Path.Combine(dir,Patch.Backup),info=Path.Combine(dir,Patch.Info);
        Assert(patch.Inspect(dir)==Status.Ready);
        const int count=117;
        CopyFixture(root,"unchanged",dir);
        Assert(patch.Inspect(dir)==Status.Ready && patch.Applied==count && patch.Changed==0);
        patch.Change(dir,Status.Ready,idle);
        Assert(patch.Inspect(dir)==Status.Installed);
        patch.Change(dir,Status.Installed,idle);
        Assert(File.ReadAllBytes(idx).SequenceEqual(File.ReadAllBytes(Path.Combine(root,"unchanged",Patch.Index))));
        Console.WriteLine("PASS new index and relocated game data, all "+count+" translations remain applicable");
        File.Delete(Path.Combine(dir,"pak01_711.vpk"));
        File.Delete(Path.Combine(dir,"pak01_712.vpk"));
        CopyFixture(root,"reference",dir);
        patch.Change(dir,Status.Ready,idle);
        File.WriteAllText(Path.Combine(dir,"steam.inf"),"ClientVersion=99999\n");
        Assert(patch.Inspect(dir)==Status.Conflict);
        Block(()=>patch.Change(dir,Status.Installed,idle));
        CopyFixture(root,"update",dir);
        byte[] fresh=File.ReadAllBytes(idx),valve=File.ReadAllBytes(Path.Combine(dir,"pak01_711.vpk"));
        Assert(patch.Inspect(dir)==Status.Ready && patch.Previous && patch.Shard=="pak01_713.vpk");
        Assert(patch.Applied==1 && patch.Official==1 && patch.Changed>0);
        patch.Change(dir,Status.Ready,idle);
        Assert(File.ReadAllBytes(bak).SequenceEqual(fresh));
        var current=new Vpk(File.ReadAllBytes(idx));
        string ru=System.Text.Encoding.UTF8.GetString(current.Read(dir,true));
        Assert(ru.Contains("Официальный перевод") && ru.Contains("Сохранить") && ru.Contains("DarkCarnival_KilledByCreatureNoLives"));
        Assert(!ru.Contains("DarkCarnival_KilledByEliteNoLives") && !ru.Contains("new_event_text"));
        Assert(File.ReadAllText(info).Contains("archive=pak01_713.vpk"));
        patch.Change(dir,Status.Installed,idle);
        Assert(File.ReadAllBytes(idx).SequenceEqual(fresh));
        Assert(File.ReadAllBytes(Path.Combine(dir,"pak01_711.vpk")).SequenceEqual(valve));
        Assert(File.ReadAllText(Path.Combine(dir,"pak01_712.vpk"))=="unrelated");
        Assert(!File.Exists(Path.Combine(dir,"pak01_713.vpk")));
        patch.Change(dir,Status.Ready,idle);
        CopyFixture(root,"localized",dir);
        Assert(patch.Inspect(dir)==Status.Retire);
        patch.Change(dir,Status.Retire,idle);
        Assert(patch.Inspect(dir)==Status.Current && !File.Exists(info) && !File.Exists(bak));
        Assert(File.ReadAllBytes(idx).SequenceEqual(File.ReadAllBytes(Path.Combine(root,"localized",Patch.Index))));
        Console.WriteLine("PASS simulated Steam update, moved localization, official/changed/new strings, occupied archives, fresh rollback and no remaining translations");
    }
    [STAThread] public static int Main(string[] args) {
        var dictionary=new Localization();
        int applied,changed,official;
        var en=System.Text.Encoding.UTF8.GetBytes("\"lang\"\n{\n\"Language\" \"English\"\n\"Tokens\"\n{\n}\n}");
        Func<string,byte[]> russian=value=>System.Text.Encoding.UTF8.GetBytes(
            "\"lang\"\n{\n\"Language\" \"Russian\"\n\"Tokens\"\n{\n\"example\" \""+value+"\n}\n}");
        Assert(dictionary.Merge(en,russian("first\nsecond \\\"quoted\\\"\nthird\" // note"),out applied,out changed,out official)==null);
        Block(()=>dictionary.Merge(en,russian("first\nunterminated"),out applied,out changed,out official));
        var patch=new Patch();
        var game=Directory.CreateDirectory(Path.Combine(args[1],"fixture-"+Guid.NewGuid().ToString("N"))).FullName;
        var dir=Directory.CreateDirectory(Path.Combine(game,"dota")).FullName;
        var resource=Directory.CreateDirectory(Path.Combine(game,@"dota_addons\dark_carnival\resource")).FullName;
        foreach(string lang in new[]{"english","russian"}) {
            string name="addon_"+lang+".txt";
            File.Copy(Path.Combine(args[0],name),Path.Combine(resource,name));
        }
        string addon=Path.Combine(resource,"addon_russian.txt");
        byte[] originalAddon=File.ReadAllBytes(addon);
        var idx=Path.Combine(dir,Patch.Index);var bak=Path.Combine(dir,Patch.Backup);var info=Path.Combine(dir,Patch.Info);
        var original=File.ReadAllBytes(Path.Combine(args[0],"original.vpk"));
        Action idle=delegate{};
        Assert(patch.Inspect(dir)==Status.Missing);
        CopyFixture(args[0],"reference",dir);
        if(patch.Inspect(dir)!=Status.Ready)throw new Exception(patch.Detail);
        Assert(patch.Applied==1501 && patch.Official==0 && patch.Changed==0);
        string part=Path.Combine(dir,patch.Shard);
        string[] steam={@"C:\Program Files (x86)\Steam"};
        const string sample=@"D:\Games\steamapps\common\dota 2 beta\game\dota";
        Assert(Patch.Relevant(sample,@"D:\Games\steamapps\common\dota 2 beta\game\bin\win64\DOTA2.exe",steam));
        Assert(Patch.Relevant(sample,steam[0]+@"\Steam.exe",steam));
        Assert(!Patch.Relevant(sample,@"C:\Temp\Проверка\Steam\steam.exe",steam));
        Assert(!Patch.Relevant(sample,@"C:\Temp\Проверка\Steam\steamapps\common\dota 2 beta\game\bin\win64\dota2.exe",steam));
        File.WriteAllText(part,"Steam");
        Assert(patch.Inspect(dir)==Status.Ready && Path.Combine(dir,patch.Shard)!=part);
        Assert(File.ReadAllText(part)=="Steam");File.Delete(part);
        int step=0;
        Block(()=>patch.Change(dir,Status.Ready,delegate{if(++step==6)throw new IOException("interrupted");}));
        Assert(patch.Inspect(dir)==Status.Ready && !File.Exists(info) && File.ReadAllBytes(addon).SequenceEqual(originalAddon));
        patch.Change(dir,Status.Ready,idle);
        Assert(File.ReadAllBytes(idx).SequenceEqual(File.ReadAllBytes(Path.Combine(args[0],"patched.vpk"))));
        Assert(File.ReadAllBytes(part).SequenceEqual(File.ReadAllBytes(Path.Combine(args[0],patch.Shard))));
        Assert(File.ReadAllBytes(bak).SequenceEqual(original));
        Assert(File.ReadAllText(addon).Contains("Кристалл") && !File.ReadAllBytes(addon).SequenceEqual(originalAddon));
        Block(()=>patch.Change(dir,Status.Ready,idle));
        patch.Change(dir,Status.Installed,idle);
        Assert(File.ReadAllBytes(idx).SequenceEqual(original)&&!File.Exists(info)&&!File.Exists(part));
        Assert(File.ReadAllBytes(addon).SequenceEqual(originalAddon));
        Console.WriteLine("PASS byte-exact reference install, rollback, collision, repeat and interrupted write");
        patch.Change(dir,Status.Ready,idle);
        File.AppendAllText(bak,"corrupt");
        Block(()=>patch.Change(dir,Status.Installed,idle));File.WriteAllBytes(bak,original);
        File.AppendAllText(idx,"Steam update");
        Block(()=>patch.Change(dir,Status.Installed,idle));
        Assert(File.Exists(part)&&File.Exists(bak));
        File.Copy(Path.Combine(args[0],"patched.vpk"),idx,true);
        File.Delete(part);patch.Change(dir,Status.Partial,idle);
        patch.Change(dir,Status.Ready,idle);
        File.WriteAllBytes(idx,original);
        Assert(patch.Inspect(dir)==Status.CleanUp);
        patch.Change(dir,Status.CleanUp,idle);
        Assert(File.ReadAllBytes(idx).SequenceEqual(original));
        var runtime=new Application();
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var app=new Program();
        string blocker=Patch.Blocker(dir);
        if(blocker==null) {
            using(File.Open(idx,FileMode.Open,FileAccess.Read,FileShare.Read)) {
                Block(()=>patch.Change(dir,Status.Ready));
                app.InspectFolder(dir);Finish(app);
                Assert(!((Button)app.Window.FindName("Action")).IsEnabled);
            }
            Press(app,"Refresh");Press(app,"Action");Press(app,"Refresh");
            Assert(patch.Inspect(dir)==Status.Ready);
            Press(app,"Action");Press(app,"Action");
            Assert(patch.Inspect(dir)==Status.Installed);
            Press(app,"Action");Press(app,"Action");
            Assert(File.ReadAllBytes(idx).SequenceEqual(original));
            Console.WriteLine("PASS WPF refresh, cancel, install and restore with real process and file lock guards");
        } else {
            app.InspectFolder(dir);Finish(app);
            Assert(!((Button)app.Window.FindName("Action")).IsEnabled);
            Console.WriteLine("PASS blocked installation while Steam or Dota is running");
        }
        patch.Change(dir,Status.Ready,idle);
        File.WriteAllBytes(idx,original);
        Assert(patch.Inspect(dir)==Status.CleanUp);
        patch.Change(dir,Status.CleanUp,idle);
        Assert(File.ReadAllBytes(addon).SequenceEqual(originalAddon));
        patch.Change(dir,Status.Ready,idle);
        File.WriteAllText(addon,"Steam replacement");
        Assert(patch.Inspect(dir)==Status.Partial);
        patch.Change(dir,Status.Partial,idle);
        Assert(File.ReadAllText(addon)=="Steam replacement");
        File.WriteAllText(addon,"\"lang\"\n{\n\"Language\" \"Russian\"\n\"Tokens\"\n{\n}\n}");
        File.WriteAllText(Path.Combine(resource,"addon_english.txt"),File.ReadAllText(addon).Replace("Russian","English"));
        UpdatedClient(patch,args[0],dir,idle);Directory.Delete(game,true);
        Console.WriteLine("PASS corrupt backup, changed index, missing shard and orphan recovery");
        var found=Program.Find();Console.WriteLine("Steam detection (read only): "+patch.Inspect(found));
        if(found!=null)Console.WriteLine("Actual path blocker: "+(Patch.Blocker(found)??"none"));
        Assert(app.Window.WindowStyle==WindowStyle.None);
        app.InspectFolder(Path.Combine(args[0],"reference"));Finish(app);
        foreach(Status state in Enum.GetValues(typeof(Status))) {
            app.Display(state,sample,null);Render(app,state.ToString(),args[1]);
        }
        app.Display(Status.Ready,sample,null);app.Confirm();Render(app,"Confirm",args[1]);
        app.Display(Status.Ready,sample,null,"Закройте Dota 2. Нажмите «Проверить».\n"+sample+@"\bin\win64\dota2.exe (PID 1234)");
        Assert(!((Button)app.Window.FindName("Action")).IsEnabled);
        Render(app,"Busy",args[1]);Render(app,"Compact",args[1],490,400);
        app.Display(Status.Ready,sample,"Не удалось открыть индекс для исключительного доступа. Закройте программы, работающие с файлами игры.");
        Render(app,"Error",args[1]);
        // Create the real native chrome without displaying or capturing the desktop.
        Assert(new System.Windows.Interop.WindowInteropHelper(app.Window).EnsureHandle()!=IntPtr.Zero);
        app.Window.Close();runtime.Shutdown();
        Console.WriteLine("PASS all WPF states rendered offscreen");
        if(blocker!=null) {
            Console.Error.WriteLine("Incomplete UI test. Close Steam and Dota to test the install and restore buttons.");
            return 2;
        }
        return 0;
    }
}
}
