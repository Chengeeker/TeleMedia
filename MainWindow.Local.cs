using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Data.Sqlite;

namespace TeleMedia;
public partial class MainWindow
{
    void InitLocalDb(){using var c=Db();using var q=c.CreateCommand();q.CommandText="CREATE TABLE IF NOT EXISTS local_sent(target TEXT,hash TEXT,state TEXT,PRIMARY KEY(target,hash));";q.ExecuteNonQuery();}
    string LocalKnown(string target,string hash){using var c=Db();using var q=c.CreateCommand();q.CommandText="SELECT state FROM local_sent WHERE target=$t AND hash=$h";q.Parameters.AddWithValue("$t",target);q.Parameters.AddWithValue("$h",hash);return q.ExecuteScalar()?.ToString()??"";}
    void LocalRecord(string target,string hash,string state){using var c=Db();using var q=c.CreateCommand();q.CommandText="INSERT OR REPLACE INTO local_sent VALUES($t,$h,$s)";q.Parameters.AddWithValue("$t",target);q.Parameters.AddWithValue("$h",hash);q.Parameters.AddWithValue("$s",state);q.ExecuteNonQuery();}
    async Task StartLocal(){
        if(running||scanning){MessageBox.Show("正在导入或执行任务，请等待当前操作结束。","暂不能启动");return;}
        Queue.CommitEdit();Queue.CommitEdit();
        var target=LocalTarget.Text.Trim();
        if(target.Length==0){Status.Text="请为目标聊天填写一个固定标记，例如 收藏夹；以后向同一个聊天发送时使用相同标记。";MessageBox.Show(Status.Text,"请填写目标聊天标记");LocalTarget.Focus();return;}
        if(jobs.Count==0){Status.Text="请先添加视频";MessageBox.Show(Status.Text,"没有待上传视频");return;}
        if(MessageBox.Show("请确认 AyuGram / Telegram 已打开正确目标聊天，且聊天输入框为空。\n\n本次会逐个发送视频及标题；运行中不要切换窗口或聊天。发送后需人工确认上传完成，不会自动删除本地文件。\n\n开始发送？","确认批量发送",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        running=true;pause=false;Queue.IsReadOnly=true;LocalMode.IsEnabled=false;LocalTarget.IsEnabled=false;
        try{
            InitLocalDb();var client=new LocalClient();var original=AsDocument.IsChecked==true;
            foreach(var j in jobs.ToList()){
                if(pause)break;if(!jobs.Contains(j))continue;
                if(j.State.StartsWith("已发送")||j.State.StartsWith("已存在"))continue;
                active=j;bool submitted=false;string hash="";
                try{
                    if(!File.Exists(j.Path)||string.IsNullOrWhiteSpace(j.Caption))throw new Exception("文件不存在或标题为空"); if(new FileInfo(j.Path).Length>VideoProcessor.TelegramLimit){j.State="超过 2 GB · 请压缩或分割";continue;}
                    j.State="校验文件";Queue.Items.Refresh();
                    hash=await Task.Run(()=>VideoJob.Hash(j.Path));if(pause||!jobs.Contains(j)){j.State="已暂停";break;}
                    var known=LocalKnown(target,hash);
                    if(known=="sent"){j.State="已存在（本地确认记录）";continue;}
                    if(known=="unknown"){j.State="待核验：请确认客户端内是否已上传";continue;}
                    j.State="正在填写视频说明";Queue.Items.Refresh();
                    await client.Prepare(j.Path,j.Caption,original);
                    if(pause||!jobs.Contains(j)){j.State="已暂停，未发送";try{await client.CancelPreviewForTest();}catch{Status.Text="已停止发送，请关闭客户端残留的预览。";}break;}LocalRecord(target,hash,"unknown");submitted=true;
                    await client.SendPrepared();
                    j.State="已交给客户端 · 待核验";
                    await Task.Delay(750);
                }catch(Exception ex){
                    j.State=(submitted?"待核验：":"已暂停：")+ex.Message;Status.Text=j.State;pause=true;MessageBox.Show(j.State,"批量上传已暂停",MessageBoxButton.OK,MessageBoxImage.Warning);break;
                }finally{active=null;Queue.Items.Refresh();SaveJobs();Summary.Text=$"{jobs.Count} 个任务 · 待确认 {jobs.Count(x=>x.State.Contains("待核验"))} 项";}
            }
            if(!pause)Status.Text="本轮本地操作结束，请在客户端确认实际上传情况。";
        }catch(Exception ex){Status.Text=ex.Message;MessageBox.Show(ex.Message,"无法启动本地上传",MessageBoxButton.OK,MessageBoxImage.Warning);}
        finally{running=false;active=null;Queue.IsReadOnly=false;LocalMode.IsEnabled=true;LocalTarget.IsEnabled=true;SaveJobs();}
    }
    async void ConfirmLocalUpload(object sender,RoutedEventArgs e){
        if(running||scanning){MessageBox.Show("正在导入或执行任务，请等待当前操作结束。","暂不能启动");return;}var target=LocalTarget.Text.Trim();
        if(target.Length==0){Status.Text="请填写对应的目标聊天标记";return;}
        var list=Queue.SelectedItems.Cast<VideoJob>().ToList();if(list.Count==0)return;
        if(MessageBox.Show("仅当你已在聊天中确认选中的视频全部上传成功时才继续。此操作只记录成功，不会删除文件。","确认实际上传",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
        InitLocalDb();foreach(var j in list){try{if(!File.Exists(j.Path))continue;var h=await Task.Run(()=>VideoJob.Hash(j.Path));if(LocalKnown(target,h)!="unknown")continue;LocalRecord(target,h,"sent");j.State="已发送 · 人工确认";}catch(Exception ex){Status.Text=ex.Message;MessageBox.Show(ex.Message,"无法启动本地上传",MessageBoxButton.OK,MessageBoxImage.Warning);}}
        Queue.Items.Refresh();SaveJobs();
    }
}
