using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace DingNoteDesk;
sealed class PictureLoginRequired : Exception {}
public partial class Note {
    // An isolated WebView profile per DWS account. Authentication stays in the browser.
    string PictureFolder => ProfileFolder(sync.Who.Fingerprint);
    const string WebEntry="https://alidocs.dingtalk.com/i/desktop/";
    bool triedRestore;
    CoreWebView2Controller? pictureController;
    string? browserFolder;
    void ClosePictureBrowser(){
        StopPictures();
        pictureController?.Close(); pictureController=null; browserFolder=null; triedRestore=false;
    }
    static void RestrictBrowser(CoreWebView2 web) {
        web.Settings.IsPasswordAutosaveEnabled=false;
        web.Settings.IsGeneralAutofillEnabled=false;
        web.Settings.AreDevToolsEnabled=false;
        web.Settings.AreHostObjectsAllowed=false;
        web.Settings.IsWebMessageEnabled=false;
        web.Settings.AreDefaultContextMenusEnabled=false;
        web.NewWindowRequested+=(_,e)=>e.Handled=true;
        web.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
        web.DownloadStarting+=(_,e)=>{e.Cancel=true;e.Handled=true;};
        web.LaunchingExternalUriScheme+=(_,e)=>e.Cancel=true;
    }
    async Task<CoreWebView2> PictureBrowser(CancellationToken token,string? folderOverride=null) {
        var folder=folderOverride??PictureFolder;
        if(pictureController!=null && browserFolder==folder)return pictureController.CoreWebView2;
        var env=await CoreWebView2Environment.CreateAsync(null,folder);
        token.ThrowIfCancellationRequested();
        var controller=await env.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(this).Handle);
        try{
            token.ThrowIfCancellationRequested();
            controller.IsVisible=false;
            var web=controller.CoreWebView2;
            RestrictBrowser(web);
            web.Settings.IsScriptEnabled=false;
            web.Settings.AreDefaultScriptDialogsEnabled=false;
            web.NavigationStarting+=(sender,e)=>{
                if(e.IsRedirected || !Attachment.Trusted(e.Uri,out _))e.Cancel=true;
            };
            pictureController?.Close();
            browserFolder=folder;pictureController=controller;triedRestore=false;
            return web;
        }catch{controller.Close();throw;}
    }
    async Task<BitmapSource> WebPicture(Uri uri,CancellationToken token){
        if(!Directory.Exists(PictureFolder))throw new PictureLoginRequired();
        var web=await PictureBrowser(token);
        try{return await RequestPicture(web,uri,token);}
        catch(PictureLoginRequired) when(!triedRestore && !token.IsCancellationRequested){
            triedRestore=true;
            await TryWebSession(web.Environment,token);
            token.ThrowIfCancellationRequested();
            return await RequestPicture(web,uri,token);
        }
    }
    // Let DingTalk restore an existing session. Never read cookies, interact with a
    // challenge, or make a login window appear during automatic refresh.
    async Task TryWebSession(CoreWebView2Environment env,CancellationToken token){
        CoreWebView2Controller? controller=null;
        try{
            controller=await env.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(this).Handle);
            controller.IsVisible=false;
            token.ThrowIfCancellationRequested();
            var web=controller.CoreWebView2;
            RestrictBrowser(web);
            web.Settings.AreDefaultScriptDialogsEnabled=false;
            var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            web.NavigationStarting+=(_,e)=>{
                if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var u)||!OfficialPage(u)){
                    e.Cancel=true;ready.TrySetResult(false);
                }
            };
            web.NavigationCompleted+=(_,e)=>{
                if(Uri.TryCreate(web.Source,UriKind.Absolute,out var u)&&u.Host=="alidocs.dingtalk.com"&&e.IsSuccess)
                    ready.TrySetResult(true);
                else if(!e.IsSuccess && e.WebErrorStatus!=CoreWebView2WebErrorStatus.OperationCanceled)ready.TrySetResult(false);
            };
            web.Navigate(WebEntry);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(6),token);
        }catch(Exception) when(!token.IsCancellationRequested){}
        finally{controller?.Close();}
    }
    static async Task<Exception> Denied(CoreWebView2WebResourceResponseView response){
        // A 403 can indicate either an expired session or an attachment ACL.
        try{
            using var stream=await response.GetContentAsync();
            if(stream!=null){
                using var reader=new StreamReader(stream);
                char[] buffer=new char[2048];int n=await reader.ReadBlockAsync(buffer,0,buffer.Length);
                var body=System.Text.Json.Nodes.JsonNode.Parse(new string(buffer,0,n));
                string reason=Sync.S(body,"reason").ToLowerInvariant();
                if(reason is "no_permission" or "access_denied" or "permission_denied" or "forbidden")
                    return new Notice("当前账号无权查看这张图片，请联系创建人核实权限");
            }
        }catch{}
        return new PictureLoginRequired();
    }
    async Task<BitmapSource> RequestPicture(CoreWebView2 web,Uri uri,CancellationToken token){
        var result=new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var ct=timeout.Token;
        async void Received(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e) {
            try{
                if(ct.IsCancellationRequested || e.Request.Uri!=uri.AbsoluteUri)return;
                var r=e.Response;
                if(r.StatusCode is 401 or 403)throw await Denied(r);
                if(r.StatusCode is >=300 and <400)throw new PictureLoginRequired();
                if(r.StatusCode!=200)throw new HttpRequestException();
                string type=r.Headers.GetHeader("Content-Type").Split(';')[0].Trim();
                if(type=="text/html")throw new PictureLoginRequired();
                var length=r.Headers.Contains("Content-Length")?r.Headers.GetHeader("Content-Length"):"";
                PictureReader.Check(type,long.TryParse(length,out var size)?size:null);
                var stream=await r.GetContentAsync()??throw new InvalidDataException();
                using(stream){
                    result.TrySetResult(await Task.Run(()=>PictureReader.Decode(stream,ct),ct));
                }
            }catch(Exception ex){result.TrySetException(ex);}
        }
        web.WebResourceResponseReceived+=Received;
        try{
            web.Navigate(uri.AbsoluteUri);
            return await result.Task.WaitAsync(ct);
        }finally{
            web.WebResourceResponseReceived-=Received;
            if(pictureController?.CoreWebView2==web)web.Stop();
        }
    }
    bool LoginForPictures(){
        using var pending=new CancellationTokenSource();
        var bounds=SystemParameters.WorkArea;
        var win=new Window{Title="钉钉图片登录",Owner=this,Topmost=Topmost,ShowInTaskbar=false,
            Width=Math.Min(940,bounds.Width*.92),Height=Math.Min(760,bounds.Height*.92),
            WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var root=new DockPanel();
        var bar=new StackPanel{Margin=new Thickness(14,10,14,10)};
        var tip=new TextBlock{Text="正在打开钉钉统一身份认证…",TextWrapping=TextWrapping.Wrap,Foreground=Ink};
        var retry=new Button{Content="已登录，重新加载图片",IsEnabled=false,Background=Pale,Foreground=Blue,
            HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,7,0,0),Padding=new Thickness(12,5,12,5)};
        retry.Click+=(_,_)=>win.DialogResult=true;
        bar.Children.Add(tip);bar.Children.Add(retry);
        DockPanel.SetDock(bar,Dock.Top);root.Children.Add(bar);
        using var view=new WebView2();
        root.Children.Add(view);win.Content=root;
        win.Closed+=(_,_)=>pending.Cancel();
        win.Loaded+=async (_,_)=>{
            try{
                var env=(await PictureBrowser(pending.Token)).Environment;
                if(!win.IsVisible)return;
                await view.EnsureCoreWebView2Async(env);
                if(!win.IsVisible)return;
                var web=view.CoreWebView2;
                RestrictBrowser(web);
                web.NavigationStarting+=(_,e)=>{
                    if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var u) || u.Scheme!="https" || !u.IsDefaultPort ||
                      u.UserInfo!="" || !(u.Host=="dingtalk.com"||u.Host.EndsWith(".dingtalk.com",StringComparison.OrdinalIgnoreCase))){
                        e.Cancel=true;return;
                    }
                    tip.Text=$"请使用 {sync.Who.Name} 登录。该账号后续收到的待办将共用此登录。当前网站 "+u.Host;
                };
                web.NavigationCompleted+=(_,e)=>{
                    if(!e.IsSuccess && e.WebErrorStatus!=CoreWebView2WebErrorStatus.OperationCanceled)
                        tip.Text="网页加载失败，请检查网络后重新打开。";
                    if(e.IsSuccess)retry.IsEnabled=true;
                };
                web.Navigate(WebEntry);
            }catch{tip.Text="无法启动浏览器，请检查 Microsoft Edge WebView2 运行时。";}
        };
        var success=win.ShowDialog()==true;
        if(success)triedRestore=false;
        return success;
    }
}
