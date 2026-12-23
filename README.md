# 案卷 · ProjectNodeManager

一个本地优先的项目节点文件管理工具，基于 WinUI 3 与 .NET 8 构建。
它把「项目 → 节点 → 附件」直接映射为磁盘上的文件夹结构，不使用数据库，所有资料都在你自己的磁盘上，方便备份、迁移和长期归档。

![软件界面](assets/软件UI.png)

## 功能特性

- **工作区目录树**：在工作区根目录下创建多层文件夹与项目，支持拖拽移动、重命名、删除（移到回收站）。
- **项目归档**：每个项目以独立文件夹保存，内置 `.archive.json` 记录项目信息与节点清单。
- **节点流转**：按序号展示项目节点，记录日期、状态与备注；状态会按关键词自动着色。
- **附件管理**：上传、拖入文件或整个文件夹到节点目录；支持附件文件夹树、双击打开、批量勾选、拖拽移动、重命名，删除同样进入回收站。
- **搜索与筛选**：节点/附件关键词筛选、项目快速搜索，`Esc` 可逐级清除。
- **全部附件视图**：按节点分组平铺浏览当前项目的所有附件。
- **本地设置**：可随时切换工作区根目录，窗口支持 Mica / Acrylic 背景与高 DPI。

## 技术栈

- C# / .NET 8（`net8.0-windows10.0.19041.0`）
- WinUI 3（Microsoft.WindowsAppSDK 2.7.2）
- 无第三方 UI 框架，MVVM 结构手写实现

## 环境要求

- Windows 10 1809 及以上（推荐 Windows 11）
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Visual Studio 2022（安装「WinUI 应用程序开发」/ .NET 桌面开发工作负载）
- 首次还原 NuGet 包需要网络连接

## 快速开始

1. 克隆仓库并用 Visual Studio 打开 `ProjectNodeManager.WinUI.sln`。
2. 选择 `Debug | x86`（或 `Release | x86`）配置，按 F5 运行。
3. 首次启动会在「文档」下创建默认工作区 `工作文档`，可在右上角「工作区设置」中修改。
4. 如需发布自包含版本，可使用 `Properties/PublishProfiles/FolderProfile.pubxml` 发布到 `bin\...\publish\`。

也可以使用命令行构建（需要已安装 Windows App SDK 所需工具链）：

```powershell
dotnet build ProjectNodeManager.WinUI.sln -c Release
```

## 使用说明

- **新建项目**：在目录树空白处点击「新建」或右键文件夹选择「新建项目」。项目会生成形如 `01_项目名` 的文件夹及 `.archive.json`。
- **新建节点**：选中项目后点击「新建节点」，程序会在项目文件夹下创建 `01_节点名` 子文件夹，之后上传或拖入的文件都会复制到这里。
- **数据位置**：
  - 工作区数据：你指定的工作区根目录（默认 `%USERPROFILE%\Documents\工作文档`）
  - 应用设置：`%LOCALAPPDATA%\案卷\settings.json`
  - 诊断日志：`%LOCALAPPDATA%\案卷\logs\app-yyyyMMdd.log`
- **删除行为**：项目、节点、附件与文件夹删除都会移入系统回收站，可在回收站中恢复。

## 项目结构

```
App.xaml / App.xaml.cs      应用入口、单实例控制与全局异常处理
MainWindow.xaml / .xaml.cs  主窗口界面与交互逻辑
MainViewModel.cs            视图模型：工作区、节点、搜索与附件状态
Models.cs                   数据模型：项目、节点、附件、设置等
Storage.cs                  磁盘存储、归档读写、目录扫描与回收站
Visuals.cs                  主题画刷与界面映射
```
