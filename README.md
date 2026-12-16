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

- **7 大空间分析视图**：
  - **垃圾清理**按软件分组展示临时文件、应用缓存与诊断日志。支持按软件名、别名和类型组合搜索。目录和文件特征用于识别 `.log`、`.xlog` 和轮转日志。数据库日志和诊断日志分别处理。
    - 组内可分别切换“全选需确认”“全选可选清理”和“全选”。范围限于当前筛选命中的可选位置，包含未展开的子项。
    - 在“全部”中展开“临时文件”并点击“全选”即可选中当前用户 Temp 和子目录中可核验的全部文件。近期文件和安装程序默认不勾选。清理前请保存工作，退出软件和安装程序。
  - **已装软件**：聚合卸载登记、商店应用与常见程序目录，提供系统设置快捷入口。
  - **应用数据**：透视 `AppData`（Local / Roaming / LocalLow / ProgramData）占用，提示聊天记录、配置与存档风险。
  - **大文件**：快速定位 C 盘 `>= 100 MB` 的单文件。
  - **个人目录**：汇总桌面、下载、文档、图片、视频等用户目录容量分布。
  - **目录浏览**：支持双击下钻与逐级返回的可读目录浏览器。
  - **空间地图**：绿系自适应矩形树图（Treemap），按占用面积直观展示目录比例并支持点击下钻。
- **分级处理建议与勿动保护**：
  - **推荐清理（翠绿）**：如 7 天前的浏览器缓存、创建及修改均满 7 天并符合规则的用户临时文件，默认勾选，清理后可能需要重建缓存。
  - **可选清理（琥珀）**：日志、包管理器下载缓存、崩溃转储等，默认不勾选，由用户自主判断。
  - **勿动保护（灰绿锁定）**：列出实际存在的系统安装维护目录、当前用户应用数据及共享数据目录并说明原因，彻底禁止勾选与删除。
- **严格的文件删除安全边界**：
  - **无需 UAC 强制提权**：双击即可直接只读扫描，不触碰 `Windows`、`WinSxS`、`WindowsApps` 等受保护系统区域。
  - **逐文件独占句柄核验**：清理前仅允许当前扫描中通过分级校验的文件，手动清理需另行确认，拒绝系统属性、只读、离线、重解析点（软链/目录联接）、多硬链接（`Links != 1`）、被占用文件及受保护扩展名，并以 `GetFinalPathNameByHandle` 核对最终真实路径、大小与时间戳后执行删除。
  - **净释放统计与 CSV 导出**：清理前后对比 C 盘真实可用空间变化；支持一键导出 UTF-8 BOM 编码 CSV 报表（Excel 打开无乱码）。

---

## 搜索

七个页面共用 Rust 查询规则。空间地图搜索当前目录及子目录。清理页还可以组合软件名、别名和分类。

| 输入 | 用途 |
|---|---|
| `pict\report` | 目录路径匹配 pict，名称匹配 report |
| `baogao`、`bg` | 中文拼音或首字母 |
| `*.log size:>10mb` | 扩展名与大小组合 |
| `type:image dm:今天` | 今天修改的图片 |
| `folder: cache` | 仅查找目录 |
| `file: literal:xw` | 仅匹配文件名中的连续字符，关闭拼音及模糊匹配 |

默认会在 `%LOCALAPPDATA%\CleanC` 保存目录索引，普通权限下可通过 USN 增量刷新。程序不主动提权。可查看[索引、隐私和停用方法](docs/rust-engine.md)及[性能测量](docs/search-performance.md)。

## 从源码构建与测试

运行需要 64 位 Windows 10 / 11 和 .NET Framework 4.8。编译还需要 PowerShell 5.1、Rust 2024 edition 的稳定版工具链以及对应的 x64 Windows 链接器。

```powershell
# 1. 编译生成单文件 CleanC.exe（位于仓库根目录）
powershell -NoProfile -ExecutionPolicy Bypass -File src\build.ps1

# 2. 测试 Rust 清理规则、文件保护和 CSV 转义
cargo test --release --locked

# 3. 对比搜索结果，验证 WPF 流程
powershell -NoProfile -ExecutionPolicy Bypass -File tests\run-search.ps1 -IncludeSystem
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
