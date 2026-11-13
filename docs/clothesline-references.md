# 桌面晾衣绳参考研究

研究日期：2026-10-21。通过 GitHub 连接器阅读下列仓库的 README、许可证和关键源码，并查看仓库提供的界面示例。这里只记录参考依据与本项目的取舍，不代表已经运行过上游应用。

本项目独立实现桌面中转功能，不直接复制上游源代码、名称、图标或宣传图。下列图片仅作为外部参考链接，不随程序分发。

## 参考版本

| 项目 | 阅读时默认分支提交 | 主要用途 |
| --- | --- | --- |
| [Tendedero](https://github.com/alejandrobujan/tendedero) | `32a3e47187fdea7b2fd43b3ab5a913f0ed33724a` | 绳、夹子、透明卡片、摆动、自动隐藏 |
| [Clothesline](https://github.com/quaner1234-cmd/clothesline) | `6e58ae82ad323ea37fc15d006740c64a311aa4a5` | WPF 透明窗口、顶部热区、原生拖出、热键、托盘 |
| [DropShelf](https://github.com/ZheLZZ/DropShelf) | `946bf2113d46ac5dd4428c740716b2a35cd1597d` | 路径引用、多文件拖放、自动隐藏状态、Shell 图标、DPI |
| [StashIt](https://github.com/kobaltgit/StashIt) | `25125f74e9543a174ab1df922308710c6f21d93b` | OLE 文件与 URL 数据格式、拖入时不抢焦点、事件驱动唤出 |

## Tendedero：视觉语言与交互

- [README](https://github.com/alejandrobujan/tendedero/blob/32a3e47187fdea7b2fd43b3ab5a913f0ed33724a/README.md)、[浅色界面示例](https://github.com/alejandrobujan/tendedero/blob/32a3e47187fdea7b2fd43b3ab5a913f0ed33724a/docs/images/hero-light.png)、[动态演示](https://github.com/alejandrobujan/tendedero/blob/32a3e47187fdea7b2fd43b3ab5a913f0ed33724a/docs/images/demo-light.gif)。查看的静态示例是细灰绳、银色夹子、浅色半透明边框与略有倾角的独立照片，周围没有整体矩形面板。
- [LinePanel.swift](https://github.com/alejandrobujan/tendedero/blob/32a3e47187fdea7b2fd43b3ab5a913f0ed33724a/Sources/Tendedero/LinePanel.swift)：无标题、透明、不激活的浮动面板；依据鼠标所在显示器定位；未命中卡片处可穿透。
- [LineView.swift](https://github.com/alejandrobujan/tendedero/blob/32a3e47187fdea7b2fd43b3ab5a913f0ed33724a/Sources/Tendedero/LineView.swift)：中号卡片宽约 150 点，照片最高 104 点，间距 174 点；绳顶部 10 点，弧垂 `min(30, width × 0.018)`。灰色主线约 1.2 点，另有细白高光和轻阴影，两端渐隐。卡片挂点沿同一弧线分布。展开使用短弹簧动画，收起约 0.22 秒。
- [PeggedView.swift](https://github.com/alejandrobujan/tendedero/blob/32a3e47187fdea7b2fd43b3ab5a913f0ed33724a/Sources/Tendedero/PeggedView.swift)：卡片绕夹子顶部旋转；金属夹约 9 × 26 点，卡片圆角 16 点、内边距 4 点。悬停放大约 1.035 倍，拖拽时原卡片降低不透明度。到达动画逐渐衰减，轻摇约 1.6–3.4 度。
- [GrabArea.swift](https://github.com/alejandrobujan/tendedero/blob/32a3e47187fdea7b2fd43b3ab5a913f0ed33724a/Sources/Tendedero/GrabArea.swift)：SwiftUI 卡片桥接到 AppKit 原生文件拖放；超过移动阈值才开始拖动；上下文菜单与拖拽期间保持展开；取消拖动有回归反馈。

本项目借鉴挂点、层次和动作幅度。截图监听、Markup、复制图像、向文件夹拖出后自动取下等语义不适用于资源库，本次不采用。普通拖出保持挂载。

## Clothesline：Windows 浮层的具体限制

- [README](https://github.com/quaner1234-cmd/clothesline/blob/6e58ae82ad323ea37fc15d006740c64a311aa4a5/README.md)、[界面示例](https://github.com/quaner1234-cmd/clothesline/blob/6e58ae82ad323ea37fc15d006740c64a311aa4a5/docs/demo.png)。示例展示了真正透明背景上的绳和卡片，但卡片样式与 Tendedero 不完全相同。
- [LineWindow.xaml](https://github.com/quaner1234-cmd/clothesline/blob/6e58ae82ad323ea37fc15d006740c64a311aa4a5/LineWindow.xaml)：WPF 的 `AllowsTransparency=True`、`WindowStyle=None`、透明背景、不显示任务栏按钮、不主动激活、置顶。需要接收鼠标的区域使用极低 alpha 背景。
- [LineWindow.xaml.cs](https://github.com/quaner1234-cmd/clothesline/blob/6e58ae82ad323ea37fc15d006740c64a311aa4a5/LineWindow.xaml.cs)：独立顶部 3 像素热区；主窗移动到屏幕外隐藏；动画改变 `Window.Top`。文件拖出是 `DataObject(DataFormats.FileDrop, paths)` 加 `DragDrop.DoDragDrop`，因此由 Windows OLE 向目标应用交付真实路径。热键使用 `RegisterHotKey`。
- [Fullscreen.cs](https://github.com/quaner1234-cmd/clothesline/blob/6e58ae82ad323ea37fc15d006740c64a311aa4a5/Fullscreen.cs)：用 `SHQueryUserNotificationState` 抑制全屏、演示与安静状态下的自动提示。

工程取舍：WPF 分层窗口的 alpha 为零像素会被系统视为可穿透，普通透明背景不能保证收到 `MouseEnter` 或 OLE 拖入。热区与投放区必须实际可命中。上游还记录了透明窗口在 `SourceInitialized` 里改扩展样式、对窗口或根层使用不合适变换时出现白底的问题。原型采用明确透明背景、独立热区与窗口位置动画，避免照抄平台相关样式调整。顶部热区同时处理 OLE `DragEnter`，因为外部拖拽期间不能只依赖普通鼠标事件。

## DropShelf：引用与多文件交互

- [README](https://github.com/ZheLZZ/DropShelf/blob/946bf2113d46ac5dd4428c740716b2a35cd1597d/README.md)、[浅色界面示例](https://github.com/ZheLZZ/DropShelf/blob/946bf2113d46ac5dd4428c740716b2a35cd1597d/images/screenshots/shelf-light.png)。示例是传统分区暂存架；本项目只借鉴其资源语义，不采用该容器布局。
- [MainWindow.axaml.cs](https://github.com/ZheLZZ/DropShelf/blob/946bf2113d46ac5dd4428c740716b2a35cd1597d/DropShelf/Views/MainWindow.axaml.cs)：批量读取文件路径，拖出构造原生文件数据项；区分单击选择、双击打开、阈值拖动；支持选中多项拖出。缺失路径不会直接发起无效文件拖动。
- [PathNormalizer.cs](https://github.com/ZheLZZ/DropShelf/blob/946bf2113d46ac5dd4428c740716b2a35cd1597d/DropShelf/Services/PathNormalizer.cs)：获取完整路径、规范末尾分隔符、用 Windows 大小写不敏感比较去重；根目录单独处理。
- [ShelfInteractionController.cs](https://github.com/ZheLZZ/DropShelf/blob/946bf2113d46ac5dd4428c740716b2a35cd1597d/DropShelf/Services/ShelfInteractionController.cs)：分别跟踪外部拖动、鼠标是否在窗内和固定展开；延迟 600 毫秒收起，并在到期时再次检查条件。收起计时可以取消。
- [ShelfDockService.cs](https://github.com/ZheLZZ/DropShelf/blob/946bf2113d46ac5dd4428c740716b2a35cd1597d/DropShelf/Services/ShelfDockService.cs)：明确区分逻辑尺寸和物理像素，支持虚拟桌面坐标，避免动画触发的位置变化被误判为用户拖窗。
- [Win32DragWatcherService.cs](https://github.com/ZheLZZ/DropShelf/blob/946bf2113d46ac5dd4428c740716b2a35cd1597d/DropShelf/Services/Win32DragWatcherService.cs)：低层鼠标移动仅是候选，用短时透明 `IDropTarget` 窗确认真正 OLE 拖动；结束时释放定时器、钩子、拖放注册和窗口。本次只需固定顶边投放区，不必引入全屏拖动探测窗。
- [Win32ShellIconService.cs](https://github.com/ZheLZZ/DropShelf/blob/946bf2113d46ac5dd4428c740716b2a35cd1597d/DropShelf/Services/Win32ShellIconService.cs)：通过 Shell 图像与图标接口取得文件、文件夹图标，并释放原生句柄。

本项目复用自己的资源和项目关联数据库，取下只解除晾衣绳关联。上游临时记录退出清空、拖出后计时清理、按 Shift 允许 Move 等行为不采用；本项目持久恢复并仅提供 Copy 拖出。

## StashIt：跨应用数据与焦点

- [README](https://github.com/kobaltgit/StashIt/blob/25125f74e9543a174ab1df922308710c6f21d93b/README.md)、[界面示意](https://github.com/kobaltgit/StashIt/blob/25125f74e9543a174ab1df922308710c6f21d93b/banner.png)、[动态演示](https://github.com/kobaltgit/StashIt/blob/25125f74e9543a174ab1df922308710c6f21d93b/demo.gif)。界面示意是列表式浮动口袋，作为操作流程参考。
- [drop_target.rs](https://github.com/kobaltgit/StashIt/blob/25125f74e9543a174ab1df922308710c6f21d93b/src-tauri/src/drop_target.rs)：真正的 Windows `IDropTarget`，先读取 `CF_HDROP` 多文件，再读取 `CF_UNICODETEXT` 中的文字与 URL；拖放坐标从物理像素换成逻辑坐标；释放 `STGMEDIUM`；销毁前撤销注册。
- [text_drag.rs](https://github.com/kobaltgit/StashIt/blob/25125f74e9543a174ab1df922308710c6f21d93b/src-tauri/src/text_drag.rs)：URL/文字拖出同时提供 Unicode 文字与临时 `.url`/`.txt` 文件，让不同目标选择可接受格式。其原生 `DoDragDrop` 在 UI 线程执行。
- [hook.rs](https://github.com/kobaltgit/StashIt/blob/25125f74e9543a174ab1df922308710c6f21d93b/src-tauri/src/hook.rs)：拖拽唤出时明确不获取焦点，避免打断 Explorer 的 OLE 鼠标捕获；普通悬停带短暂停留阈值；退出时卸载输入钩子。
- [lib.rs](https://github.com/kobaltgit/StashIt/blob/25125f74e9543a174ab1df922308710c6f21d93b/src-tauri/src/lib.rs)：文件路径拖出、配置、关闭时撤销目标注册等协调逻辑。

本项目不为此引入 Tauri/Rust 或全局鼠标钩子。URL 仅接收明确的 HTTP/HTTPS 地址；文件资源交付原路径。空闲时只保留必要的轻量状态检测，摆动动画在显示和操作时触发。上游 README 的内存与启动耗时属于其自身宣传值，不能作为本项目性能测试结果。

## 本项目技术选择

1. 保持现有 WinUI 资源库，增加独立 WPF 桌面伴随程序。WPF 已有真实透明分层窗口和成熟 OLE 拖放支持，不需要把主界面迁移技术栈。
2. 数据仍由现有 Core 服务管理；晾衣绳是唯一固定系统分组，挂载与取消挂载沿用资源引用和多项目关联语义。
3. 桌面伴随程序只负责窗口、命中区域、动画、拖放和菜单，通过统一挂载服务调用相同数据逻辑，并刷新数据版本以同步外部更改。
4. 默认主显示器顶边、自动隐藏、Ctrl+Alt+L，跟随资源库启动。托盘和热键为顶边被其他置顶窗口遮挡时提供入口。
5. 展开时不抢正在拖拽的其他应用焦点。拖入、拖出、菜单和按压期间暂停收起；退出释放窗口、热键、托盘和定时器。

## 许可证与署名边界

| 项目 | 阅读的许可证 | 本次处理 |
| --- | --- | --- |
| Tendedero | [MIT + 名称/图标限制](https://github.com/alejandrobujan/tendedero/blob/32a3e47187fdea7b2fd43b3ab5a913f0ed33724a/LICENSE)，Copyright 2026 Alejandro Buján | 只借鉴交互与视觉语言，不使用名称、图标、docs 图片或代码生成的品牌素材 |
| Clothesline | [MIT](https://github.com/quaner1234-cmd/clothesline/blob/6e58ae82ad323ea37fc15d006740c64a311aa4a5/LICENSE)，Copyright 2026 quaner1234-cmd | 独立实现，保留参考链接 |
| DropShelf | [MIT](https://github.com/ZheLZZ/DropShelf/blob/946bf2113d46ac5dd4428c740716b2a35cd1597d/LICENSE)，Copyright 2026 HiBARA Software, LLC / DropShelf Contributors | 独立实现；已阅读 [UPSTREAM](https://github.com/ZheLZZ/DropShelf/blob/946bf2113d46ac5dd4428c740716b2a35cd1597d/UPSTREAM.md) 与 [THIRD_PARTY_NOTICES](https://github.com/ZheLZZ/DropShelf/blob/946bf2113d46ac5dd4428c740716b2a35cd1597d/THIRD_PARTY_NOTICES.md)，知悉其源于 Hyoi |
| StashIt | [MIT](https://github.com/kobaltgit/StashIt/blob/25125f74e9543a174ab1df922308710c6f21d93b/LICENSE)，Copyright 2026 kobaltgit | 独立实现，不采用品牌素材 |

若后续改为复制或改写实质性源码片段，应在发布包加入对应版权及 MIT 许可文本，并重新核对衍生来源；仅有项目链接不能代替所需许可声明。
