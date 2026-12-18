using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DingNoteDesk;
public record Identity(string Profile,string User,string Corp,string Name,string Company) {
    public string Fingerprint=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Profile)));
    public string Label=>Name+"  ·  "+Company;
}
public record Todo(string Id,string Title,bool Done,long Modified,long Due,string Creator,string Executors,bool CanRename,int ExecutorCount);
public record TaskInfo(Todo Item,string Description,string Creator,string Priority,long Created,long Finished,Attachment[] Files,Uri? Link);
public class Notice(string message) : Exception(message);
public class Sync
{
    public static readonly string Cli=Path.Combine(AppContext.BaseDirectory,"tools","dws.exe");
    static readonly Lazy<bool> Genuine=new(()=>{
        using var file=File.OpenRead(Cli);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file))=="0DB4ED09C0A9524B39980878D4B51A020A32A127BAD757B852EC1173B149EC74";
    });
    public readonly Identity Who;
    public Sync(Identity who) {
        Who=who;
        if(string.IsNullOrWhiteSpace(who.Profile)||string.IsNullOrWhiteSpace(who.Corp)||string.IsNullOrWhiteSpace(who.User)) throw new Notice("账号绑定信息不完整");
    }
    public static string S(JsonNode? o,string name) => o?[name]?.ToString()??"";
    static bool Flag(JsonNode? o,string k) => o?[k]?.GetValue<bool>()==true;
    static long Num(JsonNode? o,string k) => long.TryParse(S(o,k),out long n)?n:0;
    public Task<JsonNode> Call(params string[] arguments)=>Run(Who.Profile,arguments);
    public static async Task<List<Identity>> Profiles(){
        var reply=await Run(null,"profile","list");
        if(!Flag(reply,"success"))throw new Notice("无法读取账号，请重新登录");
        var list=new List<Identity>();
        foreach(JsonObject p in (reply["profiles"] as JsonArray??new JsonArray()).OfType<JsonObject>()){
            var id=S(p,"profile"); var user=S(p,"userId");var corp=S(p,"corpId");
            if(string.IsNullOrWhiteSpace(user)||string.IsNullOrWhiteSpace(corp)||id!=corp+":"+user)continue;
            var name=S(p,"userName");var org=S(p,"corpName");
            list.Add(new(id,user,corp,name!=""?name:user,org!=""?org:corp));
        }
        return list;
    }
    internal static void CheckCli(){
        if(!File.Exists(Cli)||!Genuine.Value)throw new Notice("钉钉组件缺失或已变更，请重新完整解压");
    }
    public static async Task Login(){await Run(null,"auth","login");}
    public async Task Authenticate(){
        if(!Flag(await Call("auth","status"),"authenticated"))throw new Notice("登录已过期，请点击「登录钉钉」");
    }
    static async Task<JsonNode> Run(string? profile,params string[] arguments) {
        CheckCli();
        var start=new ProcessStartInfo(Cli){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        foreach(var arg in arguments)start.ArgumentList.Add(arg);
        if(profile!=null){start.ArgumentList.Add("--profile");start.ArgumentList.Add(profile);}
        start.ArgumentList.Add("--format");start.ArgumentList.Add("json");
        using var proc=Process.Start(start)??throw new Notice("无法启动钉钉命令行");
        proc.StandardInput.Close();
        var stdout=proc.StandardOutput.ReadToEndAsync();
        var stderr=proc.StandardError.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(arguments[0]=="auth"?200:50));
        try { await proc.WaitForExitAsync(timeout.Token); }
        catch(OperationCanceledException) {try {proc.Kill();}catch{} throw new Notice("钉钉响应超时");}
        var output=await stdout;
        var error=await stderr;
        JsonNode? r=null;
        try {r=JsonNode.Parse(string.IsNullOrWhiteSpace(output)?error:output);}catch(JsonException){}
        if(arguments[0]=="auth"&&arguments[1]=="login"&&proc.ExitCode==0&&r==null)return new JsonObject();
        if(proc.ExitCode!=0 || r==null || r["error"]!=null || r["ok"]?.GetValue<bool>()==false||r["success"]?.GetValue<bool>()==false){
            if(S(r?["error"],"category")=="auth" || error.Contains("未登录") || output.Contains("未登录"))throw new Notice("请从右上角菜单重新登录钉钉");
            if(S(r?["error"],"reason")=="confirmation_required")throw new Notice("钉钉要求重新确认这次修改");
            throw new Notice("钉钉请求失败，请检查网络和授权");
        }
        return r;
    }
    // The executor list is scoped to the selected DWS profile. A task's overall
    // completion flag can differ from the current executor's status.
    public async Task<TaskInfo?> Inspect(string id,bool preferredDone=false) {
        if((await List(preferredDone)).Any(row=>row.id==id))return await ReadAssigned(id,preferredDone);
        if((await List(!preferredDone)).Any(row=>row.id==id))return await ReadAssigned(id,!preferredDone);
        return null;
    }
    async Task<TaskInfo?> ReadAssigned(string id,bool done) {
        var r=await Call("todo","+get","--task-id",id);
        var d=r["data"];
        if(!Flag(r,"ok")||d==null||S(d,"taskId")!=id||string.IsNullOrWhiteSpace(id)||d["subject"]==null)
            throw new Notice("未能核实待办详情");
        if(d["executorIds"] is not JsonArray ex || ex.Count==0)return null;
        var creatorId=S(d,"creatorId");
        bool personal=ex.Count==1 && creatorId!="" && ex[0]?.ToString()==creatorId &&
            (d["participantIds"]==null || (d["participantIds"] is JsonArray people && people.All(x=>x?.ToString()==creatorId)));
        var creator=d["creatorInfo"] is JsonObject info ? S(info,"name") : "";
        if(string.IsNullOrWhiteSpace(creator))creator=personal?"我":"未提供";
        var names=(d["executorInfos"] as JsonArray)?.OfType<JsonObject>().Select(x=>S(x,"name"))
            .Where(x=>!string.IsNullOrWhiteSpace(x)).ToArray()??[];
        string executors=names.Length==ex.Count?string.Join("、",names):ex.Count==1?"我":$"包括我在内的 {ex.Count} 人";
        var item=new Todo(id,S(d,"subject"),done,Num(d,"modifiedTime"),Num(d,"dueTime"),creator,executors,personal,ex.Count);
        var files=(d["attachments"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Select(x=>new Attachment(S(x,"fileName"),S(x,"fileType"),Num(x,"fileSize"),S(x,"previewUrl"))).ToArray();
        var priority=Num(d,"priority") switch {10=>"低",20=>"普通",30=>"较高",40=>"紧急",_=>"未设置"};
        var desc=d["description"] is JsonValue v && v.TryGetValue<string>(out var text)?text:"";
        files=Attachment.WithInline(files,item.Title+"\n"+desc);
        Uri? link=null;
        if(d["detailUrl"] is JsonObject urls)
            foreach(var field in new[]{"pcUrl","appUrl"})
                if(Uri.TryCreate(S(urls,field),UriKind.Absolute,out var u)&&u.Scheme=="https"&&
                   u.Host.Equals("n.dingtalk.com",StringComparison.OrdinalIgnoreCase)&&u.IsDefaultPort&&u.UserInfo.Length==0){link=u;break;}
        return new(item,desc,creator,priority,Num(d,"createdTime"),Num(d,"finishTime"),files,link);
    }
    public async Task<List<(string id,string text)>> List(bool done) {
        var items=new List<(string,string)>();
        var seen=new HashSet<string>();
        for(int page=1;page<=40;page++){
            var root=await Call("todo","task","list","--role-types","executor","--status",done?"true":"false","--page",page.ToString(),"--size","20");
            var data=root["result"];
            if(!Flag(root,"success")||data==null||data["hasMore"]==null||Num(data,"page")!=page)
                throw new Notice("清单不完整，请刷新");
            if(data["todoCards"]==null&&!Flag(data,"hasMore"))return items;
            if(data["todoCards"] is not JsonArray cards)throw new Notice("清单格式异常");
            foreach(var c in cards){
                var id=S(c,"taskId");
                if(id==""||!seen.Add(id)) throw new Notice("清单刚发生变化，请刷新");
                items.Add((id,S(c,"subject")));
            }
            if(!Flag(data,"hasMore"))return items;
        }
        throw new Notice("待办超过 40 页，清单不完整");
    }
    readonly Dictionary<string,(Todo? entry,string title,bool done,DateTime since)> cache=new();
    public void Forget(string id)=>cache.Remove(id);
    public async Task<List<Todo>> Load(bool done, Action<List<Todo>,int,int>? report=null){
        var rows=await List(done);
        var ret=new List<Todo>(); int i=0;
        foreach(var (id,title) in rows){
            if(!cache.TryGetValue(id,out var hit)||hit.title!=title||hit.done!=done||DateTime.UtcNow-hit.since>TimeSpan.FromMinutes(12)){
                var t=(await ReadAssigned(id,done))?.Item;
                hit=(t,title,done,DateTime.UtcNow);
                if(t!=null)cache[id]=hit;else cache.Remove(id);
            }
            if(hit.entry is Todo item && item.Done==done)ret.Add(item);
            ++i;
            if(report!=null && (i%4==0||i==1)&&i<rows.Count) report(new(ret),i,rows.Count);
        }
        return ret;
    }
    public static void CheckUnchanged(Todo? live,Todo old) {
        if(live==null) throw new Notice("你已不在这条待办的执行人列表中，已停止修改");
        if(live!=old)throw new Notice("钉钉端已有变化，请刷新后再编辑");
    }
    public async Task<Todo> SaveConfirmed(Todo old,string title,bool done) {
        if((old.Title!=title)==(old.Done!=done)||string.IsNullOrWhiteSpace(title))throw new Notice("一次只修改一个字段");
        if(title!=old.Title && !old.CanRename)throw new Notice("仅可修改自己的个人待办标题");
        CheckUnchanged((await Inspect(old.Id,old.Done))?.Item,old);
        Forget(old.Id);
        try{
            bool executorChange=old.Done!=done && !old.CanRename;
            var result=executorChange
                ?await Call("todo","task","done","--task-id",old.Id,"--status",done?"true":"false")
                :old.Done==done
                  ?await Call("todo","+update","--task-id",old.Id,"--title",title,"--yes")
                  :await Call("todo",done?"+complete":"+reopen","--task-id",old.Id,"--yes");
            var after=(await Inspect(old.Id,done))?.Item;
            if(!Flag(result,executorChange?"success":"ok")||after==null||after.Title!=title||after.Done!=done) throw new Notice("结果不一致");
            return after;
        } catch {throw new Notice("修改未核实，请刷新并核对钉钉");}
    }
    public async Task<Todo> CreateConfirmed(string title) {
        if(string.IsNullOrWhiteSpace(title))throw new Notice("请填写待办标题");
        var me=await Call("contact","user","get-self");
        if(!Flag(me,"success")||me["result"] is not JsonArray arr||arr.Count!=1||
           arr[0]?["orgEmployeeModel"] is not JsonObject employee||S(employee,"userId")!=Who.User||S(employee,"corpId")!=Who.Corp)
            throw new Notice("无法确认当前组织身份，未创建待办");
        try {
            var r=await Call("todo","task","create","--title",title,"--executors",S(employee,"userId"));
            var id=S(r["result"],"taskId");
            if(!Flag(r,"success")||id=="")throw new Notice("未取得任务编号");
            var item=(await Inspect(id))?.Item;
            if(item==null||item.Title!=title||item.Done)throw new Notice("未能确认新待办");
            return item;
        } catch {throw new Notice("新建未核实，请先在钉钉核对，勿重复创建");}
    }
}
