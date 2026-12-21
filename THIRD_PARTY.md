# 第三方依赖

安装包构建脚本使用 WiX Toolset 的 Deployment Tools Foundation（DTF）。仓库不包含 NuGet 缓存或第三方预编译文件。安装包内的自定义操作使用 DTF 运行库。

| NuGet 包 | 版本 | 许可证 |
| --- | --- | --- |
| [WixToolset.Dtf.CustomAction](https://www.nuget.org/packages/WixToolset.Dtf.CustomAction/5.0.2) | 5.0.2 | [Microsoft Reciprocal License](https://licenses.nuget.org/MS-RL) |
| [WixToolset.Dtf.WindowsInstaller](https://www.nuget.org/packages/WixToolset.Dtf.WindowsInstaller/5.0.2) | 5.0.2 | [Microsoft Reciprocal License](https://licenses.nuget.org/MS-RL) |

[WiX Toolset 源码](https://github.com/wixtoolset/wix) · [下载和校验脚本](share/BuildLocations.ps1)

Windows、.NET Framework 和可选的 Windows SDK 签名工具沿用各自的许可。游戏客户端、ACE 驱动和游戏文件不包含在仓库或安装包中。

### NVIDIA 显示接口

4.20 的可选拉伸功能通过系统已安装的 NVIDIA 驱动调用 [NVAPI 公开显示接口](https://docs.nvidia.com/nvapi/group__dispcontrol.html)。安装包不分发显卡驱动或 SDK。可对照 [NVAPI 头文件](https://github.com/NVIDIA/nvapi/blob/main/nvapi.h) 和 [公开接口编号](https://github.com/NVIDIA/nvapi/blob/main/nvapi_interface.h) 核对 Windows x64 接口布局。
