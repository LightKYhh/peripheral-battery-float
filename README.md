# 外设电量 · Peripheral Battery Float

一款 Windows 小工具，把鼠标、键盘和耳机的剩余电量放进一个可拖动、始终置顶的小窗口。无需管理员权限，不联网，也不需要注册账号。

## 下载使用

1. 到 [Releases](https://github.com/LightKYhh/peripheral-battery-float/releases) 下载 **PeripheralBatteryFloat-v2.2.0-win.zip**。
2. 解压后双击 **PeripheralBatteryFloat.exe**。首次打开会自动扫描已连接设备。
3. 拖动标题移动窗口；点「刷新」可以立刻读数，窗口打开时也会每两分钟刷新。
4. 「设备列表」会列出已识别的设备，即使该设备无法提供电量。选中一项后点「重命名」或按 **F2**；清空昵称再保存即可恢复原名。

支持 Windows 10 或 Windows 11，建议使用系统自带的 .NET Framework 4.8。程序未签名；若系统提示风险，先核对下载来源和 SHA-256，不需要关闭杀毒软件。

## 电量兼容性

| 连接方式 | 电量读取 |
| --- | --- |
| 蓝牙 | 优先使用 Windows 报告的电量，或读取已连接、已配对 BLE 设备的标准 Battery Service；取决于设备与 Windows 是否提供数据，此版本尚未在其他蓝牙硬件上实测。 |
| USB / 2.4 GHz | 适配 MCHOSE M7（5253:1021）、使用兼容 BY 电量协议的 3554:FA09 无线键盘、HECATE G5 Max（35BB:A00B/A211；已实测 A00B 接收器）。同一个接收器编号可能对应不同固件，不保证通用。 |
| 其他 USB 鼠标、键盘和音频设备 | 可列出 Windows 识别到的设备。没有适配的协议时，不显示百分比。 |

「—」表示暂时没有可用读数，不代表电量为零。关机、休眠或只插着接收器时，可能出现这种情况。已在一台 Windows 11 电脑上验证三类 2.4 GHz 设备读取、设备列表和昵称存取；未做所有品牌或 Windows 10 的真机兼容性验证。

## 本地构建

在 64 位 Windows 的 PowerShell 运行：

    powershell -NoProfile -File .\build.ps1 -Check

脚本调用系统的 .NET Framework C# 编译器和 Windows 元数据，不下载包。输出在 **dist**。加 **-Check** 会校验数据解析、昵称保存/恢复，并读取当前连接的设备；诊断文本只写在本地 **dist**，不会纳入版本控制。

## 数据

昵称保存在当前 Windows 用户目录下的应用数据中。程序不联网、不记录按键、不自动启动，不更改 HID 配置、固件或配对。便携包不包含昵称、日志或硬件标识。协议来源见 [第三方参考](THIRD_PARTY_NOTICES.md)。
