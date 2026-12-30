# 联想功能调研和开源安全核查

核查日期为 2026 年 12 月 30 日。这里记录公开证据、本项目实现和未覆盖的能力。

## 一键加速是否会让 Chrome 标签休眠

[联想电脑管家官网](https://guanjia.lenovo.com.cn/)和[官方更新日志](https://guanjia.lenovo.com.cn/history.html)确认它提供一键加速、内存清理、内存动态调优和性能调度。公开说明没有披露完整实现，也没有说明它会调用 Google Chrome 的标签卸载接口。

[联想浏览器官网](https://browser.lenovo.com.cn/)单独介绍了闲置标签优化。[Google 的说明](https://support.google.com/chrome/answer/12929150?hl=zh-Hans)也确认 Chrome 自身会停用部分闲置标签，重新访问时加载。只观察到网页重新加载，无法判定由哪个工具触发。

本项目将两项操作分开。普通整理支持 Chrome 和其他符合条件的应用，通过 [IsProcessCritical](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-isprocesscritical) 排除关键进程，再使用 [EmptyWorkingSet](https://learn.microsoft.com/en-us/windows/win32/api/psapi/nf-psapi-emptyworkingset) 收缩进程工作集。Chrome 标签休眠由自有扩展使用 [tabs.discard](https://developer.chrome.com/docs/extensions/reference/api/tabs#method-discard)，只在用户主动请求后检查符合条件的标签。浏览器可能拒绝请求。具体保护规则见[使用说明](README.md)。

## 功能对应关系

依据[联想电脑管家功能介绍](https://guanjia.lenovo.com.cn/help2.html)、[更新日志](https://guanjia.lenovo.com.cn/history.html)和[联想游戏电脑指南](https://download.lenovo.com/manual/legion7_16_7/user_guide/zh-chs/prc/moreinfo_pcm.html)整理。不同年代、版本和机型具备的功能有差异。

| 联想公开列出的能力 | 本项目支持的操作 | 使用边界 |
| --- | --- | --- |
| 一键加速、内存优化 | 应用排行、趋势、按项和批量整理、记住排除、复测 | 不强退进程，不启用全系统缓存清空或自动调度 |
| 体检、硬件状态 | CPU、内存、系统盘、电源、电池、系统和显卡信息、压力建议 | 温度需要本机已有的兼容接口，硬件详情使用系统信息 |
| 开机加速 | 最近一次可用启动耗时、启动记录和 Windows 启动项管理 | 不虚报可缩短的秒数，不自动禁用启动项 |
| 空间清理、重复文件 | 临时文件、回收站、崩溃转储和部分缓存的占用统计，指定目录文件内容比对 | 通过文件定位与 Windows 清理界面操作，不清浏览记录、注册表或个人下载 |
| 网络监控、测速 | 网卡收发速率、系统用量入口和经确认的网页测速 | 多个联网接口会合计，不拦截流量或限速 |
| 杀毒、安全防护、驱动、弹窗、软件管理 | Defender 实时防护状态和 Windows 安全中心、可选驱动更新、通知、应用管理入口 | 通知设置不能拦截所有第三方广告。没有自建杀毒引擎、原厂驱动库或静默安装 |
| 电源和游戏性能 | 节电与供电状态，电源、游戏模式和图形首选项入口 | 机型专属风扇、超频、独显直连、充电阈值和联想专有调度依赖厂商硬件与服务，未接管 |

系统入口按[微软的 Windows 设置 URI 文档](https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-settings)选择。某些入口要求对应系统版本或硬件。没有集成联想账号、售后、软件商店、云端清理或其他厂商服务。

## 四个开源项目如何使用

只考虑核查当日官方 GitHub 仓库至少 1,000 星的项目。星数仅用于初筛。链接指向本次查看的固定提交。没有运行或捆绑这些项目的安装包、驱动、扩展、脚本、库或源码。

| 官方项目与固定提交 | 当日星数 | 许可证 | 审查重点和采用方式 |
| --- | ---: | --- | --- |
| [Mem Reduct](https://github.com/henrypp/memreduct/tree/f425cf0a168b159cd4613660c67408a9c8de1921) | 11,989 | GPL 3.0 | 查看内存分类、提权、系统缓存操作及子模块声明。借鉴分类展示，系统缓存只读 |
| [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/ba9a4df0d5c0395bc993509d8bfc8520e393c3e2) | 9,786 | MPL 2.0 | 查看项目依赖、驱动安装、数据服务和传感器定义。本项目兼容既有本机数据接口，不加载其驱动 |
| [WinMemoryCleaner](https://github.com/IgorMundstein/WinMemoryCleaner/tree/7e63176491cd673f56ae6ba91bbd0c131918c3b3) | 5,574 | GPL 3.0 | 查看进程排除、工作集、权限调整、服务安装和构建步骤。独立实现可选的应用排除记录，不安装系统服务 |
| [Auto Tab Discard](https://github.com/rNeomy/auto-tab-discard/tree/a0a4acd70750b94cc8fb8d84ff23582357373b15) | 1,270 | MPL 2.0 | 查看扩展清单、标签判断、网站保护和队列。独立实现按主机名保护，只凭明确操作触发，无定时自动休眠 |

### 硬件接口的实际边界

上游有[旧版 WMI 输出失效的报告](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/issues/2143)。按当前 [HTTP 服务源码](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/ba9a4df0d5c0395bc993509d8bfc8520e393c3e2/LibreHardwareMonitor.Windows.Forms/Utilities/HttpServer.cs)核对 `data.json` 及传感器类型、标识与原始读数。仅在点击时向固定回环地址发出 GET，超时为 2 秒，响应上限为 1 MiB，禁用重定向、代理、Cookie 和默认凭据，不调用任何控制接口。返回内容仅用于显示，不作为系统调节依据。本地其他程序也可能占用该端口，读数无法作为硬件安全依据。

### 核查范围与风险

1. 在官方仓库核对提交和许可证。只将选定 Git 对象导出为文本，逐份核对对象标识。共 34 份，包含 Mem Reduct 5 份、LibreHardwareMonitor 14 份、WinMemoryCleaner 7 份、Auto Tab Discard 8 份。检查了相关入口、依赖声明、联网、进程调用、权限、安装服务和持久化行为。
2. 核查当天，[Mem Reduct](https://github.com/henrypp/memreduct/security)、[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/security)、[WinMemoryCleaner](https://github.com/IgorMundstein/WinMemoryCleaner/security)和 [Auto Tab Discard](https://github.com/rNeomy/auto-tab-discard/security) 的 GitHub 安全页均未列出已发布的项目安全公告。这不能排除漏洞、供应链问题或未披露的风险。
3. [Mem Reduct 的仿冒站报告](https://github.com/henrypp/memreduct/issues/323)描述了恶意安装包。[LibreHardwareMonitor 的问题区](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/issues/2296)也有冒名网站报告。报告涉及第三方分发渠道，不能据此认定官方仓库包含恶意代码。
4. 使用本机 Microsoft Defender 自定义扫描检查了上述 34 份原始文本，未发现威胁。核查范围不包含全部上游文件、子模块、传递依赖、发布包和驱动。没有把这些可执行组件引入项目。后续版本需重新核查，星数、静态检查和单次扫描都不能保证绝对安全。

### 本次交付验证

2026 年 12 月 30 日用 Microsoft Defender 4.18.26110.10 和特征库 1.469.20.0 对待提交的程序、代码及解包后的消息宿主、扩展和清单执行自定义扫描，未发现威胁。运行前可使用 PowerShell 核对下载文件。

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath .\一键加速.exe
```

此次仓库内可执行文件的 SHA-256 为 `EC5228D87AD126540997863940F0004297F475ECBC0C077880A0D85F8FDBB306`。这只能用于比对本次文件是否相同。程序未做代码签名，自行重新编译的哈希也可能不同。

在独立的 Chrome for Testing 161 个人资料中，使用真实 15 分钟门槛验证了两个窗口。开启网站保护时没有标签被助手卸载。取消保护后，助手在 9 个标签中只卸载了 1 个闲置测试页，原标签点回后重新加载。其余 8 个保留，测试表单输入仍在。浏览器侧和 Windows 本机消息宿主分别测试，通信测试使用独立管道并模拟前台切换。没有向日常使用的 Chrome 注册扩展。温度接口使用本机模拟响应测试，未连接真实硬件传感器。
