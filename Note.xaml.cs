using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Text.Json;
using Microsoft.Win32;

namespace DingNoteDesk;
public partial class Note : Window
{
    static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DingNoteDeskPortable");
    static readonly string Config=Path.Combine(Home,"position.json");
    const string Startup=@"Software\Microsoft\Windows\CurrentVersion\Run";
    const string StartupName="DingNoteDeskPortable";
    static readonly Brush Blue=ColorOf("#135DBF"),Pale=ColorOf("#E2EDFF"),Ink=ColorOf("#1D334F"),Muted=ColorOf("#526C87");
    static Brush ColorOf(string s)=>(Brush)new BrushConverter().ConvertFromString(s)!;
    static readonly string Preference=Path.Combine(Home,"account.sha256");
    Sync sync=null!;
    bool connecting;
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(30)};
    readonly Dictionary<bool,List<Todo>> sets=new(){{true,new()},{false,new()}};
    readonly HashSet<bool> loaded=new();
    bool done,busy,folded,toggle,editing;
    Todo? selected;
    double full=512;
    record Position(double X,double Y,double W,double H,bool Pin);
    [STAThread]
    public static void Main(){
        using var guard=new Mutex(true,@"Local\DingNoteDeskPortable_1",out bool owner);
        if(!owner) {
            if(EventWaitHandle.TryOpenExisting(@"Local\DingNoteDeskPortable_show_1",out var show)){
                using(show)show.Set();
            }
            return;
        }
        using var signal=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\DingNoteDeskPortable_show_1");
        var app=new Application();
        try {
            var w=new Note();
            var watch=ThreadPool.RegisterWaitForSingleObject(signal,(_,__)=>w.Dispatcher.BeginInvoke(()=>{w.ShowNote();}),null,-1,false);
            app.Run(w);watch.Unregister(null);
        } catch(Exception e) {MessageBox.Show("启动失败，请检查安装目录中的账号绑定和 .NET 桌面环境。\n"+e.GetType().Name,"钉钉待办便签");}
    }
    public Note(){
        InitializeComponent();
        StateChanged+=(_,_)=>UpdateSizeButton();
        UpdateSizeButton();
        var area=SystemParameters.WorkArea;
        Left=area.Right-Width-18;Top=area.Top+48;
        try {
            if(File.Exists(Config) && JsonSerializer.Deserialize<Position>(File.ReadAllText(Config)) is Position pos){
                Width=Math.Clamp(pos.W,MinWidth,900);Height=Math.Clamp(pos.H,MinHeight,SystemParameters.VirtualScreenHeight);
                Left=pos.X;Top=pos.Y;Topmost=pos.Pin;
                if(Left+Width<SystemParameters.VirtualScreenLeft+70 || Left>SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth-70 || Top<SystemParameters.VirtualScreenTop || Top>SystemParameters.VirtualScreenTop+SystemParameters.VirtualScreenHeight-50){
                    Left=area.Right-Width-18; Top=area.Top+48;
                }
            }
        }catch{}
        SetPin();
        try{using var key=Registry.CurrentUser.OpenSubKey(Startup);AutoStart.IsChecked=key?.GetValue(StartupName)!=null;}catch{}
        PaintTabs();
        Loaded+=async (_,_)=>{if(File.Exists(Preference))await ListProfiles(true,false);};
        timer.Tick+=async (_,_)=>{if(!busy&&!editing)await Pull();};
        PreviewKeyDown+=(_,e)=>{
            if(e.Key!=Key.Escape)return;
            if(e.IsRepeat){e.Handled=true;return;}
            if(WindowState==WindowState.Maximized){RestoreNote();e.Handled=true;return;}
            if(editing&&!folded){if(DetailPane.IsVisible)CloseDetails(this,e);else Cancel(this,e);e.Handled=true;}
        };
        SetupTray();SetupCache();
        Closed+=(_,_)=>ClosePictureBrowser();
        Closing+=(_,e)=>{
            if(writing){e.Cancel=true;return;}
            if(!exiting){e.Cancel=true;HideNote(this,new RoutedEventArgs());return;}
            if(WindowState!=WindowState.Normal)return;
            try{ Directory.CreateDirectory(Home);File.WriteAllText(Config,JsonSerializer.Serialize(new Position(Left,Top,Width,folded?full:Height,Topmost))); }catch{}
        };
    }
    bool writing;
    void SetPin(){Pin.Foreground=Topmost?Blue:Muted;Pin.Content=Topmost?"\uE718":"\uE77A";Pin.ToolTip=Topmost?"取消置顶":"置顶";}
    void PinClick(object s,RoutedEventArgs e){Topmost=!Topmost;SetPin();}
    void UpdateSizeButton(){
        bool max=WindowState==WindowState.Maximized;
        WindowBorder.Padding=max?new Thickness(8):new Thickness(0);
        SizeIcon.Text=max?"\uE923":"\uE922";
        RestoreText.Visibility=max?Visibility.Visible:Visibility.Collapsed;
        ToggleSize.ToolTip=max?"还原小窗 (Esc)":"最大化";
        System.Windows.Automation.AutomationProperties.SetName(ToggleSize,max?"还原小窗":"最大化");
    }
    void RestoreNote(){
        WindowState=WindowState.Normal;
        UpdateSizeButton();
    }
    void ToggleSizeClick(object s,RoutedEventArgs e){
        if(WindowState==WindowState.Maximized){RestoreNote();return;}
        if(folded)FoldClick(s,e);
        WindowState=WindowState.Maximized;
    }
    void ResetSize(object s,RoutedEventArgs e){
        RestoreNote();
        if(folded)FoldClick(s,e);
        Width=358;Height=524;
        var area=SystemParameters.WorkArea;
        Left=area.Right-Width-18;Top=area.Top+48;
    }
    void Drag(object s,MouseButtonEventArgs e){
        if(e.ClickCount==2){
            if(WindowState==WindowState.Maximized)RestoreNote();
            else FoldClick(s,e);
            e.Handled=true;
        }
        else if(e.LeftButton==MouseButtonState.Pressed)DragMove();
    }
    void FoldClick(object s,RoutedEventArgs e){
        if(WindowState==WindowState.Maximized){RestoreNote();UpdateLayout();}
        if(folded){MinHeight=275;MaxHeight=double.PositiveInfinity; Height=full; Body.Visibility=sync==null?Visibility.Collapsed:Visibility.Visible;Welcome.Visibility=sync==null?Visibility.Visible:Visibility.Collapsed;Fold.Content="\uE70E";Fold.ToolTip="收起";}
        else {full=ActualHeight;Body.Visibility=Welcome.Visibility=Visibility.Collapsed;MinHeight=48;Height=48;MaxHeight=48;Fold.Content="\uE70D";Fold.ToolTip="展开";}
        folded=!folded;
    }
    void ShowOptions(object s,RoutedEventArgs e){Options.ContextMenu.PlacementTarget=Options; Options.ContextMenu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;Options.ContextMenu.IsOpen=true;}
    void SetStartup(object s,RoutedEventArgs e){
        try {using var key=Registry.CurrentUser.CreateSubKey(Startup);
            if(AutoStart.IsChecked)key.SetValue(StartupName,"\""+Environment.ProcessPath+"\"");
            else key.DeleteValue(StartupName,false);
        }
        catch{AutoStart.IsChecked=!AutoStart.IsChecked;MessageBox.Show(this,"无法更改启动设置");}
    }
    void Minimize(object s,RoutedEventArgs e)=>WindowState=WindowState.Minimized;
    void PictureSignIn(object s,RoutedEventArgs e){
        if(sync==null||connecting||busy||writing){Tell("请先连接钉钉账号");return;}
        try{
            if(LoginForPictures() && showing!=null)RefreshPictures();
        }catch{MessageBox.Show(this,"无法打开钉钉图片服务，请检查 WebView2。","钉钉待办");}
    }
    void OpenReleases(object s,RoutedEventArgs e){
        try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://github.com/aaajdh172737373/DingNoteDesk/releases/latest"){UseShellExecute=true});}
        catch{MessageBox.Show(this,"无法打开 GitHub，请检查默认浏览器。","下载最新版");}
    }
    void ExitApp(object s,RoutedEventArgs e)=>QuitNow();
    void SignIn(object s,RoutedEventArgs e){
        if(busy||editing||connecting)return;
        timer.Stop();
        if(folded)FoldClick(this,e);
        if(sync!=null){
            try{if(File.Exists(Preference))File.Delete(Preference);}catch{MessageBox.Show(this,"未能取消自动连接，请检查本机设置。");}
        }
        ClosePictureBrowser();
        sync=null!;Rows.Children.Clear();loaded.Clear();sets[true].Clear();sets[false].Clear();done=false;PaintTabs();
        Edit.Clear();Old.Text="";selected=null;
        Accounts.ItemsSource=null;Picker.Visibility=Visibility.Collapsed;Remember.IsChecked=false;
        WelcomeStatus.Text="选择本机账号，或重新登录钉钉。";
        Body.Visibility=Visibility.Collapsed;Welcome.Visibility=Visibility.Visible;
    }
    void WelcomeText(string text,bool error=false){
        WelcomeStatus.Text=text;WelcomeStatus.Foreground=error?ColorOf("#A64025"):Muted;
    }
    async void BrowserLogin(object s,RoutedEventArgs e)=>await ListProfiles(false,true);
    async void ExternalLogin(object s,RoutedEventArgs e)=>await ListProfiles(false,true,true);
    async void ChooseAccount(object s,RoutedEventArgs e)=>await ListProfiles(false,false);
    async Task ListProfiles(bool auto,bool login,bool external=false){
        if(connecting)return;
        WelcomeActions.IsEnabled=false;connecting=true;Picker.Visibility=Visibility.Collapsed;
        Identity? found=null;
        try {
            string? fresh=null;
            if(login){
                WelcomeText("请在钉钉官方页面完成授权…");
                if(external)await Sync.Login();else fresh=await AccountLogin();
            }
            WelcomeText("正在读取本机账号…");
            var all=await Sync.Profiles();
            if(all.Count==0){WelcomeText("没有已授权账号，请先登录钉钉。",true);return;}
            Accounts.ItemsSource=all;
            Accounts.SelectedIndex=fresh!=null?all.FindIndex(p=>p.Profile==fresh):all.Count==1?0:-1;
            Picker.Visibility=Visibility.Visible;
            WelcomeText("核对账号和组织后，再点击连接。");
            if(auto){
                var key=File.ReadAllText(Preference).Trim();
                found=all.SingleOrDefault(p=>p.Fingerprint==key);
                if(found!=null){Remember.IsChecked=true;Accounts.SelectedItem=found;}
            }
        }catch(Exception ex){WelcomeText(ex is Notice?ex.Message:"登录未完成，请重试。",true);}
        finally{WelcomeActions.IsEnabled=true;connecting=false;}
        if(found!=null)await StartSession(found);
    }
    async void ConnectAccount(object s,RoutedEventArgs e){
        if(Accounts.SelectedItem is Identity who)await StartSession(who);
        else WelcomeText("请先选择一个账号。",true);
    }
    async Task StartSession(Identity who){
        if(connecting)return;
        connecting=true;WelcomeActions.IsEnabled=false;
        try {
            WelcomeText("正在验证登录状态…");
            var client=new Sync(who);await client.Authenticate();
            Directory.CreateDirectory(Home);
            if(Remember.IsChecked==true)File.WriteAllText(Preference,who.Fingerprint);
            else if(File.Exists(Preference))File.Delete(Preference);
            if(browserFolder!=null && browserFolder!=ProfileFolder(who.Fingerprint))ClosePictureBrowser();
            sync=client;Welcome.Visibility=Visibility.Collapsed;
            if(!folded)Body.Visibility=Visibility.Visible;
            Empty.Visibility=Visibility.Visible; Empty.Text="正在读取我执行的待办…";
            await Pull();timer.Start();
        }catch(Exception ex){WelcomeText(ex is Notice?ex.Message:"无法连接，请检查授权并重试。",true);}
        finally{WelcomeActions.IsEnabled=true;connecting=false;}
    }
    void Lock(bool value){busy=value;Tools.IsEnabled=Rows.IsEnabled=Refresh.IsEnabled=!value;}
    void Tell(string text,bool warning=false){Status.Text=text;Status.Foreground=warning?ColorOf("#A64025"):Muted;Status.ToolTip=text;}
    void PaintTabs(){
        OpenTab.Foreground=done?Muted:Blue;DoneTab.Foreground=done?Blue:Muted;
        OpenTab.Background=done?Brushes.Transparent:Pale;DoneTab.Background=done?Pale:Brushes.Transparent;
        OpenTab.Content=loaded.Contains(false)?$"待完成  {sets[false].Count}":"待完成";
        DoneTab.Content=loaded.Contains(true)?$"已完成  {sets[true].Count}":"已完成";
    }
    async void Tab(object sender,RoutedEventArgs e){
        if(done==(sender==DoneTab)||busy||editing)return;
        done=sender==DoneTab;Paint(sets[done]); Scroll.ScrollToHome();await Pull();
    }
    async void RefreshClick(object s,RoutedEventArgs e){if(!editing)await Pull();}
    async Task Pull(string? success=null){
        if(busy||editing)return;
        Lock(true);Tell("正在同步钉钉…");
        try {
            bool initial=!loaded.Contains(done);
            var list=await sync.Load(done,(partial,i,total)=>{
                if(initial){Paint(partial);Tell($"核对我执行的待办  {i} / {total}");}
            });
            bool changed=initial||!sets[done].SequenceEqual(list);
            sets[done]=list; loaded.Add(done);
            if(changed)Paint(list);
            Tell((success??"已同步")+"  "+DateTime.Now.ToString("HH:mm:ss")+$"  ·  每 {timer.Interval.TotalSeconds:0} 秒刷新");
        } catch(Exception e){
            if(!loaded.Contains(done)){Empty.Text="暂时无法载入完整清单\n请检查网络或重新登录";if(Rows.Children.Count==0)Empty.Visibility=Visibility.Visible;}
            Tell((e is Notice?e.Message:"同步失败，请稍后刷新")+(loaded.Contains(done)?" · 旧数据":""),true);
        } finally {Lock(false);}
    }
    void Paint(List<Todo> list){
        PaintTabs();
        Rows.Children.Clear();
        Empty.Visibility=list.Count==0?Visibility.Visible:Visibility.Collapsed;
        Empty.Text=loaded.Contains(done)?(done?"还没有已完成的待办":"当前没有待完成的待办"):"正在读取我执行的待办…";
        foreach(var item in list){
            var grid=new DockPanel();
            var check=new Button{Width=32,Padding=new Thickness(4),ToolTip=item.Done?"重新打开此待办":"标记完成", Content=new Border{
                Width=17,Height=17,CornerRadius=new CornerRadius(6),BorderThickness=new Thickness(1.4),BorderBrush=item.Done?Blue:ColorOf("#92AAC6"),Background=item.Done?Blue:Brushes.Transparent,
                Child=new TextBlock{Text=item.Done?"\uE73E":"",FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=11,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Foreground=Brushes.White}
            }};
            check.Click+=(_,_)=>BeginEdit(item,true);
            System.Windows.Automation.AutomationProperties.SetName(check,(item.Done?"重开 ":"完成 ")+item.Title);
            DockPanel.SetDock(check,Dock.Left);grid.Children.Add(check);
            var title=new TextBlock{Text=item.Title,TextWrapping=TextWrapping.Wrap,FontSize=14,LineHeight=22,Foreground=item.Done?Muted:Ink};
            if(item.Done)title.TextDecorations=TextDecorations.Strikethrough;
            var label=new StackPanel();
            label.Children.Add(title);
            if(!item.CanRename){
                var from="创建人 · "+item.Creator+(item.ExecutorCount>1?$"    {item.ExecutorCount} 人执行":"");
                label.Children.Add(new TextBlock{Text=from,FontSize=12,Foreground=Muted,Margin=new Thickness(0,3,0,0),TextTrimming=TextTrimming.CharacterEllipsis});
            }
            var titleButton=new Button{HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(5,8,7,8),Content=label,ToolTip="查看待办详情"};
            System.Windows.Automation.AutomationProperties.SetName(titleButton,"查看待办详情");
            titleButton.Click+=async (_,_)=>await ShowDetails(item); grid.Children.Add(titleButton);
            Rows.Children.Add(new Border{Background=Brushes.White,CornerRadius=new CornerRadius(7),BorderThickness=new Thickness(1),BorderBrush=ColorOf("#E4ECF7"),Margin=new Thickness(0,0,0,5),Padding=new Thickness(3,2,4,2),Child=grid});
        }
    }
    TaskInfo? showing;
    int viewNumber;
    static string DateText(long value,string fallback="未设置"){
        if(value<=0)return fallback;
        try{return DateTimeOffset.FromUnixTimeMilliseconds(value).ToLocalTime().ToString("yyyy-MM-dd HH:mm");}
        catch(ArgumentOutOfRangeException){return fallback;}
    }
    void Field(string name,string value,int size=14){
        if(name!="") DetailFields.Children.Add(new TextBlock{Text=name,Foreground=Muted,FontSize=12,Margin=new Thickness(0,13,0,3)});
        var box=new TextBox{Text=value,IsReadOnly=true,Background=Brushes.Transparent,Foreground=Ink,BorderThickness=new Thickness(0),Padding=new Thickness(0),TextWrapping=TextWrapping.Wrap,FontSize=size,FontWeight=size>15?FontWeights.SemiBold:FontWeights.Normal};
        DetailFields.Children.Add(box);
    }
    async Task ShowDetails(Todo item){
        if(busy||editing)return;
        editing=true;int number=++viewNumber;showing=null;
        Tools.IsEnabled=Rows.IsEnabled=Refresh.IsEnabled=false;
        DetailPane.Visibility=Visibility.Visible;DetailScroll.ScrollToTop();
        DetailState.Text="读取详情中…";DetailFields.Children.Clear();
        Original.IsEnabled=Rename.IsEnabled=false;
        try{
            var info=await sync.Inspect(item.Id,item.Done);
            if(number!=viewNumber)return;
            if(info==null)throw new Notice("你已不在这条待办的执行人列表中。");
            var t=info.Item;showing=info;
            DetailState.Text=t.Done?"已完成":"待完成";
            Field("",t.Title,17);
            if(!string.IsNullOrWhiteSpace(info.Description))Field("描述",info.Description);
            if(info.Files.Length>0)DisplayAttachments(info.Files,number);
            Field("截止时间",DateText(t.Due));
            Field("优先级",info.Priority);
            Field("创建人",t.Creator);
            Field("执行人",t.Executors);
            if(info.Created>0)Field("创建时间",DateText(info.Created));
            if(t.Done&&info.Finished>0)Field("完成时间",DateText(info.Finished));
            if(t.Modified>0)Field("最近更新",DateText(t.Modified));
            Original.IsEnabled=info.Link!=null;Rename.IsEnabled=t.CanRename;
            Rename.Visibility=t.CanRename?Visibility.Visible:Visibility.Collapsed;
            if(t!=item)sync.Forget(item.Id);
        }catch(Exception ex){
            if(number!=viewNumber)return;
            DetailState.Text="待办详情";Field("",ex is Notice?ex.Message:"读取失败，请返回列表刷新后重试。");
        }
    }
    void CloseDetails(object s,RoutedEventArgs e){
        StopPictures();
        viewNumber++;showing=null;DetailPane.Visibility=Visibility.Collapsed;
        DetailFields.Children.Clear();editing=false;Lock(false);
    }
    void RenameFromDetails(object s,RoutedEventArgs e){
        if(showing==null)return;
        var item=showing.Item;CloseDetails(s,e);BeginEdit(item,false);
    }
    void OpenOriginal(object s,RoutedEventArgs e){
        if(showing?.Link==null)return;
        try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(showing.Link.AbsoluteUri){UseShellExecute=true});}
        catch{DetailState.Text="无法打开钉钉链接";}
    }
    void NewTodo(object s,RoutedEventArgs e)=>BeginEdit(null,false);
    void BeginEdit(Todo? item,bool isToggle){
        if(busy||editing)return;
        selected=item;toggle=isToggle;editing=true;
        Tools.IsEnabled=Rows.IsEnabled=Refresh.IsEnabled=false;
        Prompt.Text=item==null?"新建个人待办":toggle?(item.Done?"在钉钉重新打开？":"在钉钉标记完成？"):"修改钉钉待办标题";
        Old.Text=item==null?"仅由你执行，提交后同步到钉钉。":toggle?item.Title:"原题 · "+item.Title;
        if(toggle && item!=null && !item.CanRename){
            Prompt.Text=item.Done?"重开我负责的待办？":"完成我负责的待办？";
            Old.Text=item.Title+"\n\n创建人 · "+item.Creator+"\n执行人 · "+item.Executors+"\n本次更新你的执行状态，相关人员可在钉钉看到。";
        }
        Edit.Visibility=toggle?Visibility.Collapsed:Visibility.Visible;
        Edit.Text=item?.Title??"";
        Confirm.Content=item==null?"创建到钉钉":toggle?(item.Done?"确认重开":"确认完成"):"保存到钉钉";
        Shade.Visibility=Visibility.Visible;
        if(!toggle){Edit.Focus();Edit.SelectAll();}else Confirm.Focus();
    }
    void EditKey(object s,KeyEventArgs e){if(e.Key==Key.Enter&&!e.IsRepeat){e.Handled=true;Apply(s,e);}}
    void Cancel(object s,RoutedEventArgs e){editing=false; Shade.Visibility=Visibility.Collapsed;Lock(false);selected=null;}
    async void Apply(object s,RoutedEventArgs e){
        if(!editing||busy)return;
        var item=selected;
        var title=toggle?item!.Title:Edit.Text.Trim();
        if(string.IsNullOrWhiteSpace(title)){Edit.Focus();return;}
        if(!toggle && item?.Title==title){Cancel(s,e);return;}
        Cancel(s,e);Lock(true);writing=true;Tell("正在写入并核对钉钉…");
        try {
            Todo saved=item==null?await sync.CreateConfirmed(title):await sync.SaveConfirmed(item,title,toggle?!item.Done:item.Done);
            foreach(var collection in sets.Values)collection.RemoveAll(x=>x.Id==saved.Id);
            sets[saved.Done].Insert(0,saved);
            if(item==null)done=false;
            Paint(sets[done]); if(item==null)Scroll.ScrollToHome();
        }catch(Exception ex){
            Tell(ex is Notice?ex.Message:"提交结果未知，请先核对钉钉",true);
            if(!toggle)Edit.Text=title;
            return;
        }finally{writing=false;Lock(false);}
        await Pull("钉钉已确认");
    }
}
