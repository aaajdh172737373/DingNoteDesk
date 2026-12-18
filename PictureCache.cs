using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
namespace DingNoteDesk;
// Only called after a fresh authenticated Inspect has checked executor membership.
static class PictureCache{
    const long MaxTotal=128L*1024*1024;
    static readonly object Gate=new();
    public static string Key(string profile,string id,Uri uri){
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile+"\0"+id+"\0"+uri.AbsoluteUri)));
    }
    public static void Trim(string root,bool clear=false){
        lock(Gate)try{
            if(!Directory.Exists(root))return;
            long used=0;
            foreach(var f in new DirectoryInfo(root).EnumerateFiles("*.dpimg").OrderByDescending(x=>x.LastWriteTimeUtc)){
                if(f.Name.Length!=70 || !f.Name[..64].All(Uri.IsHexDigit))continue;
                if(clear || f.LastWriteTimeUtc<DateTime.UtcNow.AddDays(-7) || (used+=f.Length)>MaxTotal)f.Delete();
            }
        }catch{}
    }
    public static async Task<BitmapSource?> Read(string root,string key,CancellationToken token){
        try{
            byte[] data;
            lock(Gate){
                var f=new FileInfo(Path.Combine(root,key+".dpimg"));
                if(!f.Exists||f.Length>PictureReader.Limit+4096||f.LastWriteTimeUtc<DateTime.UtcNow.AddDays(-7))return null;
                data=ProtectedData.Unprotect(File.ReadAllBytes(f.FullName),Convert.FromHexString(key),DataProtectionScope.CurrentUser);
            }
            using var ms=new MemoryStream(data,false);
            return await PictureReader.Decode(ms,token).ConfigureAwait(false);
        }catch(OperationCanceledException){throw;}catch{return null;}
    }
    public static void Write(string root,string key,BitmapSource image,CancellationToken token){
        try{
            if((long)image.PixelWidth*image.PixelHeight>12000000)return;
            var enc=new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(image));
            using var ms=new MemoryStream();enc.Save(ms);
            if(ms.Length>PictureReader.Limit||token.IsCancellationRequested)return;
            var data=ProtectedData.Protect(ms.ToArray(),Convert.FromHexString(key),DataProtectionScope.CurrentUser);
            lock(Gate){
                if(token.IsCancellationRequested)return;
                Directory.CreateDirectory(root);
                File.WriteAllBytes(Path.Combine(root,key+".dpimg"),data);
                Trim(root);
            }
        }catch{}
    }
}
public partial class Note{
    static readonly string CacheRoot=Path.Combine(Home,"PictureCache");
    static readonly string CacheFlag=Path.Combine(Home,"use-picture-cache");
    void SetupCache(){
        EnableCache.IsChecked=File.Exists(CacheFlag);
        PictureCache.Trim(CacheRoot,!EnableCache.IsChecked);
    }
    void ChangeCache(object sender,RoutedEventArgs e){
        try{
            if(EnableCache.IsChecked){
                Directory.CreateDirectory(Home);File.WriteAllText(CacheFlag,"1");
            }else{
                File.Delete(CacheFlag);
                PictureCache.Trim(CacheRoot,true);
            }
        }catch{EnableCache.IsChecked=File.Exists(CacheFlag);}
    }
    async Task<BitmapSource> CachedPicture(Attachment file,CancellationToken token){
        if(!EnableCache.IsChecked||showing==null||file.Source==null)return await LoadPicture(file,token);
        var key=PictureCache.Key(sync.Who.Profile,showing.Item.Id,file.Source);
        var local=await Task.Run(()=>PictureCache.Read(CacheRoot,key,token),token);
        token.ThrowIfCancellationRequested();
        if(local!=null)return local;
        var bitmap=await LoadPicture(file,token);
        if(EnableCache.IsChecked && !token.IsCancellationRequested)
            await Task.Run(()=>PictureCache.Write(CacheRoot,key,bitmap,token),token);
        return bitmap;
    }
}
