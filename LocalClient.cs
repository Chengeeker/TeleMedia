using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;

namespace TeleMedia;
internal sealed class LocalClient
{
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd,int cmd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern void keybd_event(byte vk,byte scan,uint flags,UIntPtr extra);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags,uint dx,uint dy,uint data,UIntPtr extra);
    [StructLayout(LayoutKind.Sequential)] struct POINT{public int X,Y;}
    void Click(AutomationElement e){
        Guard();var r=e.Current.BoundingRectangle;if(r.IsEmpty||e.Current.IsOffscreen||!e.Current.IsEnabled)throw new Exception("控件不可见或不可操作");
        GetCursorPos(out var p);
        try{SetCursorPos((int)(r.Left+r.Width/2),(int)(r.Top+r.Height/2));mouse_event(2,0,0,0,UIntPtr.Zero);mouse_event(4,0,0,0,UIntPtr.Zero);}
        finally{SetCursorPos(p.X,p.Y);}
    }
    readonly IntPtr hwnd;
    readonly string historyId; string preparedCaption="",preparedBoxId="";
    public string ClientName {get;}
    static AutomationElement? Find(AutomationElement root,string cls)=>root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.ClassNameProperty,cls));
    static AutomationElement[] FindType(AutomationElement root,ControlType type)=>root.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,type)).Cast<AutomationElement>().Where(e=>!e.Current.IsOffscreen).ToArray();
    AutomationElement Root=>AutomationElement.FromHandle(hwnd);
    AutomationElement History=>Find(Root,"class HistoryWidget")??Find(Root,"class HistoryView::ChatWidget")??throw new Exception("未识别到目标聊天，请打开可以发送消息的聊天");
    static string Id(AutomationElement e)=>string.Join(",",e.GetRuntimeId());
    public LocalClient(){
        var p=Process.GetProcesses().FirstOrDefault(p=>(p.ProcessName.Equals("AyuGram",StringComparison.OrdinalIgnoreCase)||p.ProcessName.Equals("Telegram",StringComparison.OrdinalIgnoreCase)||p.ProcessName.Equals("64Gram",StringComparison.OrdinalIgnoreCase))&&p.MainWindowHandle!=IntPtr.Zero)??throw new Exception("请先打开 AyuGram 或 Telegram Desktop");
        hwnd=p.MainWindowHandle;ClientName=p.ProcessName;historyId=Id((Find(History,"class HistoryInner")??Find(History,"class HistoryView::ListWidget"))??throw new Exception("请先进入目标聊天"));
        if(Find(Root,"class SendFilesBox")!=null)throw new Exception("请先关闭客户端中已有的发送窗口");
    }
    void Guard(){if(GetForegroundWindow()!=hwnd)throw new Exception("客户端不在前台，已暂停以防误发");if(Id((Find(History,"class HistoryInner")??Find(History,"class HistoryView::ListWidget"))??throw new Exception("聊天已关闭"))!=historyId)throw new Exception("聊天发生变化，已暂停");}
    static string Value(AutomationElement e)=>e.TryGetCurrentPattern(ValuePattern.Pattern,out var p)?((ValuePattern)p).Current.Value:throw new Exception("无法读取输入框");
    static void Paste(){keybd_event(0x11,0,0,UIntPtr.Zero);keybd_event(0x56,0,0,UIntPtr.Zero);keybd_event(0x56,0,2,UIntPtr.Zero);keybd_event(0x11,0,2,UIntPtr.Zero);}
    static async Task ClipboardRetry(Action action){
        for(int i=0;;i++){try{action();return;}catch(System.Runtime.InteropServices.COMException) when(i<12){await Task.Delay(150);}}
    }
    public async Task Prepare(string path,string caption,bool original){
        ShowWindow(hwnd,9);SetForegroundWindow(hwnd);await Task.Delay(350);Guard();
        if(Find(Root,"class SendFilesBox")!=null)throw new Exception("已有发送窗口，不能继续");
        var input=Find(History,"class Ui::InputField::Inner")??throw new Exception("未找到聊天输入框");
        if(!string.IsNullOrWhiteSpace(Value(input)))throw new Exception("聊天有未发送的草稿，请先处理");
        var old=System.Windows.Clipboard.GetDataObject();
        try{
            var files=new StringCollection();files.Add(path);await ClipboardRetry(()=>System.Windows.Clipboard.SetFileDropList(files));input.SetFocus();Guard();Paste();
            AutomationElement? box=null;
            for(int i=0;i<40;i++){await Task.Delay(250);Guard();box=Find(Root,"class SendFilesBox");if(box!=null)break;}
            if(box==null)throw new Exception("未打开视频发送窗口");
            var check=FindType(box,ControlType.CheckBox).FirstOrDefault(e=>e.Current.Name.Contains("以文件形式发送")||e.Current.Name.Contains("Send as file",StringComparison.OrdinalIgnoreCase)||e.Current.Name.Contains("Send as a file",StringComparison.OrdinalIgnoreCase));
            if(check!=null){
                if(!check.TryGetCurrentPattern(TogglePattern.Pattern,out var t))throw new Exception("无法设置原始文件模式");
                var toggle=(TogglePattern)t;if((toggle.Current.ToggleState==ToggleState.On)!=original){Click(check);await Task.Delay(600);}
                var updated=FindType(Find(Root,"class SendFilesBox")??throw new Exception("发送窗口消失"),ControlType.CheckBox).FirstOrDefault(e=>e.Current.Name==check.Current.Name);if(updated==null||!updated.TryGetCurrentPattern(TogglePattern.Pattern,out var updatedToggle)||(((TogglePattern)updatedToggle).Current.ToggleState==ToggleState.On)!=original)throw new Exception("发送方式未确认");
            }else if(original)throw new Exception("未找到原始文件选项，已暂停，请手动检查");
            box=Find(Root,"class SendFilesBox")??throw new Exception("发送窗口消失");
            var field=Find(box,"class Ui::InputField::Inner")??Find(box,"class Ui::InputField")??throw new Exception("未找到视频说明");
            if(!string.IsNullOrEmpty(Value(field)))throw new Exception("说明已有内容，已停止");
            field.SetFocus();Guard();await ClipboardRetry(()=>System.Windows.Clipboard.SetDataObject(new System.Windows.DataObject(System.Windows.DataFormats.UnicodeText,caption),false));Guard();Paste();await Task.Delay(500);
            if(Value(field)!=caption)throw new Exception("无法确认说明已正确填入");preparedCaption=caption;preparedBoxId=Id(box);
        }finally{try{if(old!=null)System.Windows.Clipboard.SetDataObject(old,true);else System.Windows.Clipboard.Clear();}catch{}}
    }
    public async Task CancelPreviewForTest(){
        Guard();var layer=Find(Root,"class Ui::BoxLayerWidget")??throw new Exception("未找到预览");
        var send=FindType(layer,ControlType.Button).SingleOrDefault(e=>e.Current.Name=="发送"||e.Current.Name.Equals("Send",StringComparison.OrdinalIgnoreCase))??throw new Exception("未找到发送按钮");
        if(!send.TryGetCurrentPattern(InvokePattern.Pattern,out _))throw new Exception("发送按钮不支持 Invoke");
        var cancel=FindType(layer,ControlType.Button).SingleOrDefault(e=>e.Current.Name=="取消"||e.Current.Name.Equals("Cancel",StringComparison.OrdinalIgnoreCase))??throw new Exception("未找到取消按钮");
        if(!cancel.TryGetCurrentPattern(InvokePattern.Pattern,out var p))throw new Exception("取消按钮不支持 Invoke");
        Click(cancel);await Task.Delay(500);
        if(Find(Root,"class SendFilesBox")!=null)throw new Exception("取消预览失败");
    }
    public async Task SendPrepared(){
        Guard();var box=Find(Root,"class SendFilesBox")??throw new Exception("没有发送预览窗口");if(Id(box)!=preparedBoxId)throw new Exception("预览已变化，已停止");var field=Find(box,"class Ui::InputField::Inner")??Find(box,"class Ui::InputField")??throw new Exception("说明输入框已消失");if(Value(field)!=preparedCaption)throw new Exception("说明内容已变化，已停止");
        var layer=Find(Root,"class Ui::BoxLayerWidget")??throw new Exception("未找到发送按钮区域");
        var send=FindType(layer,ControlType.Button).SingleOrDefault(e=>e.Current.Name=="发送"||e.Current.Name.Equals("Send",StringComparison.OrdinalIgnoreCase))??throw new Exception("无法唯一识别发送按钮");
        if(!send.Current.IsEnabled||!send.TryGetCurrentPattern(InvokePattern.Pattern,out var p))throw new Exception("发送按钮不可调用");
        Click(send);
        for(int i=0;i<40;i++){await Task.Delay(250);Guard();if(Find(Root,"class SendFilesBox")==null)return;}
        throw new Exception("发送窗口未关闭，需人工检查");
    }
}
