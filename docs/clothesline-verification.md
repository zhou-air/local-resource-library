# 晾衣绳原型验证与交付记录

日期：2026-10-21。测试使用独立临时资源库和生成的文件，未以用户原文件做拖放或删除测试。

## 构建与回归

| 实际检查 | 结果 |
| --- | --- |
| 整个解决方案 Release x64 构建 | 通过，0 警告、0 错误 |
| ClotheslineChecks | 8/8 组，87 断言 |
| Core | 58/58 |
| Explorer model | 26/26，含固定晾衣绳入口与关系移除 |
| URL | 23/23 |
| CoreConcurrency | 11/11 |
| ResourceInteraction | 16/16，285 断言 |
| MCP | 274 断言，实际 stdio 子进程 |
| LAN | 16/16，实际隔离 HTTP 服务 |

ClotheslineChecks 覆盖显式创建、固定名称与 ID、数据库版本保持 5、旧客户端保护、同名普通项目冲突保留、文件/文件夹/URL 混合导入、重复挂载、仅取消关系、失败整批回滚、8 个独立服务并发初次挂载、重启持久化、撤销及外部移除重加冲突、轮询不访问无关资源路径。

## 原生桌面验证

原生验证脚本：`scripts/test-clothesline-native.ps1`。最终整轮 **通过**，27 条成功记录（含两次源资源选择检查）。测试环境：主屏 2560×1440、144 DPI，即 150% 缩放。脚本使用真正的 Explorer 窗口、Windows 输入和 WPF OLE 拖放，并独立读取 SQLite 与目标文件夹。

| 实际操作 | 结果 |
| --- | --- |
| 打开资源库 | 自动启动使用同一数据目录的晾衣绳 |
| Explorer 一次拖入文字文件、图片和文件夹 | 顶边自动展开，三项保存原路径引用 |
| 重复拖入相同三项 | 无重复资源或挂载关系 |
| 主资源库右键挂载已有资源 | 保留原 Item ID，固定分组及桌面同步 |
| Ctrl 多选三卡，拖入另一个 Explorer 窗口 | 原生 Copy 完成；目标文件内容、文件夹子项正确 |
| 普通拖出完成 | 原文件与挂载关系全部保留 |
| 双击文件夹卡片 | Windows 打开原文件夹 |
| 鼠标离开、顶边悬停 | 延迟收起、再次展开 |
| 隔离测试库的自定义全局快捷键 | 成功注册、跨应用唤出；退出后可重新注册 |
| 统一入口挂载 HTTP/HTTPS URL | 保存网址资源并显示 |
| 右键取下 | 只删除晾衣绳关系；资源记录、原文件和其他项目关系保留 |
| 测试路径在外部失效 | 卡片显示失效状态，记录保留 |
| 第二次调用、退出、重启 | 单实例转发、窗口释放，恢复原挂载 Item ID |
| 主程序进程结束 | 伴随程序随之退出，热键释放 |
| 最终 SQLite 回读 | integrity_check=ok，foreign_key_check 无问题 |

原始报告与日志保存在仓库本地 `artifacts/clothesline-native-99177186626d4718a8841954b7e461d1/`。测试程序和测试 Explorer 窗口已关闭。此前测试暴露的右键/收起重绘竞态已修复，并由最终完整运行复验。

![实际测试窗口](clothesline-preview.png)

截图通过 PrintWindow 只捕获测试晾衣绳 HWND，没有捕获用户桌面或私人窗口。图中黑色是该捕获方式显示的透明区域，实际运行是透明浮层。已检查静态可读性；没有进行动画帧率测量，也不将截图表述为全面视觉验收。

## 发布包实际启动

自包含运行包已在本机启动，主程序与 `clothesline` 伴随进程均正常响应。原资源库仍为 schema 5，现有 162 条资源记录保留，新增固定系统项目，未向原库导入测试资源。旧主程序通过实际托盘退出菜单正常结束，没有强制终止。

本机 `Ctrl+Alt+L` 已被其他程序占用，按用户选择将本机设置保存为 **Ctrl+Shift+F10**。实际发送该组合后，已发布晾衣绳窗口从隐藏的 5 物理像素高展开为 357 像素高，确认热键已生效。新安装默认仍为 Ctrl+Alt+L；每台机器可在设置中更改。

