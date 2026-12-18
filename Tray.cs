using System.Windows;
using Forms=System.Windows.Forms;
using System.IO;
namespace DingNoteDesk;
public partial class Note{
    Forms.NotifyIcon? tray;
    bool exiting;
    void QuitNow(){
        if(writing)return;
        exiting=true;
        Close();
    }
    void ShowNote(){
        Show();
        WindowState=WindowState.Normal;
        if(tray!=null)tray.Visible=false;
        if(folded)FoldClick(this,new RoutedEventArgs());
        Activate();
    }
    void HideNote(object? sender,RoutedEventArgs e){
        if(writing)return;
        try{
            if(tray==null){
                var menu=new Forms.ContextMenuStrip();
                menu.Items.Add("打开便签",null,(_,_)=>Dispatcher.InvokeAsync(ShowNote));
                menu.Items.Add("退出便签",null,(_,_)=>Dispatcher.InvokeAsync(QuitNow));
                tray=new Forms.NotifyIcon{Text="钉钉待办便签 · 单击打开",Icon=System.Drawing.SystemIcons.Information,ContextMenuStrip=menu};
                tray.MouseClick+=(_,ev)=>{if(ev.Button==Forms.MouseButtons.Left)Dispatcher.InvokeAsync(ShowNote);};
            }
            tray.Visible=true;
            Hide();
        }catch{WindowState=WindowState.Minimized;}
    }
    void SetupTray(){
        Application.Current.SessionEnding+=(_,_)=>exiting=true;
        Closed+=(_,_)=>{tray?.ContextMenuStrip?.Dispose();tray?.Dispose();};
    }
}
