# 文件来源与第三方组件

本仓库于 2026-12-06 从团队 R3P2 最终归档中选取文件，创建独立公开历史。源版本提交为 `b4489b3be84d0691bca767e539beb44d4b2b6790`，新增公开版说明和构建验证记录。团队原始历史和发布附件由原私有仓库继续保存。

| 公开目录 | 原归档中的来源 |
|---|---|
| host_pc | competition/r3p2/host_pc 的 src、构建脚本及协议测试 |
| fpga/rtl | competition/r3p2/fpga/source/verified_release/src/rtl |
| firmware/application | competition/r3p2/fpga/firmware_source/default |
| esp32_touch_probe | competition/r3p2/esp32_touch_probe 的应用、CMake 和默认配置 |
| gesture | competition/r3p2/gesture 的 Python 脚本与依赖清单 |
| training | competition/training 的 Python 源码 |
| images、results | competition/images 和 competition/reports/fps.csv |

Efinix 平台源码、BSP、SoC 生成文件与 IP 请通过厂商渠道获得。ESP-IDF、USB HID 组件、MediaPipe、OpenCV、NumPy 与 .NET Framework 由使用者按环境说明安装，授权以相应项目为准。

发布范围为上述源码、图像、统计数据和公开版文档。固件与位流二进制、模型权重、第三方源码目录、运行时个人配置、压缩交付包和原仓库 Git 历史由团队私有归档保存。