发布目录只保留当前运行目录、运行 ZIP、源码 ZIP。运行 ZIP 已核对主程序、伴随程序、WPF 运行依赖、使用说明、验证记录、截图及 Windows Desktop 许可证；源码 ZIP 含 122 个文件，包含伴随项目、测试与原生验证脚本，不包含数据库、日志和本机快捷键设置。

## 本次修改清单

2026-10-21 后续调整：顶部自动唤醒区域收窄为屏幕中间 50%（0110），鼠标悬停和拖入共用限制；隐藏时两侧各 25% 完全透明、鼠标穿透。已在已发布程序上实测四个四分区中心及 25%/75% 分界附近，共 8 点，展开状态与穿透检查均通过。快捷键、手动展开及展开后的操作范围不变。屏幕几何变化时重新计算隐藏热区。

| 文件 | 用途 |
| --- | --- |
| `src/LocalResourceLibrary.Core/ClotheslineProject.cs` | 固定系统项目身份 |
| `src/LocalResourceLibrary.Core/LibraryService.Clothesline.cs` | 统一挂载/取下、保护触发器、挂载项查询 |
| `src/LocalResourceLibrary.Core/LibraryService.cs` | 项目修改入口保护 |
| `src/LocalResourceLibrary.Clothesline/LocalResourceLibrary.Clothesline.csproj`、`app.manifest` | WPF x64 伴随与 DPI 声明 |
| `src/LocalResourceLibrary.Clothesline/Program.cs` | 同用户单实例 IPC、参数、进程生命周期与日志 |
| `src/LocalResourceLibrary.Clothesline/NativeMethods.cs` | 屏幕、DPI、热键、全屏状态和 Shell 图标 |
| `src/LocalResourceLibrary.Clothesline/DragPayload.cs` | 原生文件/URL/库内引用拖放数据 |
| `src/LocalResourceLibrary.Clothesline/ShelfWindow.cs` | 绳、夹子、卡片、选择、菜单、动画、设置、同步 |
| `src/LocalResourceLibrary.WinUI/MainWindow.Clothesline.cs` | 启动、挂载菜单行为与草稿安全同步 |
| `src/LocalResourceLibrary.WinUI/Services/ClotheslineController.cs` | 主窗口调用伴随程序 |
| `src/LocalResourceLibrary.WinUI/Services/TrayIcon.cs` | 托盘展开/收起入口 |
| `src/LocalResourceLibrary.WinUI/MainWindow.xaml`、`MainWindow.xaml.cs` | 工具栏与生命周期连接 |
| `src/LocalResourceLibrary.WinUI/MainWindow.Selection.cs`、`MainWindow.Resources.cs`、`MainWindow.Projects.cs` | 挂载、取下、固定入口保护，Shift/剪切挂载保留来源关系 |
| `src/LocalResourceLibrary.WinUI/ViewModels/MainViewModel.cs`、`Localization/Localizer.cs` | 固定导航、取下文案、中英文主界面文字 |
| `src/LocalResourceLibrary.WinUI/LocalResourceLibrary.WinUI.csproj`、`LocalResourceLibrary.WinUI.slnx` | 构建依赖和伴随输出复制 |
| `tests/LocalResourceLibrary.ClotheslineChecks/`、`tests/LocalResourceLibrary.ExplorerChecks/` | 数据和导航回归 |
| `scripts/test-clothesline-native.ps1` | 可复跑的真实 Explorer 拖放验证 |
| `scripts/publish-winui.ps1`、`scripts/package-winui-source.ps1` | 携带伴随、运行时与许可证的发布/源码包 |
| `.gitignore` | 排除本机晾衣绳设置 |
| `README.md`、`README.en.md`、`THIRD-PARTY-NOTICES.md`、`docs/architecture.md`、`docs/winui-trial.md`、`docs/release-checklist.md` | 使用、架构、依赖和发布说明更新 |
| `docs/clothesline.md`、`docs/clothesline-references.md`、本文件 | 交付说明、参考源码研究和实测边界 |

仓库中已有的局域网预览改动保留，没有撤销或覆盖它们。

## 已知边界与下一步

