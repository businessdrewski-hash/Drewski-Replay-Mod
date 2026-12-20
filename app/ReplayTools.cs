using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Drewski.Replay {
internal static class Paths {
    public static readonly string AppFolder = PreparePortableToolkit(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location));
    public static readonly string Root = Directory.Exists(Path.Combine(AppFolder,"Support")) ? Path.Combine(AppFolder,"Support") : AppFolder;
    public static readonly string Documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    internal static string PreparePortableToolkit(string binaryFolder) {
        var parent=Directory.GetParent(binaryFolder);
        if(parent==null || !Path.GetFileName(binaryFolder).Equals("current",StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(Path.Combine(parent.FullName,".portable")))return binaryFolder;
        var toolkit=parent.FullName;
        // Updates replace current. Promote toolkit assets before resolving any job or guide paths.
        foreach(var name in new[]{"docs","Support","viewer"}) {
            var source=Path.Combine(binaryFolder,name);
            if(Directory.Exists(source))MovePortableDirectory(source,Path.Combine(toolkit,name));
        }
        foreach(var name in new[]{"Start here.txt","LICENSE.md","Velopack.dll","Newtonsoft.Json.dll"}) {
            var source=Path.Combine(binaryFolder,name);
            if(!File.Exists(source))continue;
            File.Copy(source,Path.Combine(toolkit,name),true);
            if(!name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase))File.Delete(source);
        }
        return toolkit;
    }
    static void MovePortableDirectory(string source,string destination) {
        Directory.CreateDirectory(destination);
        foreach(var file in Directory.GetFiles(source)) {
            File.Copy(file,Path.Combine(destination,Path.GetFileName(file)),true);
            File.Delete(file);
        }
        foreach(var directory in Directory.GetDirectories(source))
            MovePortableDirectory(directory,Path.Combine(destination,Path.GetFileName(directory)));
        Directory.Delete(source);
    }
    public static string Game() {
        var paths = new List<string>();
        foreach (var view in new[] {RegistryView.Registry32, RegistryView.Registry64})
            using (var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
            using (var key = hive.OpenSubKey(@"SOFTWARE\Bohemia Interactive\Arma 3"))
                if (key != null) paths.Add(key.GetValue("MAIN") as string);
        paths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Steam\steamapps\common\Arma 3"));
        return paths.FirstOrDefault(p => !String.IsNullOrEmpty(p) && File.Exists(Path.Combine(p, "arma3_x64.exe"))) ?? "";
    }
    // CommandLineToArgvW quoting for ProcessStartInfo.Arguments on .NET Framework.
    public static string Quote(string value) {
        var s = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in value) {
            if (c == '\\') { slashes++; continue; }
            s.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        return s.Append('\\', slashes * 2).Append('"').ToString();
    }
    public static string Node() {
        var bundled = Path.Combine(Root, @"runtime\node.exe");
        if (File.Exists(bundled)) return bundled;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')) {
            var p = Path.Combine(dir.Trim('"'), "node.exe");
            if (Path.IsPathRooted(p) && File.Exists(p)) return p;
        }
        throw new InvalidOperationException("Install Node.js 22 or newer, or extract the full Windows toolkit ZIP.");
    }
}
internal sealed class Studio : Window {
    static SolidColorBrush Ink(string s) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(s)); b.Freeze(); return b; }
    static readonly Brush CanvasColor=Ink("#1C2225"), Rail=Ink("#151A1C"), Line=Ink("#354044"), Type=Ink("#E6ECEA"), Muted=Ink("#ADB9BA"), Mint=Ink("#98DFCA");
    readonly Grid shell = new Grid();
    readonly StackPanel nav = new StackPanel(), page = new StackPanel();
    readonly List<Button> navButtons = new List<Button>();
    readonly List<Button> actions = new List<Button>();
    readonly Dictionary<string, string> fields = new Dictionary<string, string>();
    readonly Dictionary<string, TextBox> editors = new Dictionary<string, TextBox>();
    readonly TextBlock status = new TextBlock();
    readonly TextBox log = new TextBox();
    readonly ConcurrentQueue<string> incoming = new ConcurrentQueue<string>();
    readonly Queue<string> lines = new Queue<string>();
    readonly DispatcherTimer drain = new DispatcherTimer();
    readonly Button toggleLog = new Button();
    readonly ProgressBar progress = new ProgressBar();
    readonly TextBlock updateStatus = new TextBlock();
    readonly TextBlock releaseNotes = new TextBlock();
    readonly Hyperlink releaseNotesLink = new Hyperlink(new Run("release notes"));
    readonly Button updateAction = new Button();
    AppUpdates updates;
    ScrollViewer contentScroll;
    bool running, showLog;
    string sourceWarning="";
    int current, destination, guideTopic;
    public Studio() {
        Title="Drewski Replay Tools"; Width=980; Height=735; MinWidth=705; MinHeight=555;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        FontFamily=new FontFamily("Segoe UI"); FontSize=14; Background=CanvasColor; Foreground=Type;
        using (var s=Assembly.GetExecutingAssembly().GetManifestResourceStream("theme.xaml")) Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(s));
        string game=Paths.Game();
        fields["game"]=game; fields["mission"]=""; fields["input"]=""; fields["round"]="";
        fields["bank"]=""; fields["finished"]=""; fields["custom"]=Path.Combine(Paths.Documents,"Drewski Replays");
        fields["server"]=game; fields["packDest"]=game.Length>0 ? Path.Combine(game,"MPMissions") : fields["custom"];
        destination=game.Length>0 ? 1 : 0;
        shell.Background=CanvasColor; SetLayout(); Page(0);
        drain.Interval=TimeSpan.FromMilliseconds(150); drain.Tick+=delegate { FlushLog(); }; drain.Start();
        Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e) {
            if (running) { e.Cancel=true; State("Wait for the active file operation to finish before closing.",true); }
        };
        Closed+=delegate {drain.Stop();if(updates!=null)updates.Dispose();};
    }
    static TextBlock Text(string s,double size,Brush color,bool bold=false) {
        return new TextBlock {Text=s,FontSize=size,Foreground=color,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap};
    }
    static void Space(Panel p,double h) { p.Children.Add(new Border { Height=h }); }
    Button Btn(string label,Action action,bool primary=false) {
        var b=new Button {Content=label,HorizontalContentAlignment=HorizontalAlignment.Center};
        if(primary){b.Background=Mint;b.Foreground=Ink("#11231D");b.BorderBrush=Mint;b.FontWeight=FontWeights.SemiBold;}
        b.Click+=delegate {try {action();} catch(Exception e){State(e.GetBaseException().Message,true);}};
        return b;
    }
    void SetLayout() {
        shell.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(184)});
        shell.ColumnDefinitions.Add(new ColumnDefinition());
        shell.RowDefinitions.Add(new RowDefinition()); shell.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
        var side=new DockPanel {Background=Rail,LastChildFill=true};
        var brand=new StackPanel {Margin=new Thickness(18,25,10,25)};
        brand.Children.Add(Text("DREWSKI",18,Type,true)); brand.Children.Add(Text("Replay Tools",14,Muted));
        DockPanel.SetDock(brand,Dock.Top); side.Children.Add(brand);
        var guide=Btn("Help & guides",delegate{Page(3);}); guide.Margin=new Thickness(12,8,12,14);
        DockPanel.SetDock(guide,Dock.Bottom); side.Children.Add(guide);
        var updatePanel=new StackPanel {Margin=new Thickness(12,8,12,0)};
        updatePanel.Children.Add(new Border {Height=1,Background=Line,Margin=new Thickness(0,0,0,10)});
        updateStatus.Text="Install the app to enable updates.";updateStatus.FontSize=12;
        updateStatus.Foreground=Muted;updateStatus.TextWrapping=TextWrapping.Wrap;updateStatus.Margin=new Thickness(0,0,0,7);
        updatePanel.Children.Add(updateStatus);
        releaseNotes.FontSize=12;releaseNotes.Margin=new Thickness(0,0,0,7);releaseNotes.Visibility=Visibility.Collapsed;
        releaseNotesLink.Foreground=Mint;
        releaseNotesLink.RequestNavigate+=delegate(object sender,RequestNavigateEventArgs e) {
            e.Handled=true;
            try {Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) {UseShellExecute=true});}
            catch(Exception error) {State("Could not open release notes: "+error.GetBaseException().Message,true);}
        };
        releaseNotes.Inlines.Add(releaseNotesLink);updatePanel.Children.Add(releaseNotes);
        updateAction.Padding=new Thickness(8,7,8,7);updateAction.Visibility=Visibility.Collapsed;
        updateAction.Click+=async delegate {if(updates!=null)await updates.ActAsync();};
        updatePanel.Children.Add(updateAction);
        DockPanel.SetDock(updatePanel,Dock.Bottom);side.Children.Add(updatePanel);side.Children.Add(nav);
        Grid.SetRowSpan(side,2); shell.Children.Add(side);
        foreach(string label in new[]{"Mission recorder","Replay converter","Viewer setup"}){
            int index=navButtons.Count;
            var b=Btn(label,delegate{Page(index);}); b.HorizontalContentAlignment=HorizontalAlignment.Left;
            b.Margin=new Thickness(9,2,9,2); b.Padding=new Thickness(12,9,9,9); navButtons.Add(b);nav.Children.Add(b);
        }
        contentScroll=new ScrollViewer {Content=page,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        page.Margin=new Thickness(31,23,31,24); Grid.SetColumn(contentScroll,1);shell.Children.Add(contentScroll);
        var foot=new StackPanel {Background=Rail};
        foot.Children.Add(new Border {Height=1,Background=Line});
        var row=new DockPanel {Margin=new Thickness(14,8,14,8)};
        toggleLog.Content="Show log";toggleLog.Padding=new Thickness(9,4,9,4);toggleLog.MinHeight=27;
        toggleLog.Click+=delegate{SetLog(!showLog);}; DockPanel.SetDock(toggleLog,Dock.Right); row.Children.Add(toggleLog);
        progress.Width=44;progress.Height=4;progress.VerticalAlignment=VerticalAlignment.Center;progress.Foreground=Mint;progress.Visibility=Visibility.Collapsed;
        progress.Margin=new Thickness(0,0,9,0); DockPanel.SetDock(progress,Dock.Left);row.Children.Add(progress);
        status.Foreground=Muted;status.TextWrapping=TextWrapping.Wrap;status.VerticalAlignment=VerticalAlignment.Center;status.Margin=new Thickness(0,0,8,0);status.Text="Ready";
        row.Children.Add(status);foot.Children.Add(row);
        log.IsReadOnly=true;log.FontFamily=new FontFamily("Consolas");log.FontSize=12;log.Height=104;
        log.TextWrapping=TextWrapping.Wrap;log.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;log.Visibility=Visibility.Collapsed;
        log.VerticalContentAlignment=VerticalAlignment.Top;foot.Children.Add(log);
        Grid.SetRow(foot,1);Grid.SetColumn(foot,1);shell.Children.Add(foot);Content=shell;
    }
    void Header(string title,string sub) {
        page.Children.Add(Text(title,27,Type,true));Space(page,5);page.Children.Add(Text(sub,14,Muted));Space(page,20);
    }
    void Label(string name) {page.Children.Add(Text(name,14,Type,true));Space(page,5);}
    void Note(string info) {Space(page,4);page.Children.Add(Text(info,12.5,Muted));}
    void Rule(){Space(page,16);page.Children.Add(new Border{Height=1,Background=Line});Space(page,14);}
    void SetField(string key,string value){ fields[key]=value;TextBox box;if(editors.TryGetValue(key,out box))box.Text=value; }
    TextBox Entry(string key,string label,string filter,bool folder=false,string hint=null){
        Label(label);
        var row=new DockPanel();var box=new TextBox {Text=fields[key],AllowDrop=true}; editors[key]=box;
        AutomationProperties.SetName(box,label);box.TextChanged+=delegate{fields[key]=box.Text.Trim();};
        if(filter!=null || folder){var b=Btn("Browse…",delegate{
            if(folder){using(var dlg=new Forms.FolderBrowserDialog {Description=label,SelectedPath=Directory.Exists(fields[key])?fields[key]:Paths.Documents}){
                if(dlg.ShowDialog()==Forms.DialogResult.OK)SetField(key,dlg.SelectedPath);}}
            else {var dlg=new OpenFileDialog {Title=label,Filter=filter,CheckFileExists=true};
                string initial=key=="input"?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Arma 3"):Paths.Documents;
                if(File.Exists(fields[key]))initial=Path.GetDirectoryName(fields[key]);
                if(Directory.Exists(initial))dlg.InitialDirectory=initial;
                if(dlg.ShowDialog(this)==true)SetField(key,dlg.FileName);}
        }); b.Margin=new Thickness(7,0,0,0);DockPanel.SetDock(b,Dock.Right);row.Children.Add(b);}
        box.PreviewDragOver+=delegate(object s,DragEventArgs e){e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;};
        box.PreviewDrop+=delegate(object s,DragEventArgs e){var f=e.Data.GetData(DataFormats.FileDrop) as string[];if(f!=null && f.Length==1)SetField(key,f[0]);e.Handled=true;};
        row.Children.Add(box);page.Children.Add(row);if(hint!=null)Note(hint);Space(page,10);return box;
    }
    void Buttons(params Button[] buttons){var wrap=new WrapPanel();foreach(var b in buttons){b.Margin=new Thickness(0,0,7,4);wrap.Children.Add(b);}page.Children.Add(wrap);}
    Button JobButton(string label,Action a,bool primary=false){var b=Btn(label,a,primary);b.IsEnabled=!running;actions.Add(b);return b;}
    void SelectStyle(Button b,bool selected){b.Background=selected?Ink("#263F39"):Rail;b.BorderBrush=selected?Ink("#4D8174"):Rail;b.Foreground=selected?Mint:Muted;}
    public void Page(int index) {
        current=index;page.Children.Clear();editors.Clear();actions.Clear();
        for(int i=0;i<navButtons.Count;i++)SelectStyle(navButtons[i],i==index);
        if(index==0)Recorder();if(index==1)Converter();if(index==2)Viewer();if(index==3)Help();
        contentScroll.ScrollToTop();
    }
    string Mission(){var p=fields["mission"];if(File.Exists(p)&&Path.GetFileName(p).Equals("mission.sqm",StringComparison.OrdinalIgnoreCase))return Path.GetDirectoryName(Path.GetFullPath(p));
        if(!Directory.Exists(p)||!File.Exists(Path.Combine(p,"mission.sqm")))throw new IOException("Choose mission.sqm inside the editable mission folder.");return Path.GetFullPath(p);}
    void Recorder(){
        Header("Mission recorder","Add recording to an editable Arma 3 mission.");
        Entry("mission","Mission source","Eden mission (mission.sqm)|mission.sqm",false,"In Eden, use Scenario → Open Scenario Folder. You can also drop that folder here.");
        Buttons(JobButton("Install recorder",delegate{StartPs("Installing recorder", @"recorder\Install-Recorder.ps1",null,"Recorder installed. Export the mission below to use it on a server.","-MissionPath",Mission());},true),
                JobButton("Check mission",delegate{StartPs("Checking mission",@"recorder\Install-Recorder.ps1",null,"Mission check finished. Open the log for details.","-MissionPath",Mission(),"-CheckOnly");}));
        Rule();
        Label("Server deployment");Note("Install the recorder and build the server PBO in one step. Choose MPMissions on the server, or a local folder for upload.");Space(page,9);
        Entry("packDest","Mission PBO destination",null,true);
        Buttons(JobButton("Install and export PBO",delegate{
            string d=FolderValue("packDest");StartNode("Preparing server mission",d,"Server mission exported.",@"scripts\mission-files.cjs","prepare",Mission(),d);
        }),Btn("Open folder",delegate{OpenFolder(fields["packDest"]);}));
    }
    string FolderValue(string key){if(String.IsNullOrWhiteSpace(fields[key])||!Path.IsPathRooted(fields[key]))throw new IOException("Choose an absolute destination folder.");return Path.GetFullPath(fields[key]);}
    string OutputDir(){
        if(destination==0)return FolderValue("custom");
        var game=fields["game"];if(!File.Exists(Path.Combine(game,"arma3_x64.exe")) && !File.Exists(Path.Combine(game,"arma3server_x64.exe")))
            throw new IOException("Select the Arma 3 installation below, or choose Custom folder.");
        return Path.Combine(game,destination==1?"Missions":"MPMissions");
    }
    void OutputPicker(){
        Label("Export destination");var choices=new List<Button>();foreach(var item in new[]{"Custom folder","Singleplayer","Multiplayer"}){
            int n=choices.Count;var b=Btn(item,delegate{destination=n; Page(current);});SelectStyle(b,n==destination);choices.Add(b);
        }Buttons(choices.ToArray());
        if(destination==0)Entry("custom","Output folder",null,true);
        else {try{Note(OutputDir());}catch(IOException){Note("Choose the game folder below.");}Space(page,9);}
    }
    bool advanced;
    void Converter(){
        Header("Replay converter","Turn a recording into a playable mission PBO.");
        Entry("input","Recording","Recordings and prepared missions|*.rpt;*.rpt.gz;*.aar.gz;*.brl;*.pbo|All files|*.*",false,"Use the server’s RPT for multiplayer. Local games use the RPT from the PC that played the mission.");
        OutputPicker();
        if(destination!=0 || advanced || fields["game"].Length==0)Entry("game","Arma 3 installation",null,true);
        var exp=Btn(advanced?"Hide options":"Round and legacy options",delegate{advanced=!advanced;Page(1);});
        Buttons(exp);
        if(advanced){Space(page,5);Entry("round","Round number",null,false,"Leave empty to export every recorded round. Numbering starts at 1.");
            Entry("bank","Original animation bank folder",null,true,"Only needed when repacking a legacy 3.6.5 PBO whose banks are stored separately.");}
        Space(page,8);
        Buttons(JobButton("Convert and export",delegate{
            string input=fields["input"];if(!File.Exists(input))throw new IOException("Choose a recording file to convert.");
            int session=0;if(fields["round"].Length>0 && (!int.TryParse(fields["round"],out session)||session<1))throw new ArgumentException("Enter a round number of 1 or higher, or leave it empty for all rounds.");
            string d=OutputDir();var args=new List<string>{"-InputPath",Path.GetFullPath(input),"-OutputDirectory",d,"-Session",session.ToString()};
            if(fields["game"].Length>0)args.AddRange(new[]{"-GameDirectory",fields["game"]});
            if(fields["bank"].Length>0 && input.EndsWith(".pbo",StringComparison.OrdinalIgnoreCase))args.AddRange(new[]{"-BankDirectory",fields["bank"]});
            StartPs("Converting recording",@"producer\Convert-Replay.ps1",d,"Conversion finished.",args.ToArray());
        },true),Btn("Open export folder",delegate{OpenFolder(OutputDir());}));
    }
    void Viewer(){
        Header("Viewer setup","Watch a finished replay using your usual Arma profile.");
        Label("Enable the replay mod");Note("In Arma 3 Launcher, choose Mods → Local mod and select @DrewskiReplayMod from this folder. Load the terrain and gameplay preset used for the recording.");Space(page,7);
        Buttons(Btn("Open mod location",delegate{OpenFolder(Path.Combine(Paths.AppFolder,"viewer"));}));
        Rule();
        Entry("finished","Finished replay","Drewski replay mission|*.pbo");
        OutputPicker();if(destination!=0)Entry("game","Arma 3 installation",null,true);
        Buttons(JobButton("Install replay",delegate{string file=fields["finished"];if(!File.Exists(file))throw new IOException("Choose the finished replay .pbo.");
            string d=OutputDir();StartNode("Installing replay",d,"Replay installed.",@"scripts\mission-files.cjs","install",Path.GetFullPath(file),d);
        },true),Btn("Open destination",delegate{OpenFolder(OutputDir());}));
        Rule();Label("Dedicated server");Note("Copy the signed viewer mod and its public key to a local or mapped server installation. Enable @DrewskiReplayMod in the server’s regular mod list, then restart it between sessions.");Space(page,9);
        Entry("server","Server installation",null,true);
        Buttons(JobButton("Copy mod and key",delegate{StartPs("Copying server files",@"scripts\Install-Viewer.ps1",null,"Server files are in place. Enable the mod before starting the server.","-ServerDirectory",FolderValue("server"));}));
    }
    void Help(){
        Header("Help & guides","Choose the stage you’re working on.");var labels=new[]{"Record a mission","Convert a log","Watch a replay","Troubleshooting"};var bs=new List<Button>();
        for(int i=0;i<labels.Length;i++){int n=i;var b=Btn(labels[n],delegate{guideTopic=n;Page(3);});SelectStyle(b,i==guideTopic);bs.Add(b);}Buttons(bs.ToArray());Rule();
        string[][] steps={
          new[]{"Open the editable mission","In Eden, use Scenario → Open Scenario Folder. In Mission recorder, browse to mission.sqm and choose Install recorder. The installer reports its backup location.","Deploy to the server","Install and export PBO writes a multiplayer mission with the recorder included. Place it in the server’s MPMissions folder and select it for the next round. For singleplayer, start the edited mission in Eden.","Keep the recording","Keep the complete host or dedicated-server RPT after the round. A dedicated server’s -profiles option controls where its logs are written. A server started with -noLogs cannot produce an RPT recording."},
          new[]{"Choose the source","Open Replay converter and select the recording. A server RPT can contain more than one round. All rounds are selected by default.","Choose where to put it","Singleplayer uses the game’s Missions folder. Multiplayer uses MPMissions. Custom folder works for sharing, mapped drives and servers using -mpmissions.","Convert","Choose Convert and export. Keep the toolkit open until it finishes. Read the log for per-round results. Send the completed mission.Terrain.pbo with the original mod preset."},
          new[]{"Load the right mods","Enable @DrewskiReplayMod once in Arma 3 Launcher. Use the same terrain, units, weapons and animation mods as the recording. A recording made in vanilla still uses the replay mod for playback.","Install the mission","Open Viewer setup, select the finished PBO, choose Singleplayer, then Install replay. Launch Arma and open Singleplayer → Scenarios.","Watch on a dedicated server","The current replay mission has one spectator slot. Enable the same mods on the host and client, install the public key on the server, and select the replay from MPMissions."},
          new[]{"No recordings found","Select the RPT from the machine hosting the mission. Check that the deployed mission includes the recorder and that log output is enabled. An ordinary game RPT has no replay samples.","Mission needs DRPortableDirect","Enable the included viewer on the client and host, then restart Arma. Check the original terrain and gameplay preset if other addon names appear.","Install refused or access denied","Use the editable source for recorder installation. If a destination file already exists with different contents, choose a new output directory or move your old copy. A writable custom export folder works when the game installation is protected."}};
        string[] t=steps[guideTopic];for(int i=0;i<t.Length;i+=2){Label(t[i]);page.Children.Add(Text(t[i+1],14,Muted));Space(page,16);}
    }
    void SetLog(bool value){showLog=value;log.Visibility=value?Visibility.Visible:Visibility.Collapsed;toggleLog.Content=value?"Hide log":"Show log";if(value)log.ScrollToEnd();}
    void State(string message,bool error=false){status.Text=message;status.Foreground=error?Ink("#E9B297"):Muted;}
    public void EnableUpdates() {
        Loaded+=async delegate {
            if(updates!=null)return;
            try {
                updates=AppUpdates.Create(delegate{return running;},RefreshUpdates,delegate(string message){incoming.Enqueue(message);});
                await updates.StartAsync();
            } catch(Exception e) {
                updateStatus.Text="Could not initialize updates. See the log.";
                updateStatus.Foreground=Ink("#E9B297");incoming.Enqueue(e.GetBaseException().Message);
            }
        };
    }
    void RefreshUpdates() {
        updateStatus.Text=updates.Status;updateStatus.Foreground=updates.HasError?Ink("#E9B297"):Muted;
        updateAction.Content=updates.ButtonText;updateAction.IsEnabled=updates.CanAct;
        updateAction.Visibility=updates.IsInstalled?Visibility.Visible:Visibility.Collapsed;
        releaseNotesLink.NavigateUri=updates.ReleaseNotesUrl;
        releaseNotes.Visibility=releaseNotesLink.NavigateUri!=null?Visibility.Visible:Visibility.Collapsed;
    }
    static void OpenFolder(string p){if(!Directory.Exists(p))throw new DirectoryNotFoundException("This folder does not exist yet. Browse to an existing folder or run the export first.");Process.Start("explorer.exe",Paths.Quote(Path.GetFullPath(p)));}
    void StartPs(string name,string script,string dest,string success,params string[] args){
        string ps=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),@"WindowsPowerShell\v1.0\powershell.exe");
        string entry=Path.Combine(Paths.Root,script);if(!File.Exists(entry))throw new FileNotFoundException("Missing toolkit file. Extract the complete ZIP.",entry);
        Run(name,ps,new[]{"-NoLogo","-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",entry}.Concat(args),dest,success);
    }
    void StartNode(string name,string dest,string success,string script,params string[] args){Run(name,Paths.Node(),new[]{Path.Combine(Paths.Root,script)}.Concat(args),dest,success);}
    void FlushLog(){
        string line;bool dirty=false;while(incoming.TryDequeue(out line)){dirty=true;if(line.StartsWith("SOURCE_QUALITY_WARNING",StringComparison.Ordinal))sourceWarning="Exported with recording gaps or an incomplete session. Read the verification report beside the PBO.";if(lines.Count==220)lines.Dequeue();lines.Enqueue(line.Length>1600?line.Substring(0,1600)+"…":line);}
        if(dirty){log.Text=String.Join(Environment.NewLine,lines);log.ScrollToEnd();}
    }
    void Run(string name,string exe,IEnumerable<string> arguments,string dest,string success){
        if(running) return;
        var info=new ProcessStartInfo(exe,String.Join(" ",arguments.Select(Paths.Quote))) {UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true,WorkingDirectory=Paths.Root};
        var runtime=Path.Combine(Paths.Root,"runtime");if(File.Exists(Path.Combine(runtime,"node.exe")))info.EnvironmentVariables["PATH"]=runtime+";"+info.EnvironmentVariables["PATH"];
        var p=new Process {StartInfo=info};
        DataReceivedEventHandler onLine=delegate(object sender,DataReceivedEventArgs e){if(!String.IsNullOrWhiteSpace(e.Data))incoming.Enqueue(e.Data);};
        p.OutputDataReceived+=onLine;p.ErrorDataReceived+=onLine;
        try{p.Start();}catch{p.Dispose();throw;}
        running=true;sourceWarning="";foreach(var b in actions)b.IsEnabled=false;lines.Clear();log.Clear(); incoming.Enqueue(name);
        if(updates!=null)updates.Refresh();
        SetLog(true);State(name+"…");progress.Visibility=Visibility.Visible;progress.IsIndeterminate=true;
        p.BeginOutputReadLine();p.BeginErrorReadLine();
        Task.Run(delegate{
            int code;try {p.WaitForExit();code=p.ExitCode;}catch(Exception e){incoming.Enqueue(e.Message);code=1;}finally{p.Dispose();}
            Dispatcher.BeginInvoke(new Action(delegate{
                FlushLog();running=false;progress.IsIndeterminate=false;progress.Visibility=Visibility.Collapsed;foreach(var b in actions)b.IsEnabled=true;
                if(updates!=null)updates.Refresh();
                if(code!=0) State(name+" failed. See the job log.",true);
                else if(sourceWarning.Length>0) State(sourceWarning,true);
                else State(success+(dest==null?"":"  "+dest));
            }));
        });
    }
    public void Preview(string dir){
        Directory.CreateDirectory(dir);
        for(int n=0;n<4;n++){Page(n);shell.Measure(new Size(960,670));shell.Arrange(new Rect(0,0,960,670));shell.UpdateLayout();
            var bitmap=new RenderTargetBitmap(960,670,96,96,PixelFormats.Pbgra32);bitmap.Render(shell);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
            using(var file=File.Create(Path.Combine(dir,new[]{"recorder","converter","viewer","help"}[n]+".png")))png.Save(file);}
    }
}
internal static class Program {
    [STAThread] public static int Main(string[] args) {
        Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        try{var app=new Application();var studio=new Studio();
            if(args.Length==2 && args[0]=="--preview"){studio.Preview(args[1]);return 0;}
            studio.EnableUpdates();
            return app.Run(studio);
        }catch(Exception e){if(args.Length==0)MessageBox.Show(e.GetBaseException().Message,"Drewski Replay Tools");else Console.Error.WriteLine(e);return 1;}
    }
}
}
