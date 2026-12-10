[English](README.md) | 简体中文

# New Alt+Tab

一个用 WinUI 3 重写的 Windows 窗口切换器：`Alt+Tab` 按应用切换，``Alt + ` `` 在当前应用的窗口间切换。面板带实时缩略图与亚克力背景，托盘常驻。

## 核心特性

- **两套模式**：`Alt+Tab` 在应用间循环，``Alt + ` `` 只看当前应用的窗口；同一应用的多个窗口用角标显示数量。
- **最近使用优先**：窗口按最近激活顺序排列，只在当前虚拟桌面内查找。
- **实时缩略图**：窗口模式用 DWM 缩略图直接取景，不是静态截图。
- **亚克力面板**：托盘里可调 100 / 80 / 60 / 40 / 20% 五档不透明度并自动保存；100% 为不透明纯色，低于 100% 需要系统开启「透明效果」。
- **键鼠皆可**：按住 Alt 用下表中的按键或移动鼠标来改变选中项。松开 Alt 或点击卡片即可切换，`Esc` 取消。
- **托盘常驻**：可设置登录自启动、透明度或退出。单实例互斥，重复启动不会开第二份。

## 截图

![应用模式](assets/screenshots/apps-mode.png)

![窗口模式](assets/screenshots/windows-mode.jpg)

## 按键

| 按键 | 作用 |
| --- | --- |
| `Alt + Tab` | 打开应用面板；按住 Alt 连按循环切换 |
| `Alt + Shift + Tab` | 反向循环 |
| ``Alt + ` `` | 打开窗口面板（当前应用的所有窗口） |
| ``Alt + Shift + ` `` | 反向循环 |
| `A` / `D` | 向左 / 向右移动 |
| `W` / `S` | 选中上方 / 下方相邻行的缩略图 |
| 滚轮 | 移动选中项 |
| 鼠标左键 | 点击卡片直接切换 |
| `Esc` | 取消切换，回到原窗口 |

## 编译运行

需要 .NET 10 SDK 与 Windows 10 SDK（10.0.19041.0），目标平台 x64。

```bash
dotnet run --project src/NewAltTab/NewAltTab.csproj
dotnet publish src/NewAltTab/NewAltTab.csproj -c Release -r win-x64
dotnet run --project tests/NewAltTab.Tests/NewAltTab.Tests.csproj
```

## 声明

本项目大部分代码由 Codex 生成，后续做了人工调试与界面调整。AI 产出难免有疏漏，欢迎反馈问题或提 PR。