- 首版固定主显示器，超出可见数量时分页；尚无自由排序、跨显示器拖动绳子或显示器选择。
- 本地文件使用原生 CF_HDROP；接收应用自行决定是否接受该格式。没有宣称所有 Office、CAD、浏览器上传控件或提升权限应用均已测试。普通权限与提升权限窗口之间可能受 Windows 拖放隔离限制。
- URL 提供文本和原生 URL 格式，不生成 `.url` 临时文件；接收方若只接受真实磁盘文件，URL 卡片不能作为文件投放。
- 混合拖出时，文件格式只包含本地资源，文本格式包含所有路径和 URL；只接收文件的目标不会同时收到网址。新挂载网址显示链接卡，复用已有网站图标，不在后台抓取网页。
- 拖出前检查文件是否仍存在；断开的网络驱动器或 UNC 路径可能造成等待。本轮主要验证本地文件，未验证离线网络资源延迟。
- 尚未进行长时间内存压力测试、混合 DPI 多显示器切换测试或独占全屏游戏测试；未测条件不视为通过。
- 主界面有未保存编辑时，刷新延后至保存/放弃之后，以保护草稿。后台变更在下一次可安全刷新时显示。
- Windows Shell 扩展、URI Scheme、专用 MCP 工具尚未实现。统一 Core API 和命令行挂载入口已可复用。
- 建议下一阶段先扩大真实目标应用与 125%/150%/200% DPI 测试，再加显示器选择和可访问性；保持挂载/取下只操作引用的边界。


## 2026-10-22：分阶段展开与代码弹性动画

此次仅修改源码、说明和构建输出，没有发布或替换 `dist` 中正在运行的版本。保留本文件上方 2026-10-21 的历史验证记录，不把历史截图当作本次验收。

| 实际检查 | 本次结果 |
| --- | --- |
| Release x64 完整解决方案构建 | 通过，0 警告、0 错误 |
| ClotheslineChecks | 13/13 组，1553 断言；包含原有数据行为和新增可控时间/物理检查 |
| ClotheslineUiChecks | 23 项断言通过；检查真实 WPF 控件属性与实例复用，不显示窗口 |
| 完整原生脚本（含主程序） | 36 条成功记录；真实 Explorer 输入与隔离数据库 |
| 显示环境 | 主屏 2560×1440，144 DPI / 150% |
| 截图、视觉检查、动画流畅度评判 | 未执行，未宣称视觉验收 |
| 原文件哈希 | 未执行 |

覆盖普通鼠标立即半露、32 DIP 缩放换算、等待期间移入半露区域继续计时、离开取消、两侧不唤醒、全屏抑制、拖入绕过等待、快速放置、重复挂载去重、多选拖出、Esc 取消拖动后保留挂载、双击打开、仅解除挂载、缺失路径提示、快捷键、主程序挂载联动、跨进程命令与重启恢复。

窗口行为检查另覆盖半露和展开途中禁用普通输入、展开途中有效放置、拒绝普通文本、取下失败保留可用卡片、菜单期间延后刷新、选择/提示/名称刷新复用卡片、隐藏时更新不重播挂载、分页与批量挂载、离场动画结束才移除视图，以及稳定后解除逐帧订阅。

最终原生证据：`artifacts/clothesline-native-fe798ba52a994f39b60aaf9c2c43627f/result.json` 与同目录 `clothesline.log`。快速放置的脚本松手时间为抵达热区后 64 毫秒；数据库确认三个引用成功挂载。测试未读取用户原数据库，未访问剪贴板，未移动或删除用户原文件。

测试期间发现旧版晾衣绳会遮挡测试版顶部热区，因此脚本临时隐藏其他晾衣绳的原生窗口，并在 finally 中恢复，不退出进程。另修正了原脚本按窗口比例将文件投向 Explorer 详情窗格的问题：现在定位实际 `UIItemsView` 文件列表，并在松手前再次检查窗口归属和鼠标位置。相关失败尝试保留在 artifacts；本节结果对应修正后的最终完整运行。

本次没有重跑与动画无关的全部 Core/MCP/LAN 独立回归，也没有覆盖其他显示器或缩放组合。完整构建、相关逻辑与窗口检查、当前显示环境下的原生功能检查均已通过。

## 2026-10-22：适度增强挂取弹性

按用户试用反馈增大可见挂件的载荷、降低绳子阻尼，并在实际挂上/取下时施加有界局部冲击；挂上增加初始摆动，取下带动邻近卡片。批量动作共享冲击预算，元数据刷新不重复触发。展开等待、交互开放、拖放和数据处理规则保持不变。

本轮 ClotheslineChecks 通过 13/13 组、1555 断言（新增下沉峰值、卸载回弹及幅度上限检查），ClotheslineUiChecks 通过 23 项窗口行为断言。未重复执行上节原生集成脚本，未执行截图或视觉验收。用户已授权将新版发布到当前本机运行目录并重启试用。
