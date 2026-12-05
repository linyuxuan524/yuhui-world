# 环境与第三方组件

## Windows 上位机

使用 .NET Framework 4.x、Windows Forms 与 System.Speech。运行仓库根目录下的 `host_pc/Build-App.ps1`，输出为 `host_pc/build/MosaicConsole.exe`。脚本使用 Windows Framework64 自带的 C# 编译器。语音输入需要麦克风及相应服务配置，AI 服务地址、模型和凭据通过程序设置填写。[Microsoft .NET Framework](https://dotnet.microsoft.com/en-us/download/dotnet-framework)

协议自检入口为 `host_pc/tests/Run-ProtocolSelfTest.ps1`，可在无板卡的环境运行。

## FPGA 与 RISC-V

比赛环境为 Efinity 2026.1.132 Windows x64、Efinity RISC-V IDE 2026.1.0.7 和 Ti60F225。通过厂商支持中心获取工具及许可，再通过 Efinity IP Manager 和官方开发板工程生成对应 Sapphire SoC、DDR、MIPI、HDMI 与接口资源。[Efinix Support Center](https://www.efinixinc.com/support/)

将 `fpga/rtl` 中的团队模块集成到对应的板级顶层。将 `firmware/application` 中的应用接入该 SoC 配套 BSP，按生成的寄存器和内存映射提供驱动头文件及链接配置。此公开版提供模块源码，完整综合入口还需要生成 IP、约束、平台驱动和模型资产。比赛 Flash 模型区使用基址 `0x00400000`，重建时需核对自己的内存布局。

Efinix USB 下载驱动请随官方工具获取并按实际接口安装。其他下载器应根据各自官方说明选用驱动。

## ESP32-S3 触摸桥

在 ESP-IDF 5.5.2 环境中进入 `esp32_touch_probe`，执行 `idf.py set-target esp32s3` 和 `idf.py build`。组件管理器按 `main/idf_component.yml` 下载 USB HID 依赖，比赛使用版本为 1.2.1。首次构建或刷写前核对板型、引脚、分区和 USB Host 接线。[ESP-IDF 5.5.2](https://github.com/espressif/esp-idf/releases/tag/v5.5.2)

比赛接线为 GPIO17 TX → FPGA RX、GPIO18 RX → FPGA TX，双方共地，实体 UART 使用 3.3 V、115200、8N1。触摸屏 USB 接 ESP 原生 Host 口。ESP 调试串口驱动按实际芯片安装。[接线图](../images/wiring.png)

## 手势与训练

手势脚本使用 Python 3.12 x64，依赖版本见 `gesture/requirements-lock.txt`。在独立 Python 环境执行 `python -m pip install -r gesture/requirements-lock.txt`。手部模型按 MediaPipe 官方说明获取，放到 `gesture/models/hand_landmarker.task`。比赛模型 SHA-256 为 `fbc2a30080c3c557093b5ddfc334698132eb341044ccee322ccf8bcf3607cde1`。[MediaPipe Hand Landmarker](https://ai.google.dev/edge/mediapipe/solutions/vision/hand_landmarker)

`training` 保存历史训练和导出脚本。运行前需准备各自的原始样本、教师模型、检查点与 PyTorch 环境，并调整脚本中的历史数据路径。独立复训和重新导出全部比赛资产仍需补齐这些输入。
