using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace TeleMedia;
public partial class MainWindow
{
    readonly ObservableCollection<MediaTask> mediaTasks=new();
    CancellationTokenSource? mediaCancel;
    bool mediaBusy;
    void InitMedia(){
        MediaGrid.ItemsSource=mediaTasks;
        MediaOutput.Text=Path.GetFileName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)).Equals("publish",StringComparison.OrdinalIgnoreCase)?Path.Combine(Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!.FullName,"Processed"):Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),"TeleMedia");
        MediaMethod.SelectedIndex=0;
        Closing+=(_,e)=>{if(mediaBusy){e.Cancel=true;MessageBox.Show("视频正在处理，请先取消并等待清理完成。","视频处理");}};
    }
    void MediaAddFiles(object sender,RoutedEventArgs e){
        if(mediaBusy)return;
        var d=new OpenFileDialog{Multiselect=true,Filter="视频|*.mp4;*.mkv;*.mov;*.avi;*.wmv;*.webm;*.flv;*.m4v;*.ts|所有文件|*.*"};
        if(d.ShowDialog()==true)AddMediaPaths(d.FileNames);
    }
    async void MediaAddFolder(object sender,RoutedEventArgs e){
        if(mediaBusy)return;
        var d=new OpenFolderDialog();if(d.ShowDialog()==true)await ImportMediaPaths(new[]{d.FolderName});
    }
    async Task ImportMediaPaths(IEnumerable<string> paths){
        if(mediaBusy)return;
        try{var list=await Task.Run(()=>paths.SelectMany(p=>Directory.Exists(p)?Directory.EnumerateFiles(p,"*",new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint}):new[]{p}).Where(p=>extensions.Contains(Path.GetExtension(p))&&File.Exists(p)).ToArray());AddMediaPaths(list);}
        catch(Exception ex){MediaStatus.Text=ex.Message;}
    }
    void AddMediaPaths(IEnumerable<string> paths){
        if(mediaBusy)return;
        foreach(var p in paths.Where(File.Exists).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase)){
            if(mediaTasks.Any(x=>x.Path.Equals(p,StringComparison.OrdinalIgnoreCase)))continue;
            try{var job=jobs.FirstOrDefault(j=>j.Path.Equals(p,StringComparison.OrdinalIgnoreCase));mediaTasks.Add(new MediaTask(p,job?.Caption));}catch(Exception ex){MediaStatus.Text=ex.Message;}
        }
        MediaStatus.Text=$"{mediaTasks.Count} 个待处理文件";
    }
    void MediaFromOversize(object sender,RoutedEventArgs e){
        if(mediaBusy){Status.Text="视频处理进行中";return;}
        var list=jobs.Where(j=>File.Exists(j.Path)&&new FileInfo(j.Path).Length>VideoProcessor.TelegramLimit).Select(j=>j.Path).ToArray();
        AddMediaPaths(list);MediaTab.IsSelected=true;
        if(list.Length==0)MediaStatus.Text="上传队列没有超过 2 GB 的视频，可手动添加。";
    }
    void MediaFromSelected(object sender,RoutedEventArgs e){
        if(mediaBusy)return;
        AddMediaPaths(Queue.SelectedItems.Cast<VideoJob>().Select(j=>j.Path).ToArray());MediaTab.IsSelected=true;
    }
    void MediaChooseOutput(object sender,RoutedEventArgs e){
        if(mediaBusy)return;var d=new OpenFolderDialog();if(d.ShowDialog()==true)MediaOutput.Text=d.FolderName;
    }
    void MediaRemove(object sender,RoutedEventArgs e){if(mediaBusy)return;foreach(var m in MediaGrid.SelectedItems.Cast<MediaTask>().ToList())mediaTasks.Remove(m);MediaStatus.Text=$"{mediaTasks.Count} 个任务";}
    void MediaClear(object sender,RoutedEventArgs e){if(mediaBusy)return;mediaTasks.Clear();MediaStatus.Text="队列已清空，未删除文件";}
    void MediaCancel(object sender,RoutedEventArgs e){if(mediaCancel!=null){mediaCancel.Cancel();MediaStatus.Text="正在取消，保留原视频及已完成的输出…";}}
    void OpenMediaSource(object sender,RoutedEventArgs e){if(MediaGrid.SelectedItem is MediaTask task)OpenPath(task.Path);}
    void OpenMediaResult(object sender,RoutedEventArgs e){if(MediaGrid.SelectedItem is MediaTask task&&task.Result?.Files.FirstOrDefault() is string f)OpenPath(f);}
    void OpenMediaFolder(object sender,RoutedEventArgs e){if(MediaGrid.SelectedItem is MediaTask task&&task.Result?.Files.FirstOrDefault() is string f)OpenPath(System.IO.Path.GetDirectoryName(f)!);else if(Directory.Exists(MediaOutput.Text))OpenPath(MediaOutput.Text);}
    void OpenPath(string path){try{Process.Start(new ProcessStartInfo(path){UseShellExecute=true});}catch(Exception ex){MediaStatus.Text=ex.Message;}}
    async void MediaStart(object sender,RoutedEventArgs e){
        if(mediaBusy||running||scanning){MessageBox.Show("请先停止上传或等待当前扫描结束。","视频处理");return;}
        if(!double.TryParse(MediaTarget.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var gb)&&!double.TryParse(MediaTarget.Text,out gb)){MediaStatus.Text="请输入目标大小，例如 1.9";return;}
        if(!double.IsFinite(gb)||gb<.01||gb>1.99){MediaStatus.Text="普通账号模式：目标大小须在 0.01 至 1.99 GB 之间。";return;}
        long target=(long)(gb*1_000_000_000);
        string method=(MediaMethod.SelectedItem as ComboBoxItem)?.Tag?.ToString()??"libx265";
        string output;try{output=Path.GetFullPath(MediaOutput.Text.Trim());Directory.CreateDirectory(output);}catch(Exception ex){MediaStatus.Text="输出目录无效："+ex.Message;return;}
        var selected=MediaGrid.SelectedItems.Cast<MediaTask>().ToList();
        var list=(selected.Count>0?selected:mediaTasks.ToList()).Where(x=>x.Result==null).ToList();
        if(list.Count==0){MediaStatus.Text="没有待处理的视频；可移除并重新添加以重新处理。";return;}
        bool auto=MediaAutoQueue.IsChecked==true;
        bool replace=MediaReplace.IsChecked==true;
        mediaBusy=true;mediaCancel=new CancellationTokenSource();var ct=mediaCancel.Token;
        MediaStartButton.IsEnabled=false;MediaCancelButton.IsEnabled=true;MediaMethod.IsEnabled=false;MediaTarget.IsEnabled=false;MediaOutput.IsEnabled=false;MediaAutoQueue.IsEnabled=false;MediaReplace.IsEnabled=false;
        int done=0,failed=0;
        try{
            foreach(var task in list){
                if(ct.IsCancellationRequested)break;
                task.State="正在读取视频信息";MediaGrid.Items.Refresh();MediaProgress.Value=0;
                try{
                    var info=await VideoProcessor.Probe(task.Path,ct);
                    task.Info=$"{info.Codec.ToUpperInvariant()} · {info.Width}×{info.Height} · {TimeSpan.FromSeconds(info.Duration).ToString(@"hh\:mm\:ss")} · {info.FrameRate} fps";
                    var progress=new Progress<ProcessProgress>(p=>{if(!mediaBusy||ct.IsCancellationRequested||task.Result!=null)return;task.State=$"{p.Percent:F1}% · {p.Detail}";MediaProgress.Value=p.Percent;MediaStatus.Text=$"{done+failed+1}/{list.Count} · {task.Name} · {p.Detail}";MediaGrid.Items.Refresh();});
                    string encoder=method,gpuProfile="speed";int sep=method.IndexOf(':');if(sep>0){encoder=method[..sep];gpuProfile=method[(sep+1)..];}
                    var result=method=="split"?await VideoProcessor.Split(task.Path,output,target,progress,ct):await VideoProcessor.Compress(task.Path,output,target,encoder,progress,ct,gpuProfile);
                    task.Result=result;task.ResultText=$"{result.Files.Length} 个 · {result.Bytes/1e9:F3} GB · {100.0*(1-result.Bytes/(double)task.Size):F1}% 节省";
                    var okState=result.Method=="已符合目标，无需压缩"||result.Method=="已符合目标，无需分割"?result.Method:"完成 · 已检查文件大小";
                    task.State=okState;
                    done++;
                    if(auto){
                        try{await AddProcessedToQueue(task,replace);}
                        catch(Exception qex){LogError("AddProcessedToQueue",qex);task.State=$"{okState}（加入上传队列失败：{qex.Message}）";}
                    }
                }catch(OperationCanceledException){task.State="已取消（原视频保留）";break;}
                catch(Exception ex){LogError("MediaStart",ex);task.State="失败："+ex.Message;failed++;}
                finally{MediaGrid.Items.Refresh();}
            }
        }finally{
            mediaBusy=false;mediaCancel.Dispose();mediaCancel=null;MediaStartButton.IsEnabled=true;MediaCancelButton.IsEnabled=false;MediaMethod.IsEnabled=true;MediaTarget.IsEnabled=true;MediaOutput.IsEnabled=true;MediaAutoQueue.IsEnabled=true;MediaReplace.IsEnabled=true;
            MediaStatus.Text=$"处理结束：成功 {done} 项，失败 {failed} 项"+(ct.IsCancellationRequested?"，已取消剩余任务":"")+"。原视频未删除。";if(done==list.Count)MediaProgress.Value=100;
            Summary.Text=$"{jobs.Count} 个任务";
        }
    }
    async Task AddProcessedToQueue(MediaTask task,bool replace){
        var r=task.Result;if(r==null)return;
        Queue.CommitEdit();Queue.CommitEdit();
        var original=jobs.FirstOrDefault(j=>j.Path.Equals(task.Path,StringComparison.OrdinalIgnoreCase));
        var added=new List<VideoJob>();
        for(int i=0;i<r.Files.Length;i++){
            string file=r.Files[i];if(jobs.Any(j=>j.Path.Equals(file,StringComparison.OrdinalIgnoreCase)))continue;
            var j=new VideoJob(file){Caption=r.Files.Length==1?task.Caption:$"{task.Caption} · 第 {i+1}/{r.Files.Length} 段"};
            await Task.Run(()=>j.Probe(false));added.Add(j);
        }
        foreach(var j in added)jobs.Add(j);
        if(replace&&original!=null&&!r.Files.Any(x=>x.Equals(task.Path,StringComparison.OrdinalIgnoreCase))&&r.Files.All(f=>jobs.Any(j=>j.Path.Equals(f,StringComparison.OrdinalIgnoreCase))))jobs.Remove(original);
        SaveJobs();Summary.Text=$"{jobs.Count} 个任务";
    }
    async void MediaQueueResults(object sender,RoutedEventArgs e){
        if(mediaBusy||running||scanning){MediaStatus.Text="请先停止其他任务";return;}
        var list=MediaGrid.SelectedItems.Cast<MediaTask>().Where(x=>x.Result!=null).ToList();
        if(list.Count==0){MediaStatus.Text="请选择已经处理完成的视频";return;}
        try{
            foreach(var task in list)await AddProcessedToQueue(task,MediaReplace.IsChecked==true);
            MediaStatus.Text="已加入上传队列；原视频仍在本地。";
        }catch(Exception ex){LogError("MediaQueueResults",ex);MediaStatus.Text="加入上传队列失败："+ex.Message;}
    }
}
internal sealed class MediaTask
{
    public string Path{get;} public string Name=>System.IO.Path.GetFileName(Path);
    public string Caption{get;} public long Size{get;} public string SizeText=>$"{Size/1e9:F3} GB";
    public string Info{get;set;}="等待分析";public string State{get;set;}="待处理";public string ResultText{get;set;}="";public ProcessResult? Result{get;set;}
    public MediaTask(string path,string? caption){Path=path;Size=new FileInfo(path).Length;Caption=caption??System.IO.Path.GetFileNameWithoutExtension(path);}
}
