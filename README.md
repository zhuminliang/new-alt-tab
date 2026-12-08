<div align="center">

# New Alt+Tab

用 WinUI 3 重写的 Windows 窗口切换器 —— 应用级 / 窗口级两套面板，亚克力背景，托盘常驻。

![Windows](https://img.shields.io/badge/Windows-10%202004%2B%20%7C%2011-0078D4?logo=windows&logoColor=white)
![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![WinUI](https://img.shields.io/badge/WinUI-3%20%2F%20Windows%20App%20SDK%201.8-0067C0)
![Arch](https://img.shields.io/badge/arch-x64-lightgrey)

</div>

## 截图

### 应用模式

按「应用」聚合，右下角徽标是该应用当前打开的窗口数；按住 Alt 连按 Tab 在应用之间循环。

![应用模式](assets/screenshots/apps-mode.png)

### 窗口模式

``Alt + ` `` 只看当前应用的窗口。

![窗口模式](assets/screenshots/windows-mode.png)

## 特性

- **两套模式**：`Alt+Tab` 切应用，``Alt + ` `` 切当前应用内的窗口，互不干扰。
- **实时缩略图**：窗口模式用 `DwmRegisterThumbnail` 直接对源窗口取景，不是截图快照。
- **亚克力面板**：托盘里可选 100 / 80 / 60 / 40 / 20% 五档，100% 走不透明纯色（需要在系统设置中开启「透明效果」）。
- **键鼠都能用**：按住 Alt 用 Tab / Shift+Tab / J / K / 滚轮移动；鼠标悬停高亮、左键直接切换。
- **常驻托盘**：开机自启动、透明度二级菜单、退出；单实例互斥，重复启动不会开第二份。

## 按键

| 按键 | 作用 |
| --- | --- |
| `Alt + Tab` | 打开应用面板；按住 Alt 连按则依次向后循环 |
| `Alt + Shift + Tab` | 同上，反向 |
| ``Alt + ` `` | 打开窗口面板（当前应用的所有窗口） |
| ``Alt + Shift + ` `` | 同上反向 |
| `J` / `K` | 面板打开时移动到上一个 / 下一个 |
| 滚轮 | 面板打开时移动选中项 |
| 鼠标左键 | 点击卡片直接切换 |
