using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace DingNoteDesk;
public record Attachment(string Name,string Kind,long Size,string RawUrl) {
    static readonly HashSet<string> Formats=new(StringComparer.OrdinalIgnoreCase){"jpg","jpeg","png","bmp","gif","tif","tiff","webp","avif","heic","jfif"};
    static bool HasExtension(string path)=>path.Split('.').Skip(1).Any(Formats.Contains);
    public bool ImageType=>HasExtension(Name)||Kind.StartsWith("image/",StringComparison.OrdinalIgnoreCase)
        ||Formats.Contains(Kind.TrimStart('.'))|| (Source!=null && HasExtension(Source.AbsolutePath));
    public static bool Trusted(string raw,out Uri? u){
        if(!Uri.TryCreate(raw,UriKind.Absolute,out u) || u.Scheme!="https" || !u.IsDefaultPort ||
            u.UserInfo!="" || u.Fragment!="" || raw.Contains('\\'))return false;
        string prefix=u.Host switch{"static.dingtalk.com"=>"/media/","down.dingtalk.com"=>"/ddmedia/",_=>""};
        return prefix!="" && u.AbsolutePath.StartsWith(prefix,StringComparison.Ordinal) && u.AbsolutePath.Length>prefix.Length;
    }
    public Uri? Source=>Trusted(RawUrl,out var u)?u:null;
    public static Attachment[] WithInline(Attachment[] files,string text){
        var all=files.ToList();
        var urls=new HashSet<string>(files.Select(x=>x.RawUrl),StringComparer.Ordinal);
        foreach(System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
            text,@"https://(?:static\.dingtalk\.com/media|down\.dingtalk\.com/ddmedia)/[a-zA-Z0-9_./%=&?+~-]+",System.Text.RegularExpressions.RegexOptions.IgnoreCase)){
            var raw=System.Net.WebUtility.HtmlDecode(m.Value).TrimEnd('.');
            if(!Trusted(raw,out var u) || !HasExtension(u!.AbsolutePath) || !urls.Add(raw))continue;
            all.Add(new Attachment("正文图片","image/",0,raw));
        }
        return all.ToArray();
    }
}
static class PictureReader {
    static readonly HttpClient Client=new(new HttpClientHandler{UseCookies=false,AllowAutoRedirect=false,UseDefaultCredentials=false}){Timeout=TimeSpan.FromSeconds(20)};
    public const int Limit=20*1024*1024;
    public static void Check(string? type,long? size){
        if(size>Limit)throw new Notice("图片超过 20 MB");
        if(type?.StartsWith("image/",StringComparison.OrdinalIgnoreCase)!=true && type!="application/octet-stream")
            throw new InvalidDataException();
    }
    public static async Task<BitmapSource> Load(Attachment file,CancellationToken cancel){
        if(file.Size>Limit)throw new Notice("图片超过 20 MB");
        if(file.Source==null)throw new Notice("钉钉未提供可用的图片地址");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        using var response=await Client.GetAsync(file.Source,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
        if((int)response.StatusCode is 401 or 403)throw new PictureLoginRequired();
        response.EnsureSuccessStatusCode();
        var headers=response.Content.Headers;
        Check(headers.ContentType?.MediaType,headers.ContentLength);
        await using var data=await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        return await Decode(data,timeout.Token).ConfigureAwait(false);
    }
    public static async Task<BitmapSource> Decode(Stream data,CancellationToken token){
        using var m=new MemoryStream();
        var buffer=new byte[65536];
        while(true){
            int n=await data.ReadAsync(buffer.AsMemory(),token).ConfigureAwait(false);
            if(n==0)break;
            if(m.Length+n>Limit)throw new Notice("图片超过 20 MB");
            m.Write(buffer,0,n);
        }
        token.ThrowIfCancellationRequested();
        m.Position=0;
        var decoder=BitmapDecoder.Create(m,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnDemand);
        var frame=decoder.Frames[0];
        if(frame.PixelWidth<1||frame.PixelHeight<1||frame.PixelWidth>20000||frame.PixelHeight>20000||
            (long)frame.PixelWidth*frame.PixelHeight>48000000)throw new Notice("图片分辨率过高");
        var pixels=new FormatConvertedBitmap(frame,PixelFormats.Pbgra32,null,0);
        var result=new WriteableBitmap(pixels);
        result.Freeze();return result;
    }
}
public partial class Note{
    CancellationTokenSource? pictures;
    Action? reloadGallery;
    void StopPictures(){pictures?.Cancel();pictures?.Dispose();pictures=null;reloadGallery=null;}
    void RefreshPictures()=>reloadGallery?.Invoke();
    void DisplayAttachments(Attachment[] files,int view){
        StopPictures();
        var images=files.Where(f=>f.ImageType).ToList();
        if(images.Count>0){
            DetailFields.Children.Add(new TextBlock{Text=$"图片（{images.Count}） · 点击放大",Foreground=Muted,FontSize=12,Margin=new Thickness(0,12,0,4)});
            var gallery=new StackPanel();
            DetailFields.Children.Add(gallery);
            StartGallery(gallery,images,view,0);
        }
        var other=files.Where(f=>!f.ImageType).Select(f=>string.IsNullOrWhiteSpace(f.Name)?"未命名附件":f.Name).ToArray();
        if(other.Length>0)Field($"附件（{other.Length}）",string.Join("\n",other));
    }
    void StartGallery(StackPanel gallery,List<Attachment> files,int view,int start){
        if(view!=viewNumber)return;
        StopPictures();pictures=new CancellationTokenSource();
        reloadGallery=()=>StartGallery(gallery,files,view,start);
        gallery.Children.Clear();
        _=FillGallery(gallery,files,view,start,pictures.Token);
    }
    async Task<BitmapSource> LoadPicture(Attachment file,CancellationToken token){
        if(file.Size>PictureReader.Limit)throw new Notice("图片超过 20 MB");
        var uri=file.Source??throw new Notice("钉钉未提供可用的图片地址");
        if(uri.Host=="static.dingtalk.com"){
            try{return await Task.Run(()=>PictureReader.Load(file,token),token);}
            catch(PictureLoginRequired){}
        }
        return await WebPicture(uri,token);
    }
    async Task FillGallery(StackPanel gallery,List<Attachment> files,int view,int start,CancellationToken token){
        long pixels=0;
        bool login=false,failed=false;
        void ActionButton(Panel parent,string label,Action action){
            var b=new Button{Content=label,Foreground=Blue,Background=Pale,Padding=new Thickness(9,5,9,5),
                HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,4,6,4)};
            b.Click+=(_,_)=>{if(!token.IsCancellationRequested && view==viewNumber)action();};
            parent.Children.Add(b);
        }
        int i=start;
        for(;i<files.Count && i-start<12 && pixels<48000000;i++){
            var file=files[i];
            var message=new TextBlock{Text=$"图片 {i+1} 加载中…",Foreground=Muted,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,8)};
            gallery.Children.Add(message);
            try{
                var bitmap=await CachedPicture(file,token);
                if(token.IsCancellationRequested||view!=viewNumber)return;
                pixels+=(long)bitmap.PixelWidth*bitmap.PixelHeight;
                var image=new Image{Source=bitmap,Stretch=Stretch.Uniform,MaxHeight=320,HorizontalAlignment=HorizontalAlignment.Center};
                RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
                var button=new Button{Content=image,HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(2),
                    Margin=new Thickness(0,2,0,6),Background=Pale,ToolTip="点击放大图片"};
                System.Windows.Automation.AutomationProperties.SetName(button,$"放大图片 {i+1}");
                button.Click+=(_,_)=>ShowPicture(bitmap);
                gallery.Children.Remove(message);gallery.Children.Add(button);
            }catch(Exception ex){
                if(token.IsCancellationRequested||view!=viewNumber)return;
                failed=true;
                if(ex is PictureLoginRequired)login=true;
                var reason=ex switch{
                    PictureLoginRequired=>"图片服务登录已失效或尚未连接，连接后其他待办共用",
                    Notice n=>n.Message,
                    OperationCanceledException=>"加载超时",
                    HttpRequestException=>"网络请求失败",
                    InvalidDataException or NotSupportedException=>"格式不支持或内容已失效",
                    _=>"加载失败，请重试或在钉钉中查看"
                };
                message.Text=$"图片 {i+1} · {reason}";
            }
        }
        var bar=new WrapPanel();gallery.Children.Add(bar);
        if(login)ActionButton(bar,"连接图片服务",()=>{
            try{if(LoginForPictures())StartGallery(gallery,files,view,start);}
            catch{MessageBox.Show(this,"请检查 Microsoft Edge WebView2 运行时。","图片登录");}
        });
        if(failed)ActionButton(bar,"重试",()=>StartGallery(gallery,files,view,start));
        if(failed && showing?.Link!=null)ActionButton(bar,"在钉钉查看",()=>OpenOriginal(this,new RoutedEventArgs()));
        if(start>0)ActionButton(bar,"回到首图",()=>StartGallery(gallery,files,view,0));
        if(i<files.Count)ActionButton(bar,$"继续查看第 {i+1} 张起",()=>{DetailScroll.ScrollToTop();StartGallery(gallery,files,view,i);});
    }
    void ShowPicture(BitmapSource bitmap){
        var bounds=SystemParameters.WorkArea;
        var popup=new Window{Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,Topmost=Topmost,
            Title="待办图片",Background=ColorOf("#152134"),Width=Math.Min(bounds.Width*.88,Math.Max(530,bitmap.PixelWidth+42)),
            Height=Math.Min(bounds.Height*.84,Math.Max(410,bitmap.PixelHeight+115)),MinHeight=230,MinWidth=345,ShowInTaskbar=false};
        var body=new DockPanel();
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,9,0,9)};
        DockPanel.SetDock(actions,Dock.Bottom);body.Children.Add(actions);
        var canvas=new ScrollViewer{HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            Padding=new Thickness(8),HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center};
        var picture=new Image{Source=bitmap,Stretch=Stretch.Fill,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        RenderOptions.SetBitmapScalingMode(picture,BitmapScalingMode.HighQuality);
        canvas.Content=picture;body.Children.Add(canvas);popup.Content=body;
        double zoom=1;bool fit=true;
        void Zoom(double scale,bool autoFit=false){
            fit=autoFit;
            zoom=autoFit?Math.Min((canvas.ActualWidth-20)/bitmap.PixelWidth,(canvas.ActualHeight-20)/bitmap.PixelHeight):Math.Clamp(scale,.02,6);
            zoom=Math.Max(.001,zoom);
            picture.Width=bitmap.PixelWidth*zoom;picture.Height=bitmap.PixelHeight*zoom;
            popup.Title=$"待办图片  ·  {Math.Round(100*zoom,1)}%";
        }
        void AddButton(string text,Action act){
            var b=new Button{Content=text,Style=(Style)FindResource(typeof(Button)),Foreground=Brushes.White,Background=ColorOf("#354965"),Padding=new Thickness(11,6,11,6),Margin=new Thickness(3,0,3,0)};
            b.Click+=(_,_)=>act();actions.Children.Add(b);
        }
        AddButton("−",()=>Zoom(zoom/1.3));AddButton("适应窗口",()=>Zoom(1,true));AddButton("100%",()=>Zoom(1));AddButton("＋",()=>Zoom(zoom*1.3));AddButton("关闭",popup.Close);
        canvas.SizeChanged+=(_,_)=>{if(fit&&canvas.ActualWidth>25&&canvas.ActualHeight>25)Zoom(1,true);};
        canvas.PreviewMouseWheel+=(_,e)=>{e.Handled=true;Zoom(zoom*(e.Delta>0?1.2:1/1.2));};
        Point start=new();double x=0,y=0;picture.Cursor=Cursors.Hand;
        picture.MouseLeftButtonDown+=(_,e)=>{start=e.GetPosition(canvas);x=canvas.HorizontalOffset;y=canvas.VerticalOffset;picture.CaptureMouse();};
        picture.MouseMove+=(_,e)=>{if(!picture.IsMouseCaptured)return;var pt=e.GetPosition(canvas);canvas.ScrollToHorizontalOffset(x+start.X-pt.X);canvas.ScrollToVerticalOffset(y+start.Y-pt.Y);};
        picture.MouseLeftButtonUp+=(_,_)=>picture.ReleaseMouseCapture();
        popup.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;popup.Close();}};
        popup.ShowDialog();
    }
}

