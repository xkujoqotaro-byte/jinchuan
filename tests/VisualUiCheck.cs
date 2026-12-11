using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
class VisualUiCheck {
 [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window,int message,IntPtr w,IntPtr l);
 [STAThread] static void Main(){
  Application.EnableVisualStyles();
  var form=new DesktopClient {Opacity=0,ShowInTaskbar=false};
  form.Shown+=async(s,e)=>{
   try{
    var t=typeof(DesktopClient);
    var render=t.GetMethod("Render",BindingFlags.NonPublic|BindingFlags.Instance);
    var box=(ComposeBox)t.GetField("input",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(form);
    var list=(FlowLayoutPanel)t.GetField("messages",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(form);
    var views=(Dictionary<string,MessageCard>)t.GetField("messageViews",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(form);
    var now=DateTimeOffset.Now.ToUnixTimeMilliseconds();
    var items=new List<Dictionary<string,object>>{
      new Dictionary<string,object>{{"id","one"},{"text","照片已经发过来了，帮我看一下。"},{"source","phone"},{"created",now-180000}},
      new Dictionary<string,object>{{"id","two"},{"text","收到了。这边整理好后再传给你。\n文件都在这段对话里。"},{"source","host"},{"created",now-120000}},
      new Dictionary<string,object>{{"id","three"},{"name","旅行照片.zip"},{"size",18400000},{"source","phone"},{"created",now-60000}},
      new Dictionary<string,object>{{"id","four"},{"text","好的，我先把剩下的资料整理一下。"},{"source","host"},{"created",now}}
    };
    await (Task)render.Invoke(form,new object[]{items.ToArray()});
    box.Text="正在输入的中文内容，还没发送";box.SelectionStart=6;box.SelectionLength=2;
    var original=views["one"];
    var messageText=(TextBox)typeof(MessageCard).GetField("content",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(original);
    messageText.Select(2,4);
    if(original.SelectedText!="已经发过" || !messageText.ReadOnly)throw new Exception("局部选中或只读状态错误");
    var clipboard=Clipboard.GetDataObject();
    try{
        SendMessage(messageText.Handle,0x0301,IntPtr.Zero,IntPtr.Zero);
        if(Clipboard.GetText()!="已经发过")throw new Exception("复制结果不是选中片段");
        box.Text="前后";box.Select(1,0);
        box.ContextMenuStrip.Items[4].PerformClick();
        if(box.Text!="前已经发过后")throw new Exception("右键粘贴未插入光标位置");
        box.Select(1,4);box.ContextMenuStrip.Items[2].PerformClick();
        if(box.Text!="前后" || Clipboard.GetText()!="已经发过")throw new Exception("局部剪切失败");
    }finally{if(clipboard!=null)Clipboard.SetDataObject(clipboard,true);else Clipboard.Clear();}
    box.Text="正在输入的中文内容，还没发送";box.Select(6,2);
    if(original.Actions.Controls[0].Text!="复制文字" || original.Actions.Controls[1].Text!="保存文字")throw new Exception("文字操作按钮缺失");
    if(views["three"].Actions.Controls[0].Text!="下载文件")throw new Exception("文件下载按钮缺失");
    var build=t.GetMethod("BuildMessage",BindingFlags.NonPublic|BindingFlags.Instance);
    using(var photo=(MessageCard)build.Invoke(form,new object[]{new Dictionary<string,object>{{"id","photo"},{"name","手机照片.JPG"},{"source","phone"},{"created",now}}})){
        if(photo.Actions.Controls[0].Text!="保存图片")throw new Exception("图片保存按钮缺失");
        photo.Fit(220);photo.Actions.PerformLayout();
        foreach(Control action in photo.Actions.Controls)
            if(action.Right>photo.Actions.Width || action.Bottom>photo.Actions.Height)throw new Exception("窄窗口裁切操作按钮");
    }
    var export=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".txt");
    try{
        string sample="中文导出\r\n第二行 😀";
        DesktopClient.SaveTextFile(export,sample);
        if(File.ReadAllText(export)!=sample)throw new Exception("文字导出不完整");
        DesktopClient.SaveTextFile(export,"覆盖后的文字");
        if(File.ReadAllText(export)!="覆盖后的文字")throw new Exception("文字覆盖保存失败");
    }finally{if(File.Exists(export))File.Delete(export);}
    Console.WriteLine("通过：文字复制/保存、图片保存、文件下载按钮；窄窗口换行；中文文本导出与覆盖保存。");
    items.Add(new Dictionary<string,object>{{"id","five"},{"text","收到！"},{"source","phone"},{"created",now+1}});
    await (Task)render.Invoke(form,new object[]{items.ToArray()});
    if(!Object.ReferenceEquals(original,views["one"]))throw new Exception("Existing message view was recreated");
    if(original.SelectedText!="已经发过")throw new Exception("新消息刷新清除了消息选区");
    Console.WriteLine("通过：只读消息局部选择、复制片段、光标位置粘贴、局部剪切、刷新保留选区。");
    if(box.Text!="正在输入的中文内容，还没发送" || box.SelectionStart!=6 || box.SelectionLength!=2)throw new Exception("Draft or selection changed");
    SendMessage(box.Handle,0x010D,IntPtr.Zero,IntPtr.Zero);
    if(box.CanSubmit)throw new Exception("IME composition can submit");
    var key=new KeyEventArgs(Keys.Enter);
    typeof(Control).GetMethod("OnKeyDown",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(box,new object[]{key});
    if((bool)t.GetField("sending",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(form))throw new Exception("IME Enter sent a message");
    SendMessage(box.Handle,0x010E,IntPtr.Zero,IntPtr.Zero);
    if(box.CanSubmit)throw new Exception("IME completion guard missing");
    await Task.Delay(150);
    if(!box.CanSubmit)throw new Exception("IME guard did not reset");
    var status=(Label)t.GetField("status",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(form);
    status.Text="手机在线 · 连接已加密";
    var qr=(PictureBox)t.GetField("qr",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(form);
    if(File.Exists("work/check/pair-qr.bmp"))qr.Image=Image.FromFile("work/check/pair-qr.bmp");
    var address=(Label)t.GetField("address",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(form);
    address.Text="连接地址\n192.168.1.20";
    box.SelectionLength=0;
    using(var bitmap=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bitmap,new Rectangle(0,0,bitmap.Width,bitmap.Height));bitmap.Save("work/check/ui-polished.png");}
    for(int i=0;i<1000;i++)items.Add(new Dictionary<string,object>{{"id","history-"+i},{"text","历史消息 "+i},{"source",i%2==0?"host":"phone"},{"created",now+i+2}});
    int ticks=0;long lastTick=0,maxGap=0;
    var pulse=new System.Windows.Forms.Timer {Interval=16};
    var watch=Stopwatch.StartNew();
    pulse.Tick+=(sender,args)=>{long elapsed=watch.ElapsedMilliseconds;maxGap=Math.Max(maxGap,elapsed-lastTick);lastTick=elapsed;ticks++;};
    pulse.Start();await (Task)render.Invoke(form,new object[]{items.ToArray()});watch.Stop();pulse.Stop();
    if(views.Count>100)throw new Exception("History is not bounded");
    Console.WriteLine("PASS incremental views, draft/caret preservation, IME Enter protection; 1005-message history rendered in "+watch.ElapsedMilliseconds+" ms with "+views.Count+" views; UI ticks="+ticks+", maximum timer gap="+maxGap+" ms.");
    form.Width=880;await Task.Delay(250);
    Console.WriteLine("窄窗口宽度="+list.ClientSize.Width+"，最右侧消息位置="+
      System.Linq.Enumerable.Max(views.Values,view=>view.Right)+"，横向滚动条="+list.HorizontalScroll.Visible);
    using(var bitmap=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bitmap,new Rectangle(0,0,bitmap.Width,bitmap.Height));bitmap.Save("work/check/ui-narrow.png");}
    Environment.Exit(0);
   }catch(Exception ex){Console.WriteLine(ex);Environment.Exit(1);}
  };
  Application.Run(form);
 }
}
