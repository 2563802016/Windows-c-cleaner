<img src="docs/icon.png" width="92" align="left" hspace="14" vspace="4">

# CleanC · 绿境 C 盘空间清理助手

**只读分析 C 盘空间，按风险分级透明展示，逐文件独占句柄核验后再清理。**

采用 [Rust 原生引擎](docs/rust-engine.md) 和原有 C# WPF 界面，单个 x64 EXE 内嵌引擎，无需安装服务、不驻留后台、不修改注册表。界面完全参考 **Apple macOS 系统设计语言（Finder / 系统设置分栏 + 统一工具栏 + 仿 macOS 存储空间概览条 + 分段控制器）**，采用**纯白 + 翡翠绿**极简配色，并搭配全新设计的纯白绿极简 `.exe` 与应用图标。

<br clear="left">

---

<p align="center">
  <img src="docs/preview.png" width="840" alt="CleanC 绿境界面预览">
</p>

## 核心特性

- **垃圾清理**按软件分组，分列匹配占用与可勾选大小。系统和软件核心文件从清理列表中隐藏。旧版 Edge、WebView2 和 EdgeCore 需要同时比对目录与安装登记。确认属于旧版后才列为待确认项。「可选」包含临时文件、日志、转储、缓存及待确认项。默认每组一行，点击展开查看摘要、路径和文件明细。在「全部」中搜索 Windows 可找到符合条件的 DirectX、缩略图和图标缓存，默认不勾选。系统组件等只读内容可在空间地图和 C 盘文件中查看。
- **已装软件、应用数据、大文件、个人目录、目录浏览**分别展示软件登记、数据目录、100 MB 及以上文件和各层目录。
- **手动确认**在「全部」中搜索旧版、安装包、更新下载包或缓存。扫描时被占用的候选文件可勾选重试，清理时仍在使用的旧版本会整组跳过。旧版本的硬链接可能共享空间，目录逻辑大小不代表实际释放量。
- **空间地图**支持单层和双层布局，显示逻辑大小、占父目录比例和子树文件数量。点击色块进入目录，使用上一级返回。
- **C 盘文件**列出全盘已索引文件，支持条件搜索、类型筛选、页码跳转及完整匹配结果导出。可逐个选择未受保护的文件，先核对清单再确认永久删除。切换查询会取消当前文件选择。
- **扫描范围**包含系统和隐藏项目。仅记录链接与离线占位文件本身，不遍历链接目标或下载内容。未读目录无法统计内部文件，详情可在地图和文件页查看。逻辑大小按路径累计，硬链接会重复计入，合计可能超过实际磁盘占用。
- **删除保护**默认勾选推荐项及用户 Temp 下通过检查的全部临时文件。Temp 可能包含近期文件和正在安装的软件资源，请先核对。点击「仅选推荐」可取消其他勾选。下载的安装包列为待确认项，删除前需额外确认。请保存工作、退出相关软件并核对文件清单。关键系统文件和当前软件运行组件保持锁定。旧版运行库、更新下载包和安装包缓存需手动确认，删除安装包缓存可能影响软件修复和卸载。清理前复核独占句柄、路径、时间、大小、硬链接、属性和系统保护状态。清理会永久删除所选文件，应用可能需要重新下载或生成缓存。

---

## 搜索

八个页面共用 Rust 查询规则。空间地图搜索当前目录及子目录。清理页还可以组合软件名、别名和分类。

| 输入 | 用途 |
|---|---|
| `pict\report` | 目录路径匹配 pict，名称匹配 report |
| `baogao`、`bg` | 中文拼音或首字母 |
| `*.log size:>10mb` | 扩展名与大小组合 |
| `type:image dm:今天` | 今天修改的图片 |
| `folder: cache` | 仅查找目录 |
| `file: literal:xw` | 仅匹配文件名中的连续字符，关闭拼音及模糊匹配 |

默认会在 `%LOCALAPPDATA%\CleanC` 保存目录索引，支持 USN 增量刷新。CleanC.exe 启动时要求管理员权限，未授权时不会进入主界面。可查看[索引、隐私和停用方法](docs/rust-engine.md)及[性能测量](docs/search-performance.md)。

## 从源码构建与测试

运行需要 64 位 Windows 10 / 11 和 .NET Framework 4.8。编译还需要 PowerShell 5.1、Rust 2024 edition 的稳定版工具链以及对应的 x64 Windows 链接器。

```powershell
# 1. 编译生成单文件 CleanC.exe（位于仓库根目录）
powershell -NoProfile -ExecutionPolicy Bypass -File src\build.ps1

# 2. 测试 Rust 清理规则、文件保护和 CSV 转义
cargo test --release --locked

# 3. 对比搜索结果，验证 WPF 流程
powershell -NoProfile -ExecutionPolicy Bypass -File tests\run-search.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tests\run-search.ps1 -Delta
powershell -NoProfile -ExecutionPolicy Bypass -File tests\run-discovery.ps1

# 4. 运行 Rust 安全测试和五轮重复清理验证
powershell -NoProfile -ExecutionPolicy Bypass -File tests\run-tests.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tests\run-repeat-cleanup.ps1 -Rounds 5
```

### 重新生成图标

应用与 `.exe` 图标完全由纯 WPF 矢量几何脚本在超采样分辨率下渲染，不依赖任何外部字体或图片素材：

```powershell
powershell -STA -NoProfile -ExecutionPolicy Bypass -File icon\make-icon.ps1 -Preview
```

脚本会生成包含 9 个标准尺寸（16～256 px）的 `src\CleanC.ico` 以及 `docs\icon.png`。

---

## 项目结构

```text
├── Cargo.toml             Rust 动态库和依赖版本
├── rust\                  扫描、索引、软件识别、清理和导出
├── src\
│   ├── Program.cs         应用入口
│   ├── MainWindow.xaml    极简纯白 + 翡翠绿主题 WPF 界面布局
│   ├── MainWindow.cs      交互逻辑、Treemap 绘制与自定义弹窗
│   ├── RustBridge.cs      引擎校验加载和索引查询接口
│   ├── RustScanner.cs     绑定扫描结果和清理操作
│   ├── Models.cs          数据模型与响应式绑定属性
│   ├── Icons.cs           极简线性矢量图标集与克制绿灰配色表
│   ├── App.manifest       Per-Monitor V2 高分屏清单
│   ├── CleanC.ico         多尺寸极简白绿几何应用与 EXE 图标
│   └── build.ps1          编译 Rust 并嵌入 WPF 程序
├── icon\
│   └── make-icon.ps1      纯 WPF 矢量超采样图标生成器
├── tests\
│   ├── SearchTests.cs     索引与界面数据核验
│   └── run-tests.ps1      测试运行脚本
├── docs\
│   ├── icon.png           应用图标预览
│   └── preview.png        重构后界面实机渲染预览
├── 使用说明.txt            面向最终用户的使用指南
└── LICENSE                MIT 开源协议
```

## 许可

[MIT](LICENSE) · [第三方依赖许可](THIRD-PARTY-NOTICES.txt)
