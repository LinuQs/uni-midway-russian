using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Threading.Tasks;
using Microsoft.Win32;
using Forms=System.Windows.Forms;

[assembly:AssemblyTitle("Uni · Русификатор Мидвэя")]
[assembly:AssemblyProduct("Uni Midway")]
[assembly:AssemblyCompany("Uni")]
[assembly:AssemblyVersion("0.3.2.0")]
[assembly:AssemblyFileVersion("0.3.2.0")]
[assembly:AssemblyInformationalVersion("0.3.2-test")]
[assembly:System.Runtime.CompilerServices.InternalsVisibleTo("MidwayChecks")]

namespace UniMidway {
internal sealed class Program {
    internal readonly Window Window;
    readonly Patch patch=new Patch();
    string dir;
    bool busy, confirming;
    Status state;
    T Get<T>(string name) where T:class { return (T)Window.FindName(name); }
    static string Locate(string root) {
        foreach(string part in new[]{@"game\dota","dota",""}) {
            string path=Path.GetFullPath(Path.Combine(root,part));
            if(File.Exists(Path.Combine(path,Patch.Index))) return path;
        }
        return null;
    }
    internal static string Find() {
        string steam=Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam","SteamPath",null) as string;
        if(String.IsNullOrEmpty(steam)) return null;
        const string game=@"steamapps\common\dota 2 beta";
        string found=Locate(Path.Combine(steam,game));
        if(found!=null) return found;
        string file=Path.Combine(steam,@"steamapps\libraryfolders.vdf");
        if(File.Exists(file)) foreach(Match m in Regex.Matches(File.ReadAllText(file),"\"path\"\\s+\"([^\"]+)\"")) {
            found=Locate(Path.Combine(m.Groups[1].Value.Replace("\\\\","\\"),game));
            if(found!=null) return found;
        }
        return null;
    }
    internal Program() {
        using(var stream=Patch.Resource("window")) Window=(Window)XamlReader.Load(stream);
        var work=SystemParameters.WorkArea;
        double scale=Math.Min(1,Math.Min((work.Width-12)/Window.Width,(work.Height-12)/Window.Height));
        Window.Width=Math.Floor(Window.Width*scale); Window.Height=Math.Floor(Window.Height*scale);
        LoadImage("Art","art");
        LoadImage("OverlayIcon","overlay");
        Link("Telegram","https://t.me/unispotio");
        Link("Site","https://unispot.io/");
        Link("GitHub","https://github.com/LinuQs/uni-midway-russian");
        Link("Overlay","https://unispot.io/products/overlay");
        Get<TextBlock>("Build").Text="Русский перевод  ·  Клиент "+patch.Version;
        Get<TextBlock>("Version").Text="Тестовая версия "+Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
        Get<StackPanel>("DragArea").MouseLeftButtonDown+=(s,e)=>{
            if(e.LeftButton==System.Windows.Input.MouseButtonState.Pressed) Window.DragMove();
        };
        Get<Button>("Minimize").Click+=delegate{Window.WindowState=WindowState.Minimized;};
        Get<Button>("Close").Click+=delegate{Window.Close();};
        Window.Closing+=(s,e)=>{e.Cancel=busy;};
        Window.PreviewKeyDown+=(s,e)=>{
            if(e.Key==System.Windows.Input.Key.Escape && confirming){e.Handled=true;Run(false);}
        };
        Get<Button>("Browse").Click+=delegate {
            using(var picker=new Forms.FolderBrowserDialog{Description="Выберите папку dota 2 beta или game\\dota",ShowNewFolderButton=false,SelectedPath=dir??""}) {
                if(picker.ShowDialog(new Owner(Window))!=Forms.DialogResult.OK) return;
                dir=Locate(picker.SelectedPath)??picker.SelectedPath;
                Run(false);
            }
        };
        Get<Button>("Refresh").Click+=delegate {Run(false);};
        Get<Button>("Action").Click+=delegate {
            if(busy)return;
            if(!confirming) { Confirm(); return; }
            Run(true);
        };
    }
    void LoadImage(string name,string resource) {
        var image=new BitmapImage();
        using(var stream=Patch.Resource(resource)) {
            image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;
            image.StreamSource=stream;image.EndInit();image.Freeze();
        }
        Get<Image>(name).Source=image;
    }
    void Link(string name,string url) {
        var button=Get<Button>(name);
        button.ToolTip=url;
        button.Click+=delegate {
            try {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url){UseShellExecute=true});
            } catch(System.ComponentModel.Win32Exception) {
                MessageBox.Show(Window,"Откройте ссылку в браузере вручную.\n"+url,"Uni",MessageBoxButton.OK,MessageBoxImage.Information);
            }
        };
    }
    sealed class Owner:Forms.IWin32Window {
        public IntPtr Handle {get;private set;}
        public Owner(Window w){Handle=new System.Windows.Interop.WindowInteropHelper(w).Handle;}
    }
    void Notice(string title,string hint,string color) {
        Get<TextBlock>("State").Text=title;
        Get<TextBlock>("Hint").Text=hint;
        Get<StackPanel>("Notice").ToolTip=hint;
        Get<System.Windows.Shapes.Ellipse>("Dot").Fill=(Brush)new BrushConverter().ConvertFromString(color);
        if(SystemParameters.ClientAreaAnimation && Window.IsVisible)
            Get<StackPanel>("Notice").BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(.55,1,TimeSpan.FromMilliseconds(140)));
    }
    internal void Confirm() {
        confirming=true;
        bool install=state==Status.Ready;
        if(state==Status.Retire)Notice("Убрать прежнюю копию?","Uni перенесёт опознанные остатки прежней установки в отдельную папку рядом с игрой. Текущий индекс останется без изменений.","#F4CC79");
        else Notice(install?"Установить перевод?":"Вернуть оригинал?",
            install?"Uni сохранит исходный индекс, обновит pak01_dir.vpk и добавит "+patch.Shard+". Valve не подтверждала безопасность модификации. Перед обновлением игры верните оригинал.":
            "Uni проверит резервную копию, восстановит исходный индекс и уберёт свой архив перевода. Другие файлы игры останутся на месте.","#F4CC79");
        Get<Button>("Browse").IsEnabled=false;
        Get<Button>("Refresh").Content="Отмена";
        Get<Button>("Action").Content=install?"Подтвердить установку":state==Status.Retire?"Подтвердить перенос":"Подтвердить откат";
        Get<Button>("Refresh").Focus();
    }
    internal void Display(Status st,string folder,string problem,string blocker=null,bool restored=false) {
        state=st;confirming=false;
        Get<TextBlock>("Build").Text=patch.Version=="—"?"Русский перевод":"Русский перевод  ·  Клиент "+patch.Version;
        var path=Get<TextBlock>("Folder");
        path.Text=folder??"Выберите папку dota 2 beta";path.ToolTip=folder;
        string title,hint,button="Установить перевод",color="#F4CC79";bool enabled=false;
        switch(st) {
            case Status.Ready:
                title=restored?"Оригинал восстановлен":"Можно установить перевод";color="#8ED7AD";enabled=true;
                hint=restored?"Файлы перевода удалены. Можно запускать Dota 2.":
                    "Строк к установке: "+patch.Applied+". "+(patch.Changed>0?"Изменены или удалены в игре: "+patch.Changed+". ":"")+
                    (patch.Previous?"Прежний комплект Uni переместится в отдельную папку. Для отката сохраним текущий индекс.":"Uni сохранит копию текущего индекса. Для отката откройте программу и выберите «Вернуть оригинал».");break;
            case Status.Current: case Status.Retire:
                title="Нет подходящих строк для установки";
                hint="Все знакомые строки уже переведены в игре, изменились или удалены. Uni не будет менять индекс.";
                if(st==Status.Retire){enabled=true;button="Убрать старую копию";hint+=" Прежнюю копию можно перенести в отдельную папку.";}
                break;
            case Status.Installed:
                title="Перевод установлен";color="#8ED7AD";enabled=true;button="Вернуть оригинал";
                hint=patch.LegacyInstalled?"Установлен перевод 0.2.0. Чтобы обновить его, нажмите «Вернуть оригинал», а затем установите новый перевод.":"Можно закрыть русификатор и запустить игру на русском языке. Перед обновлением Dota 2 верните оригинал.";break;
            case Status.Partial: case Status.CleanUp:
                title="Завершите восстановление";button="Вернуть оригинал";enabled=true;
                hint="Uni проверит резервную копию и уберёт оставшиеся файлы перевода.";break;
            case Status.Missing:
                title="Игра не найдена";hint="Нажмите «Изменить» и выберите папку dota 2 beta в библиотеке Steam.";break;
            default:
                title="Файлы игры отличаются";
                hint=String.IsNullOrEmpty(patch.Detail)?"Проверьте файлы игры в Steam. Не заменяйте их старой копией вручную.":patch.Detail;break;
        }
        if(!String.IsNullOrEmpty(blocker) && enabled) {
            title=st==Status.Installed?"Пока нельзя вернуть оригинал":"Установка приостановлена";
            color="#F4CC79";hint=blocker;enabled=false;
        }
        if(!String.IsNullOrEmpty(problem)) {
            title="Не удалось завершить действие";hint=problem;color="#FFADAB";enabled=false;
            if(problem.Length>185)hint="Нажмите «Проверить» для повторной проверки. Подробности видны при наведении.\n"+problem;
        }
        Notice(title,hint,color);
        Get<Button>("Browse").IsEnabled=true;
        Get<Button>("Refresh").Content="Проверить";
        Get<Button>("Refresh").IsEnabled=true;
        Get<Button>("Action").Content=button;Get<Button>("Action").IsEnabled=enabled;
    }
    internal void InspectFolder(string folder) { dir=folder;Run(false); }
    internal bool Busy { get {return busy;} }
    async void Run(bool change) {
        if(busy)return;
        busy=true;confirming=false;var old=state;
        foreach(var key in new[]{"Browse","Refresh","Action"}) Get<Button>(key).IsEnabled=false;
        Get<Button>("Refresh").Content="Проверить";
        var progress=!change?"Проверяем файлы…":old==Status.Ready?"Устанавливаем перевод…":old==Status.Retire?"Переносим копию…":"Восстанавливаем оригинал…";
        Get<Button>("Action").Content=progress;
        Notice(progress,change?"Дождитесь завершения и пока не запускайте игру.":"Ищем Dota 2 и сверяем версию архива.","#A7BEFF");
        string error=null,blocker=null;Status next=Status.Missing;
        try {
            if(dir==null)dir=Find();
            if(change)await Task.Run(()=>patch.Change(dir,old));
        } catch(Exception ex){error=ex.Message;}
        try {
            next=await Task.Run(()=>patch.Inspect(dir));
            if(next!=Status.Missing && next!=Status.Conflict)blocker=await Task.Run(()=>Patch.Blocker(dir));
        } catch(Exception ex){error=ex.Message;next=Status.Conflict;}
        Display(next,dir,error,blocker,change && old!=Status.Ready);
        busy=false;
    }
    [STAThread] public static int Main() {
        try {var runtime=new Application();var app=new Program();app.Window.Loaded+=delegate{app.Run(false);};return runtime.Run(app.Window);}
        catch(Exception ex){MessageBox.Show(ex.GetBaseException().Message,"Uni · Не удалось открыть русификатор");return 1;}
    }
}
}
