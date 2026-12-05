using System;
using System.Windows.Forms;

namespace MosaicConsole
{
    internal sealed partial class MainForm
    {
        private readonly Label viewStatusLabel = new Label();
        private bool triPreviewCapable;
        private TriPreviewStatus triPreview;
        private DateTime lastPreviewAt=DateTime.MinValue;
        private int pendingView=-1, agentPendingView=-1;
        private DateTime viewRequestedAt=DateTime.MinValue;
        private byte? publishedFpsView;

        private bool PreviewFresh { get { return triPreview!=null && (DateTime.Now-lastPreviewAt).TotalSeconds<=2.5; } }
        private bool ParameterSending { get { return (gridAiForm!=null&&gridAiForm.Executing) || (inkAiForm!=null&&inkAiForm.Executing) || (a2AiForm!=null&&a2AiForm.Executing); } }
        private bool PreviewParameterBusy { get { return triPreviewCapable && (!PreviewFresh || pendingView>=0 || triPreview.Switching || triPreview.Active==1 || triPreview.Error!=0); } }
        private bool CanSwitchPreview
        {
            get { return TriSerialReady() && triPreviewCapable && PreviewFresh && triPreview.Error==0 && !triPreview.Switching && pendingView<0
                && !agentAwaitingDeploy && !ParameterSending && !triStatusIsBusy() && triStatus!=null && triStatus.Pending<0 && triStatus.State!=3 && triStatus.Phase!=255 && triStatus.Error==0 && (DateTime.Now-lastTriStatusAt).TotalSeconds<=2.5; }
        }

        private void ResetPreviewConnection()
        {
            triPreviewCapable=false;triPreview=null;lastPreviewAt=DateTime.MinValue;pendingView=agentPendingView=-1;
            viewRequestedAt=DateTime.MinValue;publishedFpsView=null;
            SetViewSelection(0,false);viewStatusLabel.Text="画面状态  等待连接";
        }

        private void SetPreviewCapabilities(string line)
        {
            triPreviewCapable=protocol3 && TriPreviewStatus.SupportsCommands(line);
            if (triPreviewCapable && TriSerialReady()) SendTriByte('v');
            else if(!triPreviewCapable) { triPreview=null;pendingView=agentPendingView=-1;lastPreviewAt=DateTime.MinValue; }
            UpdatePreviewControls();
        }

        private void ReceivePreviewLine(string line)
        {
            TriPreviewStatus status=TriPreviewStatus.Parse(line);
            if(status==null) { AppendLog("[画面] 无效 PREVIEW 回报，保留上一状态。");return; }
            if(!triPreviewCapable)return;
            triPreview=status;lastPreviewAt=DateTime.Now;lastFrameAt=DateTime.Now;noResponseLogged=false;
            if(pendingView>=0 && status.Error==0 && !status.Switching && status.Shown==pendingView)
            {
                AppendLog(pendingView==1?"板端 PREVIEW 回报：原画720P已成为显示源。":"板端 PREVIEW 回报：已恢复风格显示源。");
                pendingView=-1;viewRequestedAt=DateTime.MinValue;
            }
            UpdatePreviewControls();UpdateAgentAvailability();
        }

        private void UpdatePreviewControls()
        {
            if(!serialUsesTriProtocol)return;
            if(pendingView>=0 && (DateTime.Now-viewRequestedAt).TotalSeconds>6)
            {
                pendingView=-1;viewRequestedAt=DateTime.MinValue;
                AppendLog("画面切换回报超时，未自动重发；请查询状态后重试。");
            }
            byte shown=triPreview==null?(byte)0:triPreview.Shown;
            SetViewSelection(shown,CanSwitchPreview);
            if(!triPreviewCapable) { viewStatusLabel.Text="画面状态  等待原画能力回报";return; }
            if(!PreviewFresh) { viewStatusLabel.Text="画面状态  等待 PREVIEW 回报";return; }
            if(triPreview.Error!=0) { viewStatusLabel.Text="画面状态  板端异常，请查询";return; }
            if(pendingView>=0 || triPreview.Switching)
            { viewStatusLabel.Text="画面状态  切换中，等待板端回报";return; }
            string fps=publishedFpsView.HasValue && publishedFpsView.Value==shown && lastMetricsAt!=DateTime.MinValue
                ? publishValue.Text+" FPS" : "--";
            viewStatusLabel.Text=(shown==1?"画面  原画 1280×720":"画面  "+TriAgentInterpreter.ModelName(triCurrentModel))+"\n新画面  "+fps;
        }

        private bool WritePreviewRequest(byte mode)
        {
            pendingView=mode;viewRequestedAt=DateTime.Now;publishedFpsView=null;
            try { SendTriByte(mode==1?'p':'e');SendTriByte('v');SendTriByte('s'); }
            catch(Exception error)
            {
                pendingView=-1;triPreview=null;lastPreviewAt=DateTime.MinValue;
                agentStageLabel.Text="执行：发送失败，实际画面状态未知，请重新连接查询。";
                AppendLog("画面切换串口发送失败："+error.Message);UpdatePreviewControls();return false;
            }
            AppendLog(mode==1?"已请求原画720P，等待 PREVIEW 显示源回报。":"已请求恢复风格画面，等待 PREVIEW 显示源回报。");
            UpdatePreviewControls();return true;
        }

        private void ConfirmViewPlan()
        {
            int target=agentPendingView;agentPendingView=-1;agentPendingModel=agentPlanModel=-1;
            if(!CanSwitchPreview || triStatus.Model!=agentPlanExpectedModel || triStatus.Epoch!=agentPlanExpectedEpoch)
            { agentStageLabel.Text="执行：板端状态已变化或正在切换，请查询后重新生成方案。";UpdateAgentAvailability();return; }
            if(triPreview.Shown==target)agentStageLabel.Text="执行：当前已经是目标画面。";
            else if(WritePreviewRequest((byte)target))agentStageLabel.Text="执行：已请求切换画面，等待板端回报。";
            UpdateAgentAvailability();
        }
    }
}
