# WinUI 3 使用说明

日期：2026-10-21

主资源库使用 WinUI 3 桌面界面，桌面晾衣绳使用独立 WPF 伴随程序，使用同一个 Item 模型和 SQLite 核心登记本地文件、文件夹和网址。添加物理资源保存路径，并在 Windows 支持时保存文件的卷标识与 File ID，不复制、移动或保存文件内容；网址保存完整 URL 和可选网站图标，不保存网页正文。资源的永久 Item ID 与目标独立。[WinUI 3](https://learn.microsoft.com/en-us/windows/apps/winui/winui3/) 是 Windows App SDK 提供的原生桌面 UI 框架。

资源归属现通过拖拽、复制、剪切和粘贴管理，详情栏不再提供项目复选框。框选与撤销用法见[资源交互说明](resource-interactions.md)。

工具栏「局域网预览」可查看服务状态、复制带配对信息的接收地址、扫码连接以及启停服务。服务默认随应用启动；右键单个 HTML、图片、PDF、文本或网址，选择「发送到平板」，平板接收页面实时显示可在浏览器新标签页打开的链接。没有设备连接时可先排队，重连恢复当前会话。见[完整连接方法与限制](lan-preview.md)。

桌面顶部晾衣绳随程序启动，Ctrl+Alt+L 唤出。文件、文件夹、图片和网址共享资源库中的固定「晾衣绳」项目，取下仅解除挂载。详见[晾衣绳使用说明](clothesline.md)。

## 启动与数据

完整解压运行包后，运行 `LocalResourceLibrary.WinUI.exe`。默认数据目录为 `%LOCALAPPDATA%\LocalResourceLibrary`，保存 `library.db`、浏览布局设置 `explorer-settings.json`。同一数据目录不能被两个应用实例同时打开。

在 EXE 所在目录的 PowerShell 中，可指定其他资源库：

```powershell
& .\LocalResourceLibrary.WinUI.exe --data-dir "D:\MyResourceLibrary"
```

运行包采用自包含的完整目录形式，包含 .NET、ASP.NET Core 和 Windows App SDK 运行依赖，不需要单独安装服务器。请保留整个目录，不要只复制 EXE。发布方式见 [Microsoft 自包含部署说明](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)。

备份或恢复前请完全退出应用，再复制整个数据目录。资源本体需另行备份。删除程序文件夹不会自动删除资源库。

旧数据库会自动从结构版本 1–4 升级到版本 5，增加项目分组与颜色字段，保留原有项目和资源 ID、文件身份、元数据、置顶、排序和项目归属。旧项目默认位于未分组并使用默认图标颜色。请同时使用新版 WinUI 和 MCP；旧版本会拒绝打开新版数据库。路径仍有效的文件会在路径检查或打开时补存文件身份；已失效且没有文件身份的旧条目仍标记为「路径失效」。

## 资源操作

- 通过文件或文件夹选择器、拖放添加资源；同一路径复用现有记录。
- 搜索别名、真实文件名或网站域名、路径或 URL、说明、笔记及项目名称；按全部资源、最近打开、路径失效或项目筛选。
- 编辑别名、说明和笔记，保存或放弃修改。别名不会改变磁盘上的名称。
- 新建逻辑项目，通过资源拖拽、复制/剪切后粘贴管理多个项目归属；右键可移除当前项目归属。
- 左侧项目可直接拖动排序；拖到目标项目行上半部放在其前，下半部放在其后，拖到分组标题可移动至该组，包括空组或折叠组。未置顶项目可通过拖到其他组的项目行跨组移动。
- 置顶或取消置顶仍通过项目右键菜单操作；已置顶项目右侧显示小别针并集中在独立置顶区。移动所属分组保留置顶状态，组内项目与分组分别排序，重启后保留。
- 创建单层分组；点击组标题展开或折叠，状态在本机保存。右键分组可重命名、排序、创建项目或删除；删除后内部项目移至未分组，资源和关联保留。
- 右键项目选择颜色、所属分组或「项目属性」；预设颜色只影响线框文件夹图标，深浅色主题使用相应色值。「高级信息」显示只读 Project ID 并可复制，改名、颜色和分组操作保持 ID 不变。
- 右键项目使用「删除项目」，确认后仅删除项目及其关联，资源记录和原文件均保留。
- 资源支持 `Ctrl` 多选、`Shift` 连续选择、工具栏「全选」和 `Ctrl+A`；全选只针对当前分类和搜索结果。
- 通过资源右键、工具栏「删除资源」或资源区 `Delete` 删除选中记录；确认后清除库内记录和所有项目关联，原文件和文件夹保留。
- 在项目内右键「从项目移除」可批量解除当前项目归属，其他项目和库内记录保留；多选后可复制全部选中路径或网址。右键已选资源保留当前多选，右键未选资源会先选择该资源。
- 刷新资源状态；打开资源、打开所在位置、复制路径。
- 界面自动跟随 Windows 显示语言（中文系统显示中文，其他语言显示英文，变更后重启应用）；切换资源、分类或从托盘退出时处理未保存修改。

项目是逻辑集合，不是磁盘文件夹。添加文件夹不会自动导入其全部内容。多词搜索要求每个词都匹配某个可搜索字段；要搜索整个库，请先选「全部资源」。

文件在外部改名后，双击或点击「打开」会先检查原路径；原路径失效时，使用已保存的卷标识与 File ID 定位同一卷内的原文件，自动更新路径并打开。Item ID、别名、说明、笔记和项目归属保持不变。找不到文件时标记为「路径失效」，保留原有记录。「刷新资源和状态」只检查保存的路径，不触发此恢复。

恢复仅针对物理文件，在打开、显式的 MCP 查询和局域网发送时按需执行；不扫描目录，不使用 FileSystemWatcher、文件后台监控或 USN Journal，不自动跟踪文件夹条目改名或跨卷移动。无法获取文件身份时，桌面仍可按原路径正常打开，路径失效后则保留为「路径失效」。局域网预览额外检查文件身份与访问边界，路径变化后需重新发送。

右键项目可选择「重命名项目」，只修改库内项目名称，保留项目说明、资源归属和磁盘名称。

启动后默认常驻右下角托盘，无需设置或新增按钮。点击窗口 × 隐藏窗口，未保存的编辑和局域网接收服务继续保留；点击托盘图标、右键「打开资源库」或再次启动程序均可恢复。右键托盘图标「退出资源库」才完全退出并停止局域网服务，有未保存修改时提示保存、放弃或取消。托盘图标可能显示在上箭头展开区域，排列位置由 Windows 管理。

项目属性支持编辑名称、说明、颜色和分组。项目和分组名称分别按大小写不敏感规则保持唯一，名称用于展示和查找；MCP 操作使用稳定 ID。暂不支持嵌套分组。当前界面尚未提供真实文件重命名和手动路径修复，Core 中保留相关接口。

## 网址收藏

在「添加资源」菜单选择「添加网址」，输入或粘贴完整 HTTP/HTTPS URL，保存时加入当前项目，之后可复制到其他项目。网页标题会填入别名，Description 填入说明，Favicon 作为网站图标。自动获取异步进行，总超时 8 秒，包括页面、跳转和图标请求；获取失败或只获得部分信息时仍可保存。

用户可以修改自动填充的内容。手动改过的别名和说明，包括主动清空的字段，不会被随后完成的请求覆盖；修改已保存网址时保留原有内容。URL 改变后丢弃旧请求的结果。图标以 BLOB 保存在原有 SQLite 数据库，支持不超过 512 KiB 的 PNG、JPEG、GIF 或 ICO，无法获取或解码时显示默认网页图标。启动和浏览列表不发起后台网页请求，只有用户添加或修改网址时获取网页信息。

去重仅去掉首尾空白后比较完全相同的 URL 文本；域名大小写、端口、HTTP/HTTPS、路径、参数及 `#片段` 不同均视为不同网址。再次添加同一网址只补充项目归属，保留已有别名、说明、笔记和图标。

双击网址或点击「打开」使用 Windows 默认浏览器，记录打开次数和最近打开时间。右键显示「编辑网址」和「复制网址」；详情栏可查看和修改完整 URL，并共用别名、说明和笔记。删除网址只清除库内记录和项目关联，不改动浏览器。「刷新资源和状态」只检查物理路径，不检查网站是否在线。

## 查看、排序与布局

文件、文件夹和网址显示在同一个资源列表。资源区默认采用「详细信息」，显示名称、修改日期、类型和大小。工具栏「查看」还可切换超大图标、大图标、中等图标、小图标、列表、平铺和内容；物理资源图标取自 Windows 文件类型关联及文件夹图标，网址优先使用已保存的 Favicon。

「排序」支持名称、修改日期、类型、大小、上次打开，以及递增、递减和文件夹优先。详细信息表头也可点击排序，再次点击反转顺序。名称使用 Windows 自然排序，例如文件 2 排在文件 10 前面。

网址的修改日期采用资源记录更新时间，大小留空；搜索、排序、多选和八种视图与物理资源一致。

未选中资源时，右侧详情不占用空间。选中单个资源后自动展开；多选时收起单个资源编辑详情，状态栏显示已选数量；点击资源区空白、按 `Esc` 或切换分类后清除选择并收起。有未保存修改时会提示保存、放弃或取消。详情右上角可关闭面板，工具栏「详细信息」可为当前资源重新打开。切换视图、排序或调整宽度保留当前选择与未保存内容。

拖动两条分隔线调整三栏宽度；分隔线获得键盘焦点后也可用左右方向键调整。查看方式、排序和左右栏宽保存在 `explorer-settings.json` 中。下次启动恢复这些设置，但不恢复资源选择，详情保持收起。

快捷键：`Ctrl+F` 搜索，`Ctrl+S` 保存详情，`F5` 刷新资源和状态；资源区的 `Ctrl+A` 全选当前结果，`Delete` 删除选中记录，`Enter` 打开单个选中资源，`F2` 编辑单个资源别名。

## 主题

界面使用原生 ListView、GridView、输入框、按钮、菜单和 ContentDialog，保留 Windows 控件的焦点、按压及弹出动画。窗口配置 Mica 背景。

主题跟随 Windows 深浅色设置，尚无应用内主题切换或自定义颜色。Mica 效果受 Windows 版本、透明度、高对比度和节电状态影响；不适用时由系统提供纯色背景。见 [Microsoft Mica 材质说明](https://learn.microsoft.com/en-us/windows/apps/design/style/mica)。

## 开发与打包

源码位于 `src/LocalResourceLibrary.WinUI`，核心位于 `src/LocalResourceLibrary.Core`。在 Windows 安装 .NET 10 SDK 后，从源码根目录构建；Windows SDK 构建工具通过 NuGet 还原。

请将源码放在 `C:\Dev\LocalResourceLibrary-WinUI-trial-source` 等较短目录。历史本机检查中，过深目录使 XAML 中间路径达到 263 字符并构建失败；缩短目录后构建通过。现成运行包不需要编译。

```powershell
dotnet build .\LocalResourceLibrary.WinUI.slnx -c Release -p:Platform=x64
dotnet run --project tests/LocalResourceLibrary.Checks
dotnet run --project tests/LocalResourceLibrary.ExplorerChecks
dotnet run --project tests/LocalResourceLibrary.UrlChecks
dotnet run --project tests/LocalResourceLibrary.CoreConcurrencyChecks
dotnet run --project tests/LocalResourceLibrary.McpChecks
dotnet run --project tests/LocalResourceLibrary.ResourceInteractionChecks
dotnet run --project tests/LocalResourceLibrary.LanChecks
```

发布完整运行目录和 ZIP：

```powershell
& .\scripts\publish-winui.ps1 -Zip
```

输出为 `dist/LocalResourceLibrary-WinUI-win-x64` 及同名 ZIP，附带使用文档和实际依赖的许可通知。成功发布后默认清理本次替换的旧输出；添加 `-KeepPrevious` 可保留。

生成源码包：

```powershell
& .\scripts\package-winui-source.ps1
```

输出为 `dist/LocalResourceLibrary-WinUI-trial-source.zip`，包含 WinUI、Core、LAN、MCP、七组检查、开发脚本、Web 静态资源和文档；不包含另一套桌面前端、发布程序或资源库数据。文件名保留原源码包名称，不代表提供其他前端。

七组检查覆盖核心行为、资源浏览模型、网址获取及编辑草稿、共享数据库并发、stdio MCP、资源交互与局域网 HTTP 服务；不等于完整界面、真实平板连接、真实网站可用性或视觉验收。agent 完成任务后无需进行视觉校验、截图验收或外观巡检，只有用户明确要求时才执行；相关编译和功能检查仍需完成。

实际核验结果与未覆盖范围见 [核验记录](winui-verification.md)。项目原创源码采用 GPL-3.0-only，见 [LICENSE](../LICENSE)；依赖说明见 [WinUI 依赖许可](winui-third-party-notices.md)。
