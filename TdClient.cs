using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace TeleMedia;
public sealed class TdClient : IDisposable
{
    [DllImport("tdjson", CallingConvention=CallingConvention.Cdecl)] static extern int td_create_client_id();
    [DllImport("tdjson", CallingConvention=CallingConvention.Cdecl)] static extern void td_send(int id,[MarshalAs(UnmanagedType.LPUTF8Str)] string request);
    [DllImport("tdjson", CallingConvention=CallingConvention.Cdecl)] static extern IntPtr td_receive(double timeout);
    readonly int id; readonly CancellationTokenSource stop=new();
    readonly ConcurrentDictionary<string,TaskCompletionSource<JsonObject>> pending=new();
    public event Action<JsonObject>? Update;
    public TdClient(){ id=td_create_client_id(); _=Task.Run(Receive); }
    public static JsonObject Obj(string type,params (string,JsonNode?)[] fields){
        var o=new JsonObject{["@type"]=type}; foreach(var (k,v) in fields) o[k]=v; return o;
    }
    public static string S(JsonNode? n,string key)=>n?[key]?.ToString()??"";
    public static long L(JsonNode? n,string key)=>long.TryParse(S(n,key),out var l)?l:0;
    public async Task<JsonObject> Call(JsonObject req, int seconds=60){
        string tag=Guid.NewGuid().ToString("N"); req["@extra"]=tag;
        var t=new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[tag]=t;
        try{td_send(id,req.ToJsonString()); var r=await t.Task.WaitAsync(TimeSpan.FromSeconds(seconds),stop.Token);
            if(S(r,"@type")=="error") throw new TdError((int)L(r,"code"),S(r,"message")); return r;}
        finally{pending.TryRemove(tag,out _);}
    }
    void Receive(){while(!stop.IsCancellationRequested){try{
        var p=td_receive(0.5); if(p==IntPtr.Zero)continue;
        if(JsonNode.Parse(Marshal.PtrToStringUTF8(p)!) is not JsonObject o)continue;
        var tag=S(o,"@extra"); if(tag!=""&&pending.TryGetValue(tag,out var t)) t.TrySetResult(o);
        else Update?.Invoke(o);
    }catch(Exception e){System.Diagnostics.Debug.WriteLine(e.Message);}}}
    public void Dispose(){try{td_send(id,"{\"@type\":\"close\"}");}catch{} stop.Cancel();}
}
public sealed class TdError(int code,string message):Exception(message){public int Code{get;}=code;}
