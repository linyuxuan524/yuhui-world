# 语绘世界 · 实时多风格图像转换系统

2026 全国大学生嵌入式芯片与系统设计竞赛 FPGA 赛道 · 易灵思赛题一 · Ti60F225

摄像头采集的人物与场景可在原画、水墨、马赛克和漫画之间切换。FPGA 执行图像处理与视频输出，上位机将语音和文字描述转换为风格参数。触摸屏支持按住、拖动局部粗像素区域，抬手后恢复。

![原画与三种风格实拍](images/styles.png)

## 系统与交互

- 水墨强调墨色层次与晕染观感，提供国风艺术展示体验。
- 马赛克通过像素块弱化画面细节，触摸操作可进一步增强局部效果。
- 漫画结合网络预测、原图引导重建与稀疏清理，生成简化色块和边缘。
- 三种模型共用计算与存储通路，由 RISC-V 协调模型切换与结果发布。
- Mosaic Console 提供语音与文字调参、模型切换和实时遥测，并支持本地手势输入。

![系统总览](images/architecture.png)
![上位机界面](images/console.png)
![触摸交互过程](images/touch.png)

## 源码入口

| 目录 | 内容 |
|---|---|
| [host_pc](host_pc/) | C# 上位机、语音与 AI 参数处理、协议及构建入口 |
| [fpga/rtl](fpga/rtl/) | 团队实现的共享计算、DMA 与漫画处理 RTL |
| [firmware/application](firmware/application/) | RISC-V 应用层的模型、控制、调度与触摸处理 |
| [esp32_touch_probe](esp32_touch_probe/) | ESP32-S3 触摸桥应用，USB HID 到实体 UART |
| [gesture](gesture/) | MediaPipe 手势识别接入与依赖版本 |
| [training](training/) | 水墨、Grid80 和漫画的历史训练、适配及验证脚本 |
| [results/fps.csv](results/fps.csv) | 比赛版实板计数与帧率记录 |

## 查看与构建

公开版独立保存团队实现与比赛成果，使用新的提交历史。上位机可在 Windows 上编译，进入仓库根目录执行下列命令。

```powershell
./host_pc/Build-App.ps1
./host_pc/build/MosaicConsole.exe
```

完整硬件工程的重建还需要自行获取 Efinix SDK、BSP、生成 IP 和板级工程。部署模型、比赛 BIT/ELF、厂商源码与历史交付 ZIP 存于团队的私有归档。运行上位机的下载功能时，需要提供已获授权的板卡工具和匹配的部署文件。[依赖与环境说明](docs/SETUP.md)

## 实板表现

下表来自 2026-10-31 R3P2 比赛版本的约 20 秒统计窗口。加速器时钟为 150 MHz，风格结果为 640×360，HDMI 显示为 1920×1080、约 60 Hz。发布帧率按新结果发布数和窗口长度计算。

| 风格 | 发布帧数 | 发布帧率 |
|---|---:|---:|
| 水墨 | 340 | 16.90 FPS |
| 马赛克 Grid80 | 470 | 23.42 FPS |
| 漫画 A2 | 303 | 15.06 FPS |

公开版验证覆盖上位机编译、协议自检和文件检查。完整 FPGA 重新综合、空板恢复和三模型重新训练需要另行准备依赖及硬件。[实测原始数据](results/fps.csv)

## 团队与使用说明

比赛工程由 [linyuxuan524](https://github.com/linyuxuan524)、[erdonghu3-svg](https://github.com/erdonghu3-svg) 和 [xiaoxubrz](https://github.com/xiaoxubrz) 协作完成。原始协作提交保存在团队私有归档中，公开版保留对应来源记录。[来源与第三方组件说明](docs/SOURCES.md)

团队代码的使用与再分发授权请通过仓库维护者确认。第三方软件及模型按各自许可获取和使用。
