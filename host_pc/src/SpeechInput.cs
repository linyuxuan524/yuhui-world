using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Speech.Recognition;
using System.Speech.AudioFormat;

namespace MosaicConsole
{
    internal static class SpeechInput
    {
        public const float ProposalConfidence = 0.45f;

        public static RecognizerInfo FindChineseRecognizer()
        {
            return SpeechRecognitionEngine.InstalledRecognizers()
                .FirstOrDefault(info => info.Culture.Name == "zh-CN");
        }

        public static SpeechRecognitionEngine CreateEngine(RecognizerInfo recognizer)
        {
            SpeechRecognitionEngine engine = new SpeechRecognitionEngine(recognizer);
            try
            {
                GrammarBuilder commands = new GrammarBuilder { Culture = recognizer.Culture };
                commands.Append(new Choices(CommandPhrases()));
                // With neural decoding, SAPI only locates the whole spoken
                // sentence. A short closed command grammar could end it early.
                if (!LocalSpeechDecoder.Available) engine.LoadGrammar(new Grammar(commands) { Name = "TriModelCommands", Priority = 1 });
                engine.LoadGrammar(new DictationGrammar { Name = "ChineseDictation" });
                engine.EndSilenceTimeout = TimeSpan.FromMilliseconds(1400);
                engine.EndSilenceTimeoutAmbiguous = TimeSpan.FromMilliseconds(1800);
                engine.MaxAlternates = 5;
                return engine;
            }
            catch { engine.Dispose(); throw; }
        }

        internal static MicrophoneInput AttachMicrophone(SpeechRecognitionEngine engine)
        {
            MicrophoneInput microphone = SpeechSettingsForm.OpenSelected();
            try { engine.SetInputToAudioStream(microphone, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono)); return microphone; }
            catch { microphone.Dispose(); throw; }
        }

        private static string[] CommandPhrases()
        {
            List<string> phrases = new List<string>();
            foreach (string prefix in new[] { "", "切换到", "切换成", "换成", "改成", "请切换到", "帮我切换到", "我想要" })
                foreach (string model in new[] { "水墨", "水墨风格", "马赛克", "彩色网格", "漫画", "漫画风格", "卡通" })
                    phrases.Add(prefix + model);
            phrases.AddRange(new[] { "查询状态", "设备状态", "当前模型", "查询能力", "支持哪些模型", "能做什么", "撤销", "撤销上一配置", "恢复上一配置", "取消方案" });
            // Preserve negative and unsupported requests instead of forcing a model choice.
            phrases.AddRange(new[] { "不要切换到水墨", "不要切换到漫画", "不要切换到马赛克", "把水墨调得更浓", "把水墨调得更淡" });
            phrases.AddRange(new[] { "网格改成四十乘四十", "网格改成二十乘二十", "恢复八十乘八十", "中间保留细节，两侧格子更大", "网格再粗一点", "网格再细一点" });
            phrases.AddRange(new[] {
                "原版换成蓝金版画", "把原版改成蓝金版画", "A2改成蓝金版画", "改成蓝金版画", "改成蓝金漫画感",
                "换成黑白版画", "恢复原版配色", "暗部再浓一点", "墨色浓一点", "轮廓更明显",
                "马赛克更粗一点", "模糊一点"
            });
            return phrases.ToArray();
        }
    }
}
