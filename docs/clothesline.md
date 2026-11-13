# 桌面晾衣绳

Windows 个人本机原型，2026-10-21。用于跨应用暂存文件、文件夹、图片和 HTTP/HTTPS 网址引用。没有截图捕获、文件搬运或云端存储。

## 启动与使用

完整解压运行包，双击 `LocalResourceLibrary.WinUI.exe`。晾衣绳随资源库启动，默认收在**主显示器顶部**。鼠标停留在顶边正中间 50% 的区域（屏幕宽度的 25%–75%，即 0110），或拖着文件到该区域，即可展开；左右各 25% 不唤醒，也不拦截鼠标。展开后仍可操作整条晾衣绳。

- 将资源管理器中的一个或多个文件、文件夹拖入绳子下方，松开鼠标挂载。
- 在资源库中右键一个或多个资源，选择「挂到晾衣绳」。
- 单击选择卡片，Ctrl 可多选；双击调用系统默认应用打开。选中卡片后拖到资源管理器或支持文件拖放的其他应用，提供的是原文件路径。普通拖出保留挂载。
- 右键卡片可打开、定位本地资源、复制路径或链接、收藏到其他项目、取下。
- 左侧固定「晾衣绳」可查看和管理相同的资源。该分类内的取下按钮、右键取下与 Delete 都只解除挂载，保留资源库记录、其他项目归属和原文件。
- `Ctrl+Alt+L` 切换展开/收起；资源库工具栏「晾衣绳」和系统托盘也提供入口。右键固定「晾衣绳」项目可打开设置，调整全局快捷键。
- 点击资源库 × 只是隐藏到托盘，晾衣绳继续可用。托盘「退出资源库」退出两者；下次启动恢复已挂资源。

鼠标离开后延迟收起。拖入、拖出、菜单和设置操作期间保持展开。全屏应用期间避免由顶边自动唤出，手动快捷键仍可唤出。

## 数据与边界

仍使用 `%LOCALAPPDATA%\LocalResourceLibrary\library.db`，或主程序 `--data-dir` 指定的数据库。晾衣绳是 `Project` 中的系统项目，固定 ID 为 `26b4d4ba0f1245d7bf79321f7e014e11`。`ProjectItem` 保存挂载关系，没有对应的真实文件夹，也没有第二份资源数据库。

已有资源继续使用原 Item ID、说明、笔记、别名、网站图标和项目收藏。路径按现有规则去重，URL 按原库的精确文本规则去重。文件夹只挂载文件夹本身。初次导入无效路径会失败，已有失效路径保留卡片并提示，不删除记录。重复挂载不会产生重复关系。

固定项目不可重命名、删除、取消置顶或移入普通分组。若已有普通项目恰好名为「晾衣绳」，不会自动合并或更名：保留原内容，提示先为普通项目更名再重试。

数据库仍为结构版本 5；显式启用时添加保护该系统项目的 SQLite 触发器，旧 MCP 连接也不能意外改名或删除它。没有为 MCP 新增晾衣绳专用工具。普通资源删除仍会删除其所有项目关系，晾衣绳分类中的取下是专门的关系操作。

主界面与伴随程序周期性读取晾衣绳元数据并同步变化。主界面有未保存的编辑时，自动刷新等到保存或放弃后再执行，保留原有冲突检查和草稿。空闲轮询不扫描其他资源的磁盘路径。

## 技术结构与统一入口

```text
WinUI 资源库菜单 ─┐
                 ├─ LibraryService ─ SQLite Item / ProjectItem / Project
WPF 拖入 / CLI ──┘        ↑                       ↓
                     统一挂载 API          挂载项元数据同步

WinUI 生命周期 / 托盘 ── 同用户命名管道 ── WPF 透明窗口
```

`LocalResourceLibrary.Clothesline` 是独立 WPF 伴随进程。主应用保持 WinUI 3，原有 LAN、MCP、项目和资源逻辑保留。WPF 提供透明分层窗口、缩略图、轻微摆动及原生 OLE 拖放；全局热键、屏幕边界和全屏状态使用 Windows API。自包含发布包携带 Windows Desktop 运行时，无需管理员权限或额外安装。使用独立进程避免在 WinUI 线程中混合两套窗口框架。

