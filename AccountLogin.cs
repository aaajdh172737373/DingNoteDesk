using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Wpf;

namespace DingNoteDesk;

public partial class Note {
    static string BrowserRoot=>Path.Combine(Home,"PictureBrowser");
    static string ProfileFolder(string fingerprint){
        // A fresh sign-in has its own browser until DWS identifies the organization and user.
        string map=Path.Combine(BrowserRoot,fingerprint+".profile");
        if(File.Exists(map) && Guid.TryParseExact(File.ReadAllText(map),"N",out var id)){
            var folder=Path.Combine(BrowserRoot,id.ToString("N"));
            if(Directory.Exists(folder))return folder;
        }
        var current=Path.Combine(BrowserRoot,fingerprint);
        var legacy=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DingNoteDesk","PictureBrowser",fingerprint);
        return !Directory.Exists(current) && Directory.Exists(legacy)?legacy:current;
    }
    internal static bool OfficialPage(Uri u)=>u.Scheme=="https" && u.IsDefaultPort && u.UserInfo=="" &&
        (u.Host=="dingtalk.com"||u.Host.EndsWith(".dingtalk.com",StringComparison.OrdinalIgnoreCase));

    internal static Uri? LoginCallback(Uri signIn){
        if(!OfficialPage(signIn)||signIn.Host!="login.dingtalk.com"||signIn.AbsolutePath!="/oauth2/auth")return null;
        var parameters=System.Web.HttpUtility.ParseQueryString(signIn.Query);
        if(parameters["response_type"]!="code"||string.IsNullOrWhiteSpace(parameters["client_id"]))return null;
        if(!Uri.TryCreate(parameters["redirect_uri"],UriKind.Absolute,out var u) ||
           u.Scheme!="http" || u.Host!="127.0.0.1" || u.Port<1024 || u.UserInfo!="" ||
           u.AbsolutePath!="/callback" || u.Query!="" || u.Fragment!="")return null;
        return u;
    }

    async Task<string> AccountLogin(){
        Sync.CheckCli();
        var dirId=Guid.NewGuid().ToString("N");
        string folder=Path.Combine(BrowserRoot,dirId);
        var bounds=SystemParameters.WorkArea;
        var win=new Window{Title="钉钉登录 · 待办与图片",Owner=this,Topmost=Topmost,ShowInTaskbar=false,
            Width=Math.Min(920,bounds.Width*.92),Height=Math.Min(765,bounds.Height*.92),
            WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var root=new DockPanel();
        var tip=new TextBlock{Text="正在打开钉钉官方授权页…",TextWrapping=TextWrapping.Wrap,
            Foreground=Ink,Margin=new Thickness(12)};
        DockPanel.SetDock(tip,Dock.Top);root.Children.Add(tip);
        using var view=new WebView2();
        root.Children.Add(view);win.Content=root;
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        win.Closed+=(_,_)=>stop.Cancel();
        string? connected=null;
        Task? running=null;
        async Task RunLogin(){
            var ct=stop.Token;
            var host=await PictureBrowser(ct,folder);
            ct.ThrowIfCancellationRequested();
            await view.EnsureCoreWebView2Async(host.Environment);
            ct.ThrowIfCancellationRequested();
            var web=view.CoreWebView2;
            RestrictBrowser(web);
            var start=new ProcessStartInfo(Sync.Cli){UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
            foreach(string a in new[]{"auth","login","--no-browser","--format","json"})start.ArgumentList.Add(a);
            using var proc=Process.Start(start)??throw new Notice("无法启动钉钉授权");
            proc.StandardInput.Close();
            using var cancel=ct.Register(()=>{try{if(!proc.HasExited)proc.Kill();}catch{}});
            var stdout=proc.StandardOutput.ReadToEndAsync(ct);
            bool opened=false;
            // Only open the official login URL printed by DWS. Its listener owns the callback.
            while(await proc.StandardError.ReadLineAsync(ct) is string line){
                if(opened || !Uri.TryCreate(line.Trim(),UriKind.Absolute,out var u) || LoginCallback(u) is not Uri callback)continue;
                opened=true;
                web.NavigationStarting+=(_,e)=>{
                    if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var target)){e.Cancel=true;return;}
                    if(target.GetLeftPart(UriPartial.Path)==callback.AbsoluteUri){
                        tip.Text="正在等待钉钉确认账号…";return;
                    }
                    if(!OfficialPage(target)){e.Cancel=true;return;}
                    tip.Text="请在钉钉官方页面核对组织和授权范围。当前网站 "+target.Host;
                };
                web.Navigate(u.AbsoluteUri);
            }
            await proc.WaitForExitAsync(ct);
            if(!opened || proc.ExitCode!=0)throw new Notice("钉钉授权未完成，可重试或使用系统浏览器登录。");
            var data=JsonNode.Parse(await stdout);
            string org=Sync.S(data,"corp_id"),user=Sync.S(data,"user_id");
            if(data?["success"]?.GetValue<bool>()!=true||org==""||user=="")throw new Notice("未识别授权账号，请选择本机已授权的账号。");
            var profile=org+":"+user;
            var who=(await Sync.Profiles()).SingleOrDefault(p=>p.Profile==profile);
            ct.ThrowIfCancellationRequested();
            if(who==null)throw new Notice("未找到匹配账号，请重新选择。");
            Directory.CreateDirectory(BrowserRoot);
            File.WriteAllText(Path.Combine(BrowserRoot,who.Fingerprint+".profile"),dirId);
            connected=profile;
        }
        async Task Finish(){
            try{await RunLogin();}
            finally{if(win.IsVisible)win.Close();}
        }
        win.Loaded+=(_,_)=>running??=Finish();
        try{
            win.ShowDialog();
            if(running!=null)await running;
            return connected??throw new Notice("登录已取消");
        }catch(OperationCanceledException){throw new Notice("登录已取消或超时");}
        catch(Notice){throw;}
        catch{throw new Notice("无法完成内置登录，可使用系统浏览器登录。");}
        finally{if(connected==null)ClosePictureBrowser();}
    }
}
