using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace TeleMedia;
internal record MediaInfo(double Duration,long Bytes,int Width,int Height,string Codec,string Pixel,string FrameRate,int VideoIndex,int AudioCount,int SubtitleCount,int OtherCount,long AudioRate,string ColorTransfer,string ColorPrimaries,string ColorSpace,string ColorRange,bool Mp4Safe,bool ComplexVideo);
internal record ProcessProgress(double Percent,string Detail);
internal record ProcessResult(string[] Files,long Bytes,string Method);
internal static class VideoProcessor
{
    public const long TelegramLimit=2_000_000_000;
    public const long DefaultTarget=1_900_000_000;
    static string Num(double n)=>n.ToString("0.######",CultureInfo.InvariantCulture);
    static string S(JsonNode? o,string k)=>o?[k]?.ToString()??"";
    static long L(JsonNode? o,string k)=>long.TryParse(S(o,k),out var x)?x:0;
    static double D(JsonNode? o,string k)=>double.TryParse(S(o,k),NumberStyles.Float,CultureInfo.InvariantCulture,out var x)?x:0;
    static ProcessStartInfo Info(string exe,string dir,IEnumerable<string> args){
        var p=new ProcessStartInfo(exe){WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var a in args)p.ArgumentList.Add(a);return p;
    }
    static void Kill(Process p){try{if(!p.HasExited)p.Kill(true);}catch{}}
    public static async Task<MediaInfo> Probe(string path,CancellationToken ct){
        path=Path.GetFullPath(path);
        using var p=Process.Start(Info("ffprobe",Path.GetDirectoryName(path)!,new[]{"-v","error","-show_format","-show_streams","-of","json",path}))??throw new Exception("无法启动 FFprobe");
        using var reg=ct.Register(()=>Kill(p));
        var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();ct.ThrowIfCancellationRequested();
        if(p.ExitCode!=0)throw new Exception("读取媒体失败："+await stderr);
        var json=JsonNode.Parse(await stdout);var streams=(json?["streams"] as JsonArray??new()).ToArray();
        var videos=streams.Where(x=>S(x,"codec_type")=="video"&&L(x?["disposition"],"attached_pic")==0).ToArray();
        var v=videos.FirstOrDefault()??throw new Exception("文件中没有视频流");
        var audio=streams.Where(x=>S(x,"codec_type")=="audio").ToArray();
        int subs=streams.Count(x=>S(x,"codec_type")=="subtitle"),other=streams.Length-videos.Length-audio.Length-subs;
        double duration=D(json?["format"],"duration");if(duration<=0)duration=streams.Select(x=>D(x,"duration")).DefaultIfEmpty().Max();
        if(!double.IsFinite(duration)||duration<=0)throw new Exception("无法读取有效的视频时长");
        var side=v["side_data_list"] as JsonArray;
        bool complex=videos.Length!=1||(side?.Any(x=>S(x,"side_data_type").Contains("DOVI",StringComparison.OrdinalIgnoreCase)||S(x,"side_data_type").Contains("Dolby",StringComparison.OrdinalIgnoreCase)||S(x,"side_data_type").Contains("HDR Dynamic",StringComparison.OrdinalIgnoreCase))??false);
        bool mp4=other==0&&subs==0&&audio.All(a=>new[]{"aac","mp3","ac3","eac3","alac"}.Contains(S(a,"codec_name")));
        return new(duration,new FileInfo(path).Length,(int)L(v,"width"),(int)L(v,"height"),S(v,"codec_name"),S(v,"pix_fmt"),S(v,"avg_frame_rate"),(int)L(v,"index"),audio.Length,subs,other,audio.Sum(x=>L(x,"bit_rate")>0?L(x,"bit_rate"):512000),S(v,"color_transfer"),S(v,"color_primaries"),S(v,"color_space"),S(v,"color_range"),mp4,complex);
    }
    static async Task Run(string dir,List<string> args,double duration,int attempt,int passes,int pass,IProgress<ProcessProgress>? progress,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var all=new List<string>{"-hide_banner","-nostdin","-y","-loglevel","error","-progress","pipe:1","-nostats"};all.AddRange(args);
        using var p=Process.Start(Info("ffmpeg",dir,all))??throw new Exception("无法启动 FFmpeg");
        using var reg=ct.Register(()=>Kill(p));
        var stderr=p.StandardError.ReadToEndAsync();string speed="",line;double seconds=0;var watch=Stopwatch.StartNew();
        while((line=await p.StandardOutput.ReadLineAsync()??"")!=""){
            int eq=line.IndexOf('=');if(eq<1)continue;string k=line[..eq],v=line[(eq+1)..];
            if(k=="out_time_us"&&long.TryParse(v,out var us))seconds=Math.Max(0,us/1e6);
            if(k=="speed")speed=v.Trim();
            if(k=="progress"){
                double ratio=Math.Clamp(seconds/duration,0,1),pct=(pass-1+ratio)*100/passes;
                double eta=ratio>0.005?watch.Elapsed.TotalSeconds/ratio*(1-ratio):0;
                progress?.Report(new(Math.Min(99,pct),$"第 {attempt} 次 · 阶段 {pass}/{passes} · {speed} · 剩余约 {(eta>0?TimeSpan.FromSeconds(Math.Min(eta,864000)).ToString(@"hh\:mm\:ss"):"--")}"));
            }
        }
        await p.WaitForExitAsync();var errors=await stderr;ct.ThrowIfCancellationRequested();
        if(p.ExitCode!=0)throw new Exception("FFmpeg 失败："+(errors.Length>1600?errors[^1600..]:errors));
    }
    static string SafeBase(string path){var n=Path.GetFileNameWithoutExtension(path);return n.Length>100?n[..100]:n;}
    static string Workspace(string output){Directory.CreateDirectory(output);var dir=Path.Combine(output,"TeleMedia-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]);Directory.CreateDirectory(dir);return dir;}
    static void Cleanup(string dir){try{Directory.Delete(dir,true);}catch{}}
    static void ClearWork(string dir){foreach(var f in Directory.EnumerateFiles(dir))File.Delete(f);}
    static void FreeSpace(string dir,long required){var drive=new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))!);if(drive.AvailableFreeSpace<required)throw new Exception("输出磁盘空间不足");}
    static void AddColor(List<string> args,string key,string val){if(!string.IsNullOrEmpty(val)&&val!="unknown"&&val!="reserved")args.AddRange(new[]{key,val});}
    static bool IsHdr(MediaInfo m)=>m.ColorTransfer is "smpte2084" or "arib-std-b67";
    static bool Is10(MediaInfo m)=>m.Pixel.Contains("10")||m.Pixel.Contains("p010")||m.Pixel.Contains("12");
    static void Validate(MediaInfo original,MediaInfo result,bool split=false){
        if(original.Width!=result.Width||original.Height!=result.Height)throw new Exception("输出分辨率与原视频不一致");
        if(original.AudioCount!=result.AudioCount||original.SubtitleCount!=result.SubtitleCount||original.OtherCount!=result.OtherCount)throw new Exception("输出音轨、字幕或附加流数量变化");
        if(IsHdr(original)&&(original.ColorTransfer!=result.ColorTransfer||original.ColorPrimaries!=result.ColorPrimaries||!Is10(result)))throw new Exception("HDR 标记或位深未保留");
        if(!split&&Math.Abs(original.Duration-result.Duration)>Math.Max(2,original.Duration*.005))throw new Exception("输出时长异常");
    }
    public static async Task<ProcessResult> Compress(string source,string output,long target,string encoder,IProgress<ProcessProgress>? progress,CancellationToken ct,string gpuProfile="speed"){
        var m=await Probe(source,ct);if(target<=0)throw new Exception("目标大小无效");
        if(m.Bytes<=target)return new(new[]{source},m.Bytes,"已符合目标，无需压缩");
        if(m.ComplexVideo||m.OtherCount>0)throw new Exception("存在多视频流、附加流或动态 HDR；为避免丢失内容，请使用无损分割");
        bool cpu=encoder is "libx265" or "libx264";
        bool gpu=encoder.EndsWith("_nvenc");
        if(!cpu&&!gpu)throw new Exception("不支持的编码器");
        if(IsHdr(m))throw new Exception("检测到 HDR 视频：此版本不保证 HDR 静态/动态元数据完整，建议无损分割");
        if(Is10(m)&&(encoder=="h264_nvenc"||encoder=="libx264"))throw new Exception("10-bit 视频不建议转 H.264，请选择 H.265 或 AV1");
        if(m.Pixel.Contains("12")||m.Pixel.Contains("422")||m.Pixel.Contains("444")||m.Pixel.StartsWith("rgb"))throw new Exception("特殊位深或色度格式，请使用无损分割以保留原始视频");
        double safety=gpu&&gpuProfile=="speed"?0.945:0.96;
        long bitrate=(long)(target*safety*8/m.Duration-m.AudioRate);
        if(bitrate<64000)throw new Exception("目标体积过小，保留原音轨后没有足够视频码率；请增大目标或选择无损分割");
        string dir=Workspace(output),ext=m.Mp4Safe?".mp4":".mkv",file=Path.Combine(dir,SafeBase(source)+"-压缩"+ext);
        bool useCudaDecode=gpu;
        string nvPreset=gpuProfile switch{"quality"=>"p7","balanced"=>"p5",_=>"p4"};
        string nvMultipass=gpuProfile switch{"quality"=>"fullres","balanced"=>"qres",_=>"disabled"};
        try{
            for(int attempt=1;attempt<=3;attempt++){
                ct.ThrowIfCancellationRequested();ClearWork(dir);FreeSpace(dir,Math.Max(target*2,50_000_000));
                int passes=cpu?2:1;
                for(int pass=1;pass<=passes;pass++){
                    List<string> BuildArgs(bool cudaDecode){
                        var a=new List<string>();
                        if(cudaDecode)a.AddRange(new[]{"-hwaccel","cuda","-hwaccel_output_format","cuda"});
                        a.AddRange(new[]{"-i",Path.GetFullPath(source),"-map","0:"+m.VideoIndex,"-c:v",encoder,"-b:v",bitrate.ToString(CultureInfo.InvariantCulture),"-fps_mode","passthrough"});
                        if(encoder=="libx265")a.AddRange(new[]{"-preset","slow","-x265-params",$"pass={pass}:stats=encode.stats"});
                        if(encoder=="libx264")a.AddRange(new[]{"-preset","slow","-pass",pass.ToString(),"-passlogfile","encode"});
                        if(gpu)a.AddRange(new[]{"-preset",nvPreset,"-tune","hq","-rc","vbr","-multipass",nvMultipass,"-maxrate",(bitrate*2).ToString(CultureInfo.InvariantCulture),"-bufsize",(bitrate*4).ToString(CultureInfo.InvariantCulture)});
                        if(!cudaDecode)a.AddRange(new[]{"-pix_fmt",Is10(m)?(gpu?"p010le":"yuv420p10le"):"yuv420p"});
                        AddColor(a,"-color_trc",m.ColorTransfer);AddColor(a,"-color_primaries",m.ColorPrimaries);AddColor(a,"-colorspace",m.ColorSpace);AddColor(a,"-color_range",m.ColorRange);
                        if(cpu&&pass==1)a.AddRange(new[]{"-an","-sn","-dn","-f","null","NUL"});
                        else{
                            a.AddRange(new[]{"-map","0:a?","-map","0:s?","-c:a","copy","-c:s","copy","-map_metadata","0","-map_chapters","0"});
                            if(ext==".mp4"){a.AddRange(new[]{"-movflags","+faststart"});if(encoder=="libx265"||encoder=="hevc_nvenc")a.AddRange(new[]{"-tag:v","hvc1"});}
                            a.Add(file);
                        }
                        return a;
                    }
                    try{
                        await Run(dir,BuildArgs(useCudaDecode),m.Duration,attempt,passes,pass,progress,ct);
                    }catch(Exception) when(useCudaDecode&&!ct.IsCancellationRequested){
                        useCudaDecode=false;
                        ClearWork(dir);
                        progress?.Report(new(0,"CUDA 硬解不兼容，自动回退到软解…"));
                        await Run(dir,BuildArgs(false),m.Duration,attempt,passes,pass,progress,ct);
                    }
                }
                long size=new FileInfo(file).Length;
                if(size<=target&&size>0){
                    var result=await Probe(file,ct);Validate(m,result);
                    if(m.FrameRate!=result.FrameRate){var orig=Rate(m.FrameRate);var final=Rate(result.FrameRate);if(orig>0&&final>0&&Math.Abs(orig-final)>Math.Max(.1,orig*.01))throw new Exception("输出平均帧率变化超过容差");}
                    if(Is10(m)&&!Is10(result))throw new Exception("输出位深未保留");
                    foreach(var f in Directory.EnumerateFiles(dir).Where(x=>!x.Equals(file,StringComparison.OrdinalIgnoreCase)))File.Delete(f);
                    progress?.Report(new(100,"压缩完成 · 文件大小及媒体信息校验通过"));
                    return new(new[]{file},size,gpu?$"{encoder}:{gpuProfile}":encoder);
                }
                bitrate=(long)(bitrate*Math.Min(.9,target*.93/Math.Max(1,size)));
                if(bitrate<64000)break;
            }
            throw new Exception("三次压缩仍超出目标大小；请改用无损分割或提高目标大小");
        }catch{Cleanup(dir);throw;}
    }
    static double Rate(string r){var p=r.Split('/');return p.Length==2&&double.TryParse(p[0],out var a)&&double.TryParse(p[1],out var b)&&b!=0?a/b:0;}
    public static async Task<ProcessResult> Split(string source,string output,long target,IProgress<ProcessProgress>? progress,CancellationToken ct){
        var m=await Probe(source,ct);if(target<=0)throw new Exception("目标大小无效");
        if(m.Bytes<=target)return new(new[]{source},m.Bytes,"已符合目标，无需分割");
        var extension=Path.GetExtension(source).ToLowerInvariant();
        string ext=extension is ".mp4" or ".m4v" or ".mov"?".mp4":".mkv";
        if(m.OtherCount>0||m.ComplexVideo)throw new Exception("包含特殊附加流或多个视频流；此版不保证其无损分割，请保留原文件并使用专业工具");
        string dir=Workspace(output);
        try{
            int count=Math.Max(2,(int)Math.Ceiling(m.Bytes/(target*.85)));
            double segment=m.Duration/count;
            for(int attempt=1;attempt<=6;attempt++){
                ct.ThrowIfCancellationRequested();ClearWork(dir);FreeSpace(dir,(long)(m.Bytes*1.1)+10_000_000);
                var pattern=Path.Combine(dir,SafeBase(source).Replace("%","%%")+"-Part%03d"+ext);
                var args=new List<string>{"-i",Path.GetFullPath(source),"-map","0","-c","copy","-map_metadata","0","-f","segment","-segment_time",Num(Math.Max(.1,segment)),"-reset_timestamps","1","-segment_start_number","1"};
                if(ext==".mp4")args.AddRange(new[]{"-segment_format","mp4","-segment_format_options","movflags=+faststart"});
                args.Add(pattern);await Run(dir,args,m.Duration,attempt,1,1,progress,ct);
                var files=Directory.GetFiles(dir,"*"+ext).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
                if(files.Length==0)throw new Exception("无损分割没有生成文件");
                long max=files.Max(x=>new FileInfo(x).Length);
                if(max<=target&&files.Length>=2){
                    double total=0;foreach(var f in files){var info=await Probe(f,ct);Validate(m,info,true);if(info.Codec!=m.Codec||info.Pixel!=m.Pixel)throw new Exception("分割后编码或像素格式变化");total+=info.Duration;}
                    if(Math.Abs(total-m.Duration)>Math.Max(3,files.Length*.5))throw new Exception("分割后总时长异常");
                    progress?.Report(new(100,$"分割完成 · {files.Length} 段，均低于目标大小"));
                    return new(files,files.Sum(x=>new FileInfo(x).Length),"无损流复制");
                }
                segment*=Math.Min(.7,target*.85/Math.Max(1,max));
                if(segment<.1)break;
            }
            throw new Exception("关键帧间距或局部码率过高，无法保证每段低于目标。建议使用压缩模式");
        }catch{Cleanup(dir);throw;}
    }
}