Core 统一接口：`EnsureClotheslineProject`、`MountClotheslineReferences`、`MountClotheslineItems`、`UnmountClotheslineItems`、`GetClotheslineItems`。这些接口可供未来 MCP 或右键菜单调用。

在完整运行目录中可调用：

```powershell
& .\clothesline\LocalResourceLibrary.Clothesline.exe --data-dir "$env:LOCALAPPDATA\LocalResourceLibrary" --show
& .\clothesline\LocalResourceLibrary.Clothesline.exe --data-dir "$env:LOCALAPPDATA\LocalResourceLibrary" --mount "C:\Work\example.pdf" "C:\Work\folder" "https://example.com/"
```

控制参数还包括 `--hide`、`--toggle`、`--settings`、`--quit`。同一数据目录只运行一个伴随实例。主应用启动时传入 `--parent-pid`，父进程退出后伴随程序自动结束。控制管道限制为当前用户访问；没有新增网络监听或 Windows Shell 扩展。

## 构建与验证

```powershell
dotnet build .\LocalResourceLibrary.WinUI.slnx -c Release -p:Platform=x64
dotnet run --project tests/LocalResourceLibrary.ClotheslineChecks -c Release
powershell -ExecutionPolicy Bypass -File .\scripts\publish-winui.ps1 -Zip
powershell -ExecutionPolicy Bypass -File .\scripts\package-winui-source.ps1
```

发布结果保持三个顶层输出：当前运行目录、运行 ZIP、源码 ZIP。伴随程序位于运行目录的 `clothesline` 子目录。源代码构建也会把伴随输出复制到 WinUI 构建目录下，便于直接运行。

实际执行的检查、未验证范围和已知限制见 [验证记录](clothesline-verification.md)。上游阅读记录和许可证边界见 [参考研究](clothesline-references.md)。

## 后续范围

本版优先主显示器；下一阶段可增加显示器选择、混合 DPI 切换测试、更丰富的键盘操作和可访问性。Windows 11 现代右键菜单、URI Scheme 与 Agent 专用挂载工具尚未实现，统一 Core 和命令行入口已保留。

## 分阶段展开与弹性动画（2026-10-22）

普通鼠标进入顶部中间 50% 热区时，立即开始绳子半露动画，半露高度为 32 DIP。此时只显示绳子下弧，卡片与按钮隐藏且不可操作。从进入开始连续停留 750 毫秒后，完整控件用约 280 毫秒展开；展开到位后启用普通点击、菜单与键盘操作。鼠标下移至中间 50% 的半露区域仍累计停留；离开即取消并收回，再次进入重新计时。

拖着支持的文件、文件夹或 HTTP/HTTPS 网址进入热区直接展开，展开途中也可松手挂载。快捷键与托盘直接展开。展开后离开 750 毫秒收起；拖放、菜单和设置期间保持展开，全屏应用继续抑制自动唤醒。

动画由 WPF 代码实时计算，没有新增素材或第三方动画依赖。绳子采用两端固定、含重力与阻尼的 25 节点模型，挂件使用相同视觉重量（与文件大小无关）。挂上使绳子局部下沉并带动邻近卡片；取下成功后夹子松开、卡片提离淡出，绳子卸力回弹；取下失败保留原卡片。拖出时轻微提拉，结束或取消后回落，挂载继续保留。

卡片按资源 ID 复用，文字、选择、提示刷新不重播挂载动作；隐藏期间的更新直接恢复最新结果。动画采用固定物理步长并限制长帧补算，静止后解除逐帧订阅，窗口关闭时释放订阅。显示状态、运动计算和 WPF 视图分开实现，Core 接口与数据库结构保持不变。

新增窗口行为检查：`dotnet run --project tests/LocalResourceLibrary.ClotheslineUiChecks -c Release`。该检查不显示窗口、不截图；原生检查使用隔离数据目录和真实 Explorer 拖放，可临时隐藏共用顶部热区的其他晾衣绳窗口，并在结束时恢复，不退出它们、不读取其数据库。此次仅更新源码和构建输出，没有替换正在运行的 dist 版本。
