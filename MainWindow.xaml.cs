using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using QRCoder;
using static TeleMedia.TdClient;

namespace TeleMedia;
public partial class MainWindow : Window
{
    readonly string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TeleMedia");
    readonly ObservableCollection<VideoJob> jobs=new(), history=new();
    readonly Dictionary<long,JsonObject> sendResults=new();
    readonly Dictionary<long,Chat> chats=new();
    readonly HashSet<string> extensions=new(StringComparer.OrdinalIgnoreCase){".mp4",".mkv",".mov",".avi",".wmv",".webm",".flv",".m4v",".ts"};
    TdClient? td; bool ready,running,pause,scanning,connecting; string authState=""; long account;
    VideoJob? active; long activeFile; Stopwatch timer=new();
    readonly List<(long Chat,long Id,string Caption)> edited=new();
    public MainWindow(){
        InitializeComponent(); Directory.CreateDirectory(root); Queue.ItemsSource=jobs; History.ItemsSource=history; InitDb(); LoadJobs(); ApplyMode(); InitMedia(); var targetFile=Path.Combine(root,"local-target.txt"); if(File.Exists(targetFile)) LocalTarget.Text=File.ReadAllText(targetFile); Summary.Text=$"{jobs.Count} 个任务";
        try{var p=Path.Combine(root,"credentials.bin"); if(File.Exists(p)){var json=JsonNode.Parse(Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(p),null,DataProtectionScope.CurrentUser)));ApiId.Text=S(json,"id");ApiHash.Password=S(json,"hash");}}catch{Status.Text="本地凭据无法恢复，请重新填写。";}
        Closing+=(_,_)=>{try{SaveJobs();}catch(Exception ex){LogError("Closing.SaveJobs",ex);}try{File.WriteAllText(Path.Combine(root,"local-target.txt"),LocalTarget.Text);}catch(Exception ex){LogError("Closing.LocalTarget",ex);}td?.Dispose();};
    }
    void LogError(string context,Exception ex){try{Directory.CreateDirectory(root);File.AppendAllText(Path.Combine(root,"error.log"),$"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}: {ex}\r\n");}catch{}}
    SqliteConnection Db(){Directory.CreateDirectory(root);var cs=new SqliteConnectionStringBuilder{DataSource=Path.Combine(root,"queue.db"),Mode=SqliteOpenMode.ReadWriteCreate,Pooling=false,DefaultTimeout=5}.ToString();var c=new SqliteConnection(cs);c.Open();return c;}
    void InitDb(){using var c=Db();using var q=c.CreateCommand();q.CommandText="CREATE TABLE IF NOT EXISTS sent(account INTEGER, chat INTEGER, hash TEXT, state TEXT, message INTEGER, PRIMARY KEY(account,chat,hash)); CREATE TABLE IF NOT EXISTS queue(path TEXT PRIMARY KEY, caption TEXT);";q.ExecuteNonQuery();}
    void LoadJobs(){using var c=Db();using var q=c.CreateCommand();q.CommandText="SELECT path,caption FROM queue";using var r=q.ExecuteReader();while(r.Read())if(File.Exists(r.GetString(0)))jobs.Add(new VideoJob(r.GetString(0)){Caption=r.GetString(1),State=new FileInfo(r.GetString(0)).Length>VideoProcessor.TelegramLimit?"超过 2 GB · 请压缩或分割":"待重新确认"});}
    void SaveJobs(){using var c=Db();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;q.CommandText="DELETE FROM queue";q.ExecuteNonQuery();foreach(var j in jobs.Where(j=>!j.State.StartsWith("已发送")&&!j.State.StartsWith("已存在"))){q.CommandText="INSERT OR REPLACE INTO queue VALUES($p,$c)";q.Parameters.Clear();q.Parameters.AddWithValue("$p",j.Path);q.Parameters.AddWithValue("$c",j.Caption);q.ExecuteNonQuery();}tx.Commit();}
    string Known(long chat,string hash){using var c=Db();using var q=c.CreateCommand();q.CommandText="SELECT state FROM sent WHERE account=$a AND chat=$c AND hash=$h";q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",chat);q.Parameters.AddWithValue("$h",hash);return q.ExecuteScalar()?.ToString()??"";}
    void Record(long chat,string hash,string state,long message=0){using var c=Db();using var q=c.CreateCommand();q.CommandText="INSERT OR REPLACE INTO sent VALUES($a,$c,$h,$s,$m)";q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",chat);q.Parameters.AddWithValue("$h",hash);q.Parameters.AddWithValue("$s",state);q.Parameters.AddWithValue("$m",message);q.ExecuteNonQuery();}
    static JsonObject Fmt(string s)=>Obj("formattedText",("text",s),("entities",new JsonArray()));
    async void Connect(object sender,RoutedEventArgs e){if(connecting||td!=null)return;try{
        if(!int.TryParse(ApiId.Text,out int api)||api<=0||ApiHash.Password.Length!=32)throw new Exception("请输入自己的 Telegram API ID 和 API Hash。");
        connecting=true;Status.Text="正在初始化 TDLib...";
        var config=new JsonObject{["id"]=ApiId.Text,["hash"]=ApiHash.Password};File.WriteAllBytes(Path.Combine(root,"credentials.bin"),ProtectedData.Protect(Encoding.UTF8.GetBytes(config.ToJsonString()),null,DataProtectionScope.CurrentUser));
        td=new TdClient();td.Update+=u=>Dispatcher.BeginInvoke(new Action(()=>OnUpdate(u)));
        var state=await td.Call(Obj("getAuthorizationState"));await HandleAuth(state);
    }catch(Exception ex){Status.Text=ex.Message;td?.Dispose();td=null;}finally{connecting=false;}}
    async Task HandleAuth(JsonNode? a){if(td==null)return;var next=S(a,"@type");if(next==authState&&next!="authorizationStateWaitOtherDeviceConfirmation")return;authState=next;Status.Text="登录状态："+next;
        switch(next){
        case "authorizationStateWaitTdlibParameters":
            var keyPath=Path.Combine(root,"dbkey.bin");byte[] key;
            if(File.Exists(keyPath))key=ProtectedData.Unprotect(File.ReadAllBytes(keyPath),null,DataProtectionScope.CurrentUser);
            else{key=RandomNumberGenerator.GetBytes(32);File.WriteAllBytes(keyPath,ProtectedData.Protect(key,null,DataProtectionScope.CurrentUser));}
            await td.Call(Obj("setTdlibParameters",("database_directory",Path.Combine(root,"tdlib")),("files_directory",Path.Combine(root,"media")),("database_encryption_key",Convert.ToBase64String(key)),("use_file_database",true),("use_chat_info_database",true),("use_message_database",true),("api_id",int.Parse(ApiId.Text)),("api_hash",ApiHash.Password),("system_language_code","zh"),("device_model","Windows PC"),("system_version",Environment.OSVersion.VersionString),("application_version","0.1.0")));break;
        case "authorizationStateWaitPhoneNumber":Status.Text="点击二维码登录，或在验证框输入手机号。";AuthPrompt.Text="输入含国家区号的手机号（如 +86），或使用二维码。";break;
        case "authorizationStateWaitOtherDeviceConfirmation":
            var link=S(a,"link");using(var data=QRCodeGenerator.GenerateQrCode(link,QRCodeGenerator.ECCLevel.M)){using var qr=new PngByteQRCode(data);using var ms=new MemoryStream(qr.GetGraphic(6));var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=ms;image.EndInit();QrImage.Source=image;}Status.Text="请用已登录的 Telegram 扫码确认";break;
        case "authorizationStateWaitCode":AuthPrompt.Text="输入 Telegram 发来的验证码";break;
        case "authorizationStateWaitPassword":AuthPrompt.Text="输入二次验证密码";break;
        case "authorizationStateReady":ready=true;QrImage.Source=null;var me=await td.Call(Obj("getMe"));account=L(me,"id");Status.Text="已连接 · "+S(me,"first_name");await td.Call(Obj("createPrivateChat",("user_id",account),("force",false)));await LoadChats();break;
        default:AuthPrompt.Text="当前授权状态："+next+"。如遇邮箱验证等特殊流程，请使用官方客户端检查账号。";break;
        }
    }
    async void QrLogin(object sender,RoutedEventArgs e){try{if(td==null)throw new Exception("请先连接");await td.Call(Obj("requestQrCodeAuthentication",("other_user_ids",new JsonArray())));}catch(Exception ex){Status.Text=ex.Message;}}
    async void SubmitAuth(object sender,RoutedEventArgs e){try{if(td==null)return;var v=AuthValue.Password;AuthValue.Clear();var q=authState switch{
        "authorizationStateWaitPhoneNumber"=>Obj("setAuthenticationPhoneNumber",("phone_number",v)),
        "authorizationStateWaitCode"=>Obj("checkAuthenticationCode",("code",v)),
        "authorizationStateWaitPassword"=>Obj("checkAuthenticationPassword",("password",v)),
        _=>throw new Exception("当前状态不接受此验证")};await td.Call(q);}catch(Exception ex){Status.Text=ex.Message;}}
    async void OnUpdate(JsonObject u){try{switch(S(u,"@type")){
        case "updateAuthorizationState":await HandleAuth(u["authorization_state"]);break;
        case "updateMessageSendSucceeded":case "updateMessageSendFailed":sendResults[L(u,"old_message_id")]=u;break;
        case "updateFile":var f=u["file"];if(active!=null&&L(f,"id")==activeFile){var bytes=L(f?["remote"],"uploaded_size");double speed=bytes/Math.Max(1,timer.Elapsed.TotalSeconds)/1048576;active.State=$"上传中 {100.0*bytes/Math.Max(1,active.Size):F1}% · {speed:F2} MB/s";Queue.Items.Refresh();}break;
    }}catch(Exception ex){Status.Text=ex.Message;}}
    async Task LoadChats(){if(!ready||td==null)return;var previous=(Target.SelectedItem as Chat)?.Id;var main=Obj("chatListMain");
        try{await td.Call(Obj("loadChats",("chat_list",main),("limit",100)));}catch(TdError){}
        var r=await td.Call(Obj("getChats",("chat_list",Obj("chatListMain")),("limit",100)));chats.Clear();
        foreach(var id in (r["chat_ids"] as JsonArray??new JsonArray())){if(id==null)continue;long cid=id.GetValue<long>();var chat=await td.Call(Obj("getChat",("chat_id",cid)));chats[cid]=new Chat(cid,S(chat,"title"));}
        if(!chats.ContainsKey(account))chats[account]=new Chat(account,"收藏夹");
        Target.ItemsSource=chats.Values.ToList();Target.SelectedItem=chats.GetValueOrDefault(previous??account)??chats.Values.FirstOrDefault();
    }
    async void RefreshChats(object sender,RoutedEventArgs e){try{await LoadChats();}catch(Exception ex){Status.Text=ex.Message;}}
    async void OnDrop(object sender,DragEventArgs e){if(e.Data.GetData(DataFormats.FileDrop) is string[] paths){if(MediaTab.IsSelected)await ImportMediaPaths(paths);else await Import(paths);}}
    async void AddFiles(object sender,RoutedEventArgs e){var d=new OpenFileDialog{Multiselect=true,Filter="视频文件|*.mp4;*.mkv;*.mov;*.avi;*.wmv;*.webm;*.flv;*.m4v;*.ts|所有文件|*.*"};if(d.ShowDialog()==true)await Import(d.FileNames);}
    async void AddFolder(object sender,RoutedEventArgs e){var d=new OpenFolderDialog();if(d.ShowDialog()==true)await Import(new[]{d.FolderName});}
    async Task Import(IEnumerable<string> paths){if(scanning||running||mediaBusy)return;scanning=true;try{
        var prefer=PreferMetadata.IsChecked==true;var old=jobs.Select(j=>j.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found=await Task.Run(()=>paths.SelectMany(p=>Directory.Exists(p)?Directory.EnumerateFiles(p,"*",new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint}):new[]{p}).Where(p=>extensions.Contains(Path.GetExtension(p))&&File.Exists(p)).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).Where(p=>!old.Contains(p)).ToList());
        foreach(var p in found){var j=new VideoJob(p);await Task.Run(()=>j.Probe(prefer));if(j.Size>VideoProcessor.TelegramLimit)j.State="超过 2 GB · 请压缩或分割";jobs.Add(j);}
        SaveJobs();Summary.Text=$"{jobs.Count} 个任务";
    }catch(Exception ex){Status.Text=ex.Message;}finally{scanning=false;}}
        void QueueKeys(object sender,System.Windows.Input.KeyEventArgs e){
        if(e.OriginalSource is System.Windows.Controls.TextBox)return;
        if(e.Key==System.Windows.Input.Key.A&&(System.Windows.Input.Keyboard.Modifiers&System.Windows.Input.ModifierKeys.Control)!=0){Queue.SelectAll();e.Handled=true;}
        else if(e.Key==System.Windows.Input.Key.Delete){RemoveSelected(sender,new RoutedEventArgs());e.Handled=true;}
    }
    void RemoveSelected(object sender,RoutedEventArgs e){RemoveQueueItems(Queue.SelectedItems.Cast<VideoJob>().ToList(),false);}
    void ClearQueue(object sender,RoutedEventArgs e){RemoveQueueItems(jobs.ToList(),true);}
    void RemoveQueueItems(List<VideoJob> items,bool all){
        if(items.Count==0){Status.Text="请先选中需要移除的任务。";return;}
        if(scanning){MessageBox.Show("正在扫描或导入，请在当前扫描结束后移除。","任务管理");return;}
        if(all&&MessageBox.Show($"清空 {items.Count} 个队列任务？仅移除列表记录，不删除本地文件，不撤回已发送消息。","清空队列",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        if(all)pause=true;
        bool current=active!=null&&items.Contains(active);
        if(current)pause=true;
        foreach(var j in items)jobs.Remove(j);
        SaveJobs();Summary.Text=$"{jobs.Count} 个任务";
        Status.Text=$"已移除 {items.Count} 项（仅队列，不删除文件）"+(current?"；当前任务将在安全节点停止，已提交客户端的上传需在客户端取消。":"");
    }
    void PauseUpload(object sender,RoutedEventArgs e){pause=true;Status.Text=running?"已请求停止后续发送；已提交客户端的任务请在客户端取消。":"队列已停止，可移除任务。";}
    void ModeChanged(object sender,RoutedEventArgs e){if(IsLoaded)ApplyMode();}
    void ApplyMode(){bool local=LocalMode.IsChecked==true;ApiTargetPanel.Visibility=local?Visibility.Collapsed:Visibility.Visible;LocalHint.Visibility=local?Visibility.Visible:Visibility.Collapsed;LocalTarget.IsEnabled=local;ConfirmLocal.Visibility=local?Visibility.Visible:Visibility.Collapsed;AutoDelete.IsEnabled=!local;if(local)AutoDelete.IsChecked=false;Status.Text=local?"本地模式：无需 API、无需重新登录":"独立 API 模式：请在账号设置连接";}
    void RetryFailed(object sender,RoutedEventArgs e){if(running)return;foreach(var j in jobs.Where(j=>j.State.StartsWith("失败")))j.State="等待上传";Queue.Items.Refresh();}
    async void StartUpload(object sender,RoutedEventArgs e){if(mediaBusy){MessageBox.Show("请先结束视频处理。","上传");return;}
        if(LocalMode.IsChecked==true){await StartLocal();return;} if(running||scanning||!ready||td==null||Target.SelectedItem is not Chat chat){Status.Text="请先登录并选择聊天。";return;}
        Queue.CommitEdit();Queue.CommitEdit();var delete=AutoDelete.IsChecked==true;var document=AsDocument.IsChecked==true;
        if(delete&&MessageBox.Show("成功发送并核验文件信息后移入回收站。仍建议保留重要视频的独立备份。继续？","确认清理",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
        running=true;pause=false;Queue.IsReadOnly=true;Target.IsEnabled=false;
        try{foreach(var j in jobs.ToList()){
            if(pause)break;if(!jobs.Contains(j))continue;if(j.State.StartsWith("已发送")||j.State.StartsWith("已存在"))continue;
            active=j;activeFile=0;timer.Restart();j.State="计算文件哈希...";Queue.Items.Refresh();
            string hash="";bool submitted=false;
            try{
                if(!File.Exists(j.Path))throw new Exception("本地文件不存在"); if(new FileInfo(j.Path).Length>VideoProcessor.TelegramLimit){j.State="超过 2 GB · 请压缩或分割";continue;}
                if(string.IsNullOrWhiteSpace(j.Caption))throw new Exception("标题不能为空");
                var size=new FileInfo(j.Path).Length;var modified=File.GetLastWriteTimeUtc(j.Path);j.Size=size;await Task.Run(()=>j.Probe(false));
                hash=await Task.Run(()=>VideoJob.Hash(j.Path));if(pause||!jobs.Contains(j)){j.State="已暂停";break;}
                var known=Known(chat.Id,hash);
                if(known=="sent"){j.State="已存在（本应用上传记录）";continue;}
                if(known=="unknown"){j.State="待核查：上次发送结果不明";continue;}
                var file=Obj("inputFileLocal",("path",j.Path));
                bool video=!document&&j.Compatible;
                var content=video?Obj("inputMessageVideo",("video",file),("duration",j.Duration),("width",j.Width),("height",j.Height),("supports_streaming",true),("caption",Fmt(j.Caption))):Obj("inputMessageDocument",("document",file),("disable_content_type_detection",true),("caption",Fmt(j.Caption)));
                if(pause||!jobs.Contains(j)){j.State="已暂停";break;}Record(chat.Id,hash,"unknown");submitted=true;
                JsonObject msg;try{msg=await td.Call(Obj("sendMessage",("chat_id",chat.Id),("input_message_content",content)));}catch(TdError ex){Record(chat.Id,hash,"failed");submitted=false;throw new Exception("Telegram 拒绝发送请求："+ex.Message);}
                JsonObject final=msg;
                for(int attempt=0;;attempt++){
                    var id=L(final,"id");Record(chat.Id,hash,"unknown",id);
                    var media=final["content"]?[video?"video":"document"];activeFile=L(media?[video?"video":"document"],"id");timer.Restart();
                    if(final["sending_state"]==null)break;
                    j.State="已提交，等待服务器确认";Queue.Items.Refresh();
                    if(S(final["sending_state"],"@type")!="messageSendingStateFailed"){
                        var deadline=DateTime.UtcNow.AddHours(12);
                        while(!sendResults.ContainsKey(id)&&DateTime.UtcNow<deadline)await Task.Delay(500);
                        if(!sendResults.Remove(id,out var update))throw new Exception("服务器确认超时，不自动重发");
                        final=(JsonObject)update["message"]!;
                    }
                    var failed=final["sending_state"];
                    if(S(failed,"@type")!="messageSendingStateFailed")break;
                    if(attempt>=5||S(failed,"can_retry")!="true"||L(failed,"required_paid_message_star_count")>0)throw new Exception("重试不可用或已达上限，需人工核查");
                    double.TryParse(S(failed,"retry_after"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var after);
                    var wait=Math.Max(Math.Max(5,after),new[]{5,15,30,60,120}[attempt]);
                    j.State=$"第 {attempt+1} 次重试，等待 {wait:F0} 秒";Queue.Items.Refresh();
                    await Task.Delay(TimeSpan.FromSeconds(wait));
                    var resent=await td.Call(Obj("resendMessages",("chat_id",chat.Id),("message_ids",new JsonArray(JsonValue.Create(L(final,"id"))))));
                    if((resent["messages"] as JsonArray)?.FirstOrDefault() is not JsonObject newMessage)throw new Exception("无法重试，需人工核查");
                    final=newMessage;
                }
                var remoteId=L(final,"id");var verified=await td.Call(Obj("getMessage",("chat_id",chat.Id),("message_id",remoteId)));
                var vmedia=verified["content"]?[video?"video":"document"];var vfile=vmedia?[video?"video":"document"];
                if(L(verified,"chat_id")!=chat.Id||L(vfile,"size")!=size||S(verified["content"]?["caption"],"text")!=j.Caption)throw new Exception("远端文件或标题尚未核验");
                Record(chat.Id,hash,"sent",remoteId);j.State="已发送";
                if(delete){try{if(File.Exists(j.Path)&&new FileInfo(j.Path).Length==size&&File.GetLastWriteTimeUtc(j.Path)==modified&&await Task.Run(()=>VideoJob.Hash(j.Path))==hash){Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(j.Path,Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);j.State="已发送 · 已移入回收站";}else j.State="已发送 · 本地有变化，未删除";}catch(Exception ex){j.State="已发送 · 清理失败："+ex.Message;}}
            }catch(Exception ex){j.State=(submitted?"待核查：":"失败：")+ex.Message;}
            finally{active=null;Queue.Items.Refresh();SaveJobs();}
        }}finally{running=false;active=null;Queue.IsReadOnly=false;Target.IsEnabled=true;Summary.Text="本轮队列结束";}
    }
    async void ScanHistory(object sender,RoutedEventArgs e){if(!ready||td==null||Target.SelectedItem is not Chat chat||scanning){Status.Text="历史扫描暂需独立 API 模式";return;}scanning=true;history.Clear();try{long from=0;var seen=new HashSet<long>();int count=0;while(true){
        var r=await td.Call(Obj("getChatHistory",("chat_id",chat.Id),("from_message_id",from),("offset",0),("limit",100),("only_local",false)));
        var arr=r["messages"] as JsonArray;if(arr==null||arr.Count==0)break;long last=from;
        foreach(var m in arr){long id=L(m,"id");last=id;if(!seen.Add(id))continue;count++;var c=m?["content"];var type=S(c,"@type");if(type!="messageVideo"&&type!="messageDocument")continue;if(!string.IsNullOrWhiteSpace(S(c?["caption"],"text")))continue;var name=S(c?[type=="messageVideo"?"video":"document"],"file_name");if(string.IsNullOrWhiteSpace(name)||!extensions.Contains(Path.GetExtension(name)))continue;history.Add(new VideoJob(name,false){ChatId=chat.Id,MessageId=id,State="待确认"});}
        Status.Text=$"已扫描 {count} 条，发现 {history.Count} 个空标题";if(last==from||last==0)break;from=last;await Task.Delay(150);
    }}catch(Exception ex){Status.Text=ex.Message;}finally{scanning=false;}}
    async void ApplyHistory(object sender,RoutedEventArgs e){if(td==null||scanning)return;History.CommitEdit();History.CommitEdit();var chosen=History.SelectedItems.Cast<VideoJob>().ToList();if(chosen.Count==0)return;if(MessageBox.Show($"为 {chosen.Count} 条历史消息添加说明？","确认",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;scanning=true;
        try{foreach(var j in chosen){try{var m=await td.Call(Obj("getMessage",("chat_id",j.ChatId),("message_id",j.MessageId)));var original=S(m["content"]?["caption"],"text");if(!string.IsNullOrWhiteSpace(original)||string.IsNullOrWhiteSpace(j.Caption)){j.State="跳过";continue;}
            await td.Call(Obj("editMessageCaption",("chat_id",j.ChatId),("message_id",j.MessageId),("caption",Fmt(j.Caption))));edited.Add((j.ChatId,j.MessageId,j.Caption));j.State="已修改";
        }catch(Exception ex){j.State="失败："+ex.Message;}History.Items.Refresh();await Task.Delay(500);}}finally{scanning=false;}}
    async void UndoHistory(object sender,RoutedEventArgs e){if(td==null||scanning||edited.Count==0)return;if(MessageBox.Show("撤销本次添加的标题？只撤销未被其他操作修改的说明。","确认",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;scanning=true;try{foreach(var item in edited.ToList()){try{var m=await td.Call(Obj("getMessage",("chat_id",item.Chat),("message_id",item.Id)));if(S(m["content"]?["caption"],"text")!=item.Caption)continue;await td.Call(Obj("editMessageCaption",("chat_id",item.Chat),("message_id",item.Id),("caption",Fmt(""))));edited.Remove(item);}catch(Exception ex){Status.Text=ex.Message;}}}finally{scanning=false;}}
}
public record Chat(long Id,string Name);
public class VideoJob{
    public string Path{get;set;} public string Name=>System.IO.Path.GetFileName(Path);public string Caption{get;set;} public long Size{get;set;}public string SizeText=>Size==0?"":$"{Size/1048576.0:F1} MB";public string State{get;set;}="等待上传";public int Width,Height,Duration;public bool Compatible;public long ChatId,MessageId;
    public VideoJob(string path,bool local=true){Path=path;Caption=System.IO.Path.GetFileNameWithoutExtension(path);if(local&&File.Exists(path))Size=new FileInfo(path).Length;}
    public static string Hash(string path){using var f=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(f));}
    public void Probe(bool prefer){try{var psi=new ProcessStartInfo("ffprobe"){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true};foreach(var s in new[]{"-v","error","-show_format","-show_streams","-of","json",Path})psi.ArgumentList.Add(s);using var p=Process.Start(psi)!;var error=p.StandardError.ReadToEndAsync();var text=p.StandardOutput.ReadToEnd();if(!p.WaitForExit(10000)){p.Kill();return;}var n=JsonNode.Parse(text);var format=n?["format"];var title=S(format?["tags"],"title");if(prefer&&!string.IsNullOrWhiteSpace(title))Caption=title.Trim();double.TryParse(S(format,"duration"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var d);Duration=(int)Math.Min(int.MaxValue,Math.Max(0,d));var v=(n?["streams"] as JsonArray)?.FirstOrDefault(s=>S(s,"codec_type")=="video");Width=(int)L(v,"width");Height=(int)L(v,"height");Compatible=System.IO.Path.GetExtension(Path).Equals(".mp4",StringComparison.OrdinalIgnoreCase)&&S(v,"codec_name")=="h264"&&Width>0&&Height>0;}catch{Compatible=false;}}
}
