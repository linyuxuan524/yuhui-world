using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace MosaicConsole
{
 internal sealed class GridBoardState
 {public bool Connected,Capable,Busy,Fresh;public int Model=-1,Epoch=-1;public uint ConfigId,MapCrc;public GridBoardState Snapshot(){return (GridBoardState)MemberwiseClone();}}
 internal sealed partial class GridAiForm:Form
 {
  readonly Func<GridBoardState> board;readonly Action<byte[]> send;
  readonly bool ink;
  GridPlan DefaultPlan(){return ink?InkTonePlan.Default():GridPlan.Uniform(1);}
  readonly Func<DeepSeekSettings,string,GridPlan,string> request;readonly Action beforeListen;
  readonly CheckBox autoApply=new CheckBox{Text="生成后自动应用",Checked=true,AutoSize=true,Margin=new Padding(12,8,3,3)};
  readonly Button cancel=new Button{Text="取消本次请求",AutoSize=true};
  readonly TextBox input=new TextBox{Multiline=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical};
  readonly TextBox detail=new TextBox{Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical};
  readonly Label status=new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft};
  readonly Button generate=new Button{Text="DeepSeek 生成",AutoSize=true};
  readonly Button confirm=new Button{Text="确认部署",AutoSize=true};
  readonly Button undo=new Button{Text="恢复上一网格",AutoSize=true};
  readonly GridPreview preview=new GridPreview{Dock=DockStyle.Fill};
  readonly Timer timer=new Timer{Interval=500};
  DeepSeekSettings settings;GridPlan current=GridPlan.Uniform(1),previous,proposed,sent,sentPrevious;
  int revision,proposalEpoch=-1;uint proposalConfig,proposalMapCrc,requestId,expectedCrc;
  bool requesting,executing;DateTime started;string appliedRecord;
  uint lastRecoveryCrc;bool recoveryAttempted;double cloudMilliseconds;
  public bool Executing{get{return executing;}}
  public GridAiForm(Func<GridBoardState> state,Action<byte[]> sender,Action stopOtherSpeech=null,Func<DeepSeekSettings,string,GridPlan,string> requester=null,bool inkMode=false)
  {
   ink=inkMode;current=DefaultPlan();board=state;send=sender;beforeListen=stopOtherSpeech;request=requester??DeepSeekGridClient.Request;Text=ink?"水墨风格调色 · DeepSeek":"马赛克风格 · DeepSeek";Size=new Size(920,800);MinimumSize=new Size(820,720);
   if(ink)undo.Text="恢复上一曲线";
   StartPosition=FormStartPosition.CenterParent;Font=new Font("Microsoft YaHei UI",9);BackColor=Color.FromArgb(245,247,249);
   try{settings=DeepSeekSettings.Load();}catch{settings=new DeepSeekSettings();}
   TableLayoutPanel layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=7,Padding=new Padding(14)};
   foreach(int height in new[]{42,80,44,44})layout.RowStyles.Add(new RowStyle(SizeType.Absolute,height));
   layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,140));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,64));
   FlowLayoutPanel top=new FlowLayoutPanel{Dock=DockStyle.Fill};
   Button config=new Button{Text="API 设置",AutoSize=true},test=new Button{Text="测试 API",AutoSize=true},export=new Button{Text="导出参数包",AutoSize=true},restore=new Button{Text=ink?"恢复原始水墨":"恢复80×80",AutoSize=true};
   config.Click+=delegate{ConfigureApi();};test.Click+=async delegate{await TestApi();};export.Click+=delegate{Export();};
   restore.Click+=delegate{OfferPreset(DefaultPlan());};
   top.Controls.AddRange(new Control[]{config,test,export,restore});layout.Controls.Add(top,0,0);layout.Controls.Add(input,0,1);
   FlowLayoutPanel actions=new FlowLayoutPanel{Dock=DockStyle.Fill};actions.Controls.AddRange(new Control[]{generate,confirm,undo,autoApply,cancel});
   generate.Click+=async delegate{await Generate();};confirm.Click+=delegate{Deploy();};undo.Click+=delegate{if(previous!=null)OfferPreset(previous);};
   cancel.Click+=delegate{CancelPendingRequest();};autoApply.CheckedChanged+=delegate{revision++;proposed=null;status.Text=autoApply.Checked?"自动应用已开启：下一次生成通过校验后将直接发送。":"手动模式：生成后需要点击确认部署。";RefreshState();};
   layout.Controls.Add(actions,0,2);layout.Controls.Add(BuildSpeechBar(),0,3);layout.Controls.Add(preview,0,4);layout.Controls.Add(detail,0,5);layout.Controls.Add(status,0,6);Controls.Add(layout);
   input.TextChanged+=delegate{revision++;proposed=null;confirm.Enabled=false;};preview.Plan=current;
   detail.Text=ink?"当前色调：原始水墨":"例如：改成40×40；中间保留细节，两侧格子更大。预览显示网格布局，不代表相机效果。";
   status.Text=ink?"等待生成方案。":"等待生成方案。部署需要 protocol=3 且 HELP 声明 grid_map 能力。";
   timer.Tick+=delegate{RefreshState();};timer.Start();RefreshState();
   FormClosing+=delegate(object s,FormClosingEventArgs e){if(e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();}};
   VisibleChanged+=delegate{if(!Visible){revision++;proposed=null;StopVoiceInput();}};
  }
  public void SetInput(string text){input.Text=text;}
  void OfferPreset(GridPlan plan){if(requesting||executing||(voiceEngine!=null||voiceDecoding))return;SetProposal(plan);if(autoApply.Checked)Deploy();}
  void CancelPendingRequest(){revision++;proposed=null;StopVoiceInput();status.Text=executing?"参数已发出，不能撤回；请等待反馈后恢复上一配置。":"本次请求已取消；云端已发出的请求可能仍计费，返回不会部署。";RefreshState();}
  void ConfigureApi()
  {
   using(Form dialog=new Form{Text="DeepSeek API 设置",Size=new Size(620,300),StartPosition=FormStartPosition.CenterParent,Font=Font})
   {
    TableLayoutPanel panel=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(14),ColumnCount=2,RowCount=4};
    panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,100));panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
    TextBox endpoint=new TextBox{Text=settings.Endpoint,Dock=DockStyle.Fill},model=new TextBox{Text=settings.Model,Dock=DockStyle.Fill},key=new TextBox{Text=settings.Key,Dock=DockStyle.Fill,UseSystemPasswordChar=true};
    string[] labels={"API 地址","模型名称","API Key"};TextBox[] boxes={endpoint,model,key};
    for(int i=0;i<3;i++){panel.Controls.Add(new Label{Text=labels[i],AutoSize=true},0,i);panel.Controls.Add(boxes[i],1,i);}
    Button save=new Button{Text="保存",AutoSize=true};save.Click+=delegate{try{DeepSeekSettings next=new DeepSeekSettings{Endpoint=endpoint.Text.Trim(),Model=model.Text.Trim(),Key=key.Text.Trim()};next.Save();settings=next;dialog.DialogResult=DialogResult.OK;}catch(Exception ex){MessageBox.Show(dialog,ex.Message);}};
    panel.Controls.Add(save,1,3);dialog.Controls.Add(panel);dialog.ShowDialog(this);
   }
  }
  async Task TestApi()
  {
   if(requesting||executing||(voiceEngine!=null||voiceDecoding))return;int ticket=++revision;requesting=true;RefreshState();status.Text="正在测试 DeepSeek API…";
   try{DeepSeekSettings config=settings;GridPlan baseline=DefaultPlan();string json=await Task.Run(()=>request(config,"保持当前参数，返回符合约定的 JSON。",baseline));GridPlan p=GridPlan.Parse(json);if(p.IsInk!=ink)throw new InvalidDataException("AI 返回了其他模型的方案。");if(!IsDisposed&&ticket==revision)status.Text="API 连接成功，返回格式和参数校验通过。";}
   catch(Exception ex){if(!IsDisposed&&ticket==revision)status.Text=ex.Message;}finally{requesting=false;if(!IsDisposed)RefreshState();}
  }
  async Task Generate()
  {
   if(requesting||executing||(voiceEngine!=null||voiceDecoding)||IsDisposed||!Visible)return;GridBoardState snapshot=board().Snapshot();
   if(String.IsNullOrWhiteSpace(input.Text)){status.Text="请先说出或输入调整需求。";return;}
   string command=input.Text.Trim().TrimEnd('。','！','!');
   if(ink&&(command=="撤销"||command=="恢复上一配置"||command=="恢复上一曲线")){
    if(previous==null||!snapshot.Connected||!snapshot.Capable||!snapshot.Fresh||snapshot.Busy||snapshot.MapCrc!=current.Crc){status.Text="没有可核对的上一曲线，未发送。";return;}
    OfferPreset(previous);return;
   }
   if(ink&&(command=="恢复默认"||command=="恢复原始水墨")){OfferPreset(DefaultPlan());return;}
   if(snapshot.Connected&&snapshot.Busy){status.Text="板端正忙或有故障，请等待状态恢复后再生成。";return;}
   if(snapshot.Connected&&(!snapshot.Capable||!snapshot.Fresh)){status.Text="请先取得新鲜状态和 "+(ink?"ink_tone":"grid_map")+" 能力；离线生成请先断开旧板连接。";return;}
   RecoverContext(snapshot);
   if(snapshot.Connected&&snapshot.Capable&&snapshot.Fresh&&snapshot.MapCrc!=current.Crc){status.Text=ink?"板端曲线上下文未知，请先恢复原始水墨。":"板端网格未知，无法安全延续上下文。可点击恢复80×80，再确认部署。";return;}
   string text=input.Text;int ticket=++revision;bool apply=autoApply.Checked,ready=false;GridPlan baseline=current;proposed=null;requesting=true;RefreshState();status.Text=ink?"DeepSeek 正在生成水墨曲线…":"DeepSeek 正在生成网格分组…";
   try{DeepSeekSettings config=settings;System.Diagnostics.Stopwatch elapsed=System.Diagnostics.Stopwatch.StartNew();string json=await Task.Run(()=>request(config,text,baseline));cloudMilliseconds=elapsed.Elapsed.TotalMilliseconds;
    if(IsDisposed||Disposing||!Visible||ticket!=revision)return;
    GridBoardState after=board();if(after.Connected!=snapshot.Connected||(snapshot.Connected&&(after.Epoch!=snapshot.Epoch||after.ConfigId!=snapshot.ConfigId||after.MapCrc!=snapshot.MapCrc))){status.Text="生成期间板端配置或连接变化，请重新生成。";return;}
    GridPlan parsed=GridPlan.Parse(json);if(parsed.IsInk!=ink)throw new InvalidDataException("AI 返回了其他模型的方案，未发送。");
    SetProposal(parsed);ready=true;detail.Text="云端生成耗时："+cloudMilliseconds.ToString("F0")+" ms（不含语音和板端部署）\r\n"+detail.Text;}
   catch(Exception ex){if(!IsDisposed&&ticket==revision)status.Text=ex.Message;}finally{requesting=false;if(!IsDisposed)RefreshState();}
   if(ready&&apply&&autoApply.Checked&&ticket==revision&&!IsDisposed&&Visible){
    if(snapshot.Connected&&proposed!=null&&proposed.Crc==snapshot.MapCrc){status.Text="AI 没有改变参数，本次不自动发送或切换模型；请查看方案解释。";return;}Deploy();}
  }
  void SetProposal(GridPlan plan)
  {
   GridBoardState s=board();proposed=plan;proposalEpoch=s.Epoch;proposalConfig=s.ConfigId;proposalMapCrc=s.MapCrc;preview.Plan=plan;preview.Invalidate();
   detail.Text=ink?String.Format("256 字节色调表，CRC32 {0:x8}\r\n{1}\r\n\r\n{2}",plan.Crc,plan.Reason,plan.Json):String.Format("{0} 列 × {1} 行，160 字节，CRC32 {2:x8}\r\n{3}\r\n\r\n{4}",plan.X.Length,plan.Y.Length,plan.Crc,plan.Reason,plan.Json);
   status.Text=s.Connected&&s.Capable?"方案已校验，等待部署。":"方案可预览和导出；板端尚未连接或未支持此参数能力。";RefreshState();
  }
  void Deploy()
  {
   if(IsDisposed||requesting||executing||(voiceEngine!=null||voiceDecoding)||proposed==null)return;GridBoardState s=board();
   if(!s.Connected||!s.Capable||!s.Fresh||s.Busy){status.Text="方案已生成但未发送：请确认串口连接、板端能力、状态新鲜且无待执行配置。不会稍后补发。";RefreshState();return;}
   if(s.Epoch!=proposalEpoch||s.ConfigId!=proposalConfig||s.MapCrc!=proposalMapCrc){proposed=null;status.Text="板端配置已变化，请重新生成方案。";RefreshState();return;}
   byte[] random=new byte[4];using(System.Security.Cryptography.RandomNumberGenerator rng=System.Security.Cryptography.RandomNumberGenerator.Create())rng.GetBytes(random);
   requestId=BitConverter.ToUInt32(random,0);if(requestId==0)requestId=1;sent=proposed;sentPrevious=s.MapCrc==current.Crc?current:null;expectedCrc=proposed.Crc;appliedRecord=null;started=DateTime.UtcNow;executing=true;
   try{send(proposed.Packet(requestId,(uint)s.Epoch));proposed=null;status.Text=ink?"参数包已发送，等待 INK_ACK。":"参数包已发送，等待 CONFIG_ACK。";}
   catch(Exception ex){executing=false;sent=null;status.Text="发送失败："+ex.Message;}RefreshState();
  }
  internal void Receive(string line)
  {
   if(ink){
    if(line.StartsWith("INK_ACK "))line="CONFIG_ACK "+line.Substring(8);
    else if(line.StartsWith("INK_APPLIED "))line="CONFIG_APPLIED "+line.Substring(12);
    else if(line.StartsWith("INK_FRAME_PUBLISHED "))line="FRAME_PUBLISHED "+line.Substring(20);
    else if(!line.StartsWith("CONFIG_ERR ")&&!line.StartsWith("FAULT ")&&!line.StartsWith("ERR fault"))return;
   }
   if(!executing)return;
   if(line.StartsWith("CONFIG_ERR ")){HandleConfigError(line);return;}
   if(line.StartsWith("CONFIG_ERR ")||line.StartsWith("FAULT ")||line.StartsWith("ERR fault")){executing=false;sent=null;status.Text="板端拒绝或故障："+line;RefreshState();return;}
   if(!(line.StartsWith("CONFIG_ACK ")||line.StartsWith("CONFIG_APPLIED ")||line.StartsWith("FRAME_PUBLISHED ")))return;
   Dictionary<string,string> values=ParseFields(line);uint id,checksum,epoch;
   if(!values.ContainsKey("id")||!uint.TryParse(values["id"],out id)||id!=requestId||!values.ContainsKey("crc")||!uint.TryParse(values["crc"],NumberStyles.HexNumber,CultureInfo.InvariantCulture,out checksum)||checksum!=expectedCrc)return;
   uint requiredEpoch=unchecked((uint)proposalEpoch+(line.StartsWith("CONFIG_ACK ")?0u:1u));
   if(!values.ContainsKey("epoch")||!uint.TryParse(values["epoch"],out epoch)||epoch!=requiredEpoch)return;
   uint source;if(line.StartsWith("FRAME_PUBLISHED ")&&(!values.ContainsKey("source")||!uint.TryParse(values["source"],out source)))return;
   if(line.StartsWith("CONFIG_ACK "))status.Text="板端已接收并校验参数，等待帧边界应用。";
   else if(line.StartsWith("CONFIG_APPLIED ")){ApplySent();appliedRecord=line;status.Text="参数已应用，等待新配置处理帧发布。";}
   else{ApplySent();executing=false;status.Text="新配置帧已发布，耗时 "+(DateTime.UtcNow-started).TotalMilliseconds.ToString("F0")+" ms；尚无独立 HDMI 上屏确认。";SaveHistory(line);}
   RefreshState();
  }
  void HandleConfigError(string line)
  {
   Dictionary<string,string> values=ParseFields(line);int code;
   if(!values.ContainsKey("code")||!int.TryParse(values["code"],NumberStyles.Integer,CultureInfo.InvariantCulture,out code)){executing=false;sent=null;status.Text="板端返回未知 CONFIG_ERR，当前请求已结束；请查询 STATUS。";RefreshState();return;}
   bool applied=appliedRecord!=null;executing=false;sent=null;
   string detail=code==-1?"长度或格式错误":code==-2?"包 CRC 错误":code==-3?"request_id 或参数非法":code==-4?"epoch 已过期":code==-5?"忙或取消":"未知错误";
   status.Text=applied?"参数已收到 APPLIED；随后 CONFIG_ERR code="+code+"（"+detail+"），当前配置保留，状态待查询。":"参数被拒绝：CONFIG_ERR code="+code+"（"+detail+"），未自动重发。";RefreshState();
  }
  void ApplySent(){if(sent!=null){previous=sentPrevious;current=sent;sent=sentPrevious=null;}}
  internal static Dictionary<string,string> ParseFields(string line)
  {Dictionary<string,string> result=new Dictionary<string,string>();foreach(string part in line.Split(' ')){int eq=part.IndexOf('=');if(eq>0)result[part.Substring(0,eq)]=part.Substring(eq+1);}return result;}
  internal void Disconnected(){if(IsDisposed)return;StopVoiceInput();revision++;executing=false;proposed=sent=sentPrevious=previous=null;recoveryAttempted=false;current=DefaultPlan();preview.Plan=current;preview.Invalidate();status.Text="连接已断开，待执行方案和撤销上下文已清空。";RefreshState();}
  void RecoverContext(GridBoardState s)
  {
   if(executing||!s.Connected||!s.Capable||!s.Fresh||s.MapCrc==current.Crc)return;
   if(recoveryAttempted&&lastRecoveryCrc==s.MapCrc)return;recoveryAttempted=true;lastRecoveryCrc=s.MapCrc;previous=null;
   GridPlan match=DefaultPlan();if(match.Crc!=s.MapCrc)match=null;
   try{if(match==null&&Directory.Exists(HistoryDirectory)){foreach(string path in Directory.GetFiles(HistoryDirectory,"*.json").OrderByDescending(p=>p).Take(100)){
    try{FileInfo info=new FileInfo(path);if(info.Length>65536)continue;Dictionary<string,object> record=GridPlan.Serializer.DeserializeObject(File.ReadAllText(path)) as Dictionary<string,object>;
     if(record==null||!record.ContainsKey("plan")||!(record["plan"] is string))continue;GridPlan candidate=GridPlan.Parse((string)record["plan"]);if(candidate.IsInk==ink&&candidate.Crc==s.MapCrc){match=candidate;break;}}catch(ArgumentException){}catch(InvalidDataException){}catch(IOException){}
   }}}catch(IOException){}catch(UnauthorizedAccessException){}
   if(match==null)return;current=match;if(proposed==null){preview.Plan=current;preview.Invalidate();}
   status.Text="已按板端 CRC 恢复本机保存的参数上下文；不据此判断实际上屏。";
  }
  void RefreshState()
  {
   if(IsDisposed||Disposing)return;
   GridBoardState s=board();if(executing&&(DateTime.UtcNow-started).TotalSeconds>30){executing=false;sent=null;status.Text="等待反馈超时，实际状态未知；请查询板端状态。";}
   generate.Enabled=!requesting&&!executing&&(voiceEngine==null&&!voiceDecoding);confirm.Enabled=proposed!=null&&!requesting&&!executing&&(voiceEngine==null&&!voiceDecoding)&&s.Connected&&s.Capable&&s.Fresh&&!s.Busy&&s.Epoch==proposalEpoch&&s.ConfigId==proposalConfig&&s.MapCrc==proposalMapCrc;
   undo.Enabled=previous!=null&&!executing&&!requesting&&s.Connected&&s.Capable&&s.Fresh&&!s.Busy&&s.MapCrc==current.Crc;
   voice.Enabled=!requesting&&!executing;cancel.Enabled=requesting||(voiceEngine!=null||voiceDecoding);autoApply.Enabled=!executing;UpdateVoiceMeter();
  }
  void Export()
  {using(SaveFileDialog dialog=new SaveFileDialog{Filter="参数方案 JSON|*.json",FileName=ink?"ink-plan.json":"grid-plan.json"}){if(dialog.ShowDialog(this)!=DialogResult.OK)return;GridPlan plan=proposed??current;try{File.WriteAllText(dialog.FileName,plan.Json,Encoding.UTF8);File.WriteAllBytes(Path.ChangeExtension(dialog.FileName,ink?".tone.bin":".gridmap.bin"),plan.Map);status.Text="已导出 JSON 和"+plan.Map.Length+"字节参数。";}catch(Exception ex){status.Text=ex.Message;}}}
  internal static string TestHistoryDirectory=null;
  string HistoryDirectory{get{return TestHistoryDirectory??Path.Combine(AppPaths.LocalData,"MosaicConsole",ink?"ink-history":"grid-history");}}
  void SaveHistory(string published)
  {try{Directory.CreateDirectory(HistoryDirectory);File.WriteAllText(Path.Combine(HistoryDirectory,DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+requestId+".json"),GridPlan.Serializer.Serialize(new{plan=current.Json,config_id=requestId,crc=current.Crc,applied=appliedRecord,published=published,elapsed_ms=(DateTime.UtcNow-started).TotalMilliseconds}),Encoding.UTF8);}catch(IOException){status.Text+=" 历史记录写入失败。";}catch(UnauthorizedAccessException){status.Text+=" 无权写入历史记录。";}}
 }
 internal sealed class GridPreview:Control
 {
  public GridPlan Plan;public GridPreview(){DoubleBuffered=true;BackColor=Color.White;}
  protected override void OnPaint(PaintEventArgs e)
  {
   base.OnPaint(e);if(Plan==null||Width<30||Height<30)return;
   if(Plan.IsInk){
    Rectangle r=new Rectangle(30,14,Math.Max(1,Width-50),Math.Max(1,Height-45));
    using(Pen gray=new Pen(Color.LightGray))e.Graphics.DrawLine(gray,r.Left,r.Bottom,r.Right,r.Top);
    using(Pen curve=new Pen(Color.FromArgb(32,108,99),2))for(int x=1;x<256;x++)e.Graphics.DrawLine(curve,r.Left+(x-1)*r.Width/255f,r.Bottom-Plan.Map[x-1]*r.Height/255f,r.Left+x*r.Width/255f,r.Bottom-Plan.Map[x]*r.Height/255f);
    e.Graphics.DrawString("0",Font,Brushes.DimGray,r.Left,r.Bottom+4);e.Graphics.DrawString("255",Font,Brushes.DimGray,r.Right-22,r.Bottom+4);return;
   }
   float scale=Math.Min((Width-24)/640f,(Height-24)/480f),left=(Width-640*scale)/2,top=(Height-480*scale)/2;int sy=0,row=0;
   foreach(int h in Plan.Y){int sx=0,col=0;foreach(int w in Plan.X){RectangleF r=new RectangleF(left+sx*8*scale,top+sy*6*scale,w*8*scale,h*6*scale);using(Brush b=new SolidBrush((row+col)%2==0?Color.FromArgb(212,233,235):Color.FromArgb(242,222,187)))e.Graphics.FillRectangle(b,r);e.Graphics.DrawRectangle(Pens.White,r.X,r.Y,r.Width,r.Height);sx+=w;col++;}sy+=h;row++;}
  }
 }
}
