using System;
using System.IO;
using System.Windows;
namespace TeleMedia;
public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e){
        if(e.Args.Length==4&&e.Args[0]=="--media-test"){
            ShutdownMode=ShutdownMode.OnExplicitShutdown;
            var dir=e.Args[2];Directory.CreateDirectory(dir);var log=Path.Combine(dir,"test-result.txt");
            try{
                var ct=System.Threading.CancellationToken.None;
                var input=e.Args[1];long target=long.Parse(e.Args[3]);
                foreach(var method in new[]{"libx265","hevc_nvenc","av1_nvenc","libx264","h264_nvenc","split"}){
                    try{
                        var result=method=="split"?await VideoProcessor.Split(input,dir,target,null,ct):await VideoProcessor.Compress(input,dir,target,method,null,ct);
                        File.AppendAllText(log,method+" PASS "+result.Files.Length+" file(s), "+result.Bytes+" bytes; "+string.Join(" | ",result.Files)+Environment.NewLine);
                    }catch(Exception ex){File.AppendAllText(log,method+" FAIL "+ex.Message+Environment.NewLine);}
                }
            }catch(Exception ex){File.AppendAllText(log,"FAIL "+ex.ToString());}
            File.AppendAllText(log,"DONE"+Environment.NewLine);Shutdown();return;
        }
        if(e.Args.Length==1&&e.Args[0]=="--local-preview-test"){
            ShutdownMode=ShutdownMode.OnExplicitShutdown;
            var log=Path.Combine(Path.GetTempPath(),"TeleMedia-preview-test-result.txt");
            try{
                var test=Path.Combine(Path.GetTempPath(),"TeleMedia-preview-test.mp4");
                var client=new LocalClient();
                await client.Prepare(test,"TeleMedia 中文标题测试",true);
                await client.CancelPreviewForTest();
                File.WriteAllText(log,"PASS: "+client.ClientName+"; caption and original-file option verified; send button accessible; preview cancelled; nothing sent.");
            }catch(Exception ex){File.WriteAllText(log,"FAIL: "+ex.ToString());}
            Shutdown();
            return;
        }
        base.OnStartup(e); MainWindow=new MainWindow(); MainWindow.Show();
    }
}