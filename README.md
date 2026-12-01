# Luma Quick Launch

Luma 是 Windows 桌面顶边的快捷启动面板。把常用的软件、文件和文件夹放在浮岛上，把需要一起打开的项目存成一个动作。桌面图标按本地规则一键整理。

[下载 Windows x64 版](https://github.com/sfex1320/luma-quick-launch/releases/tag/v0.10.1) · [使用说明](docs/portable-readme.txt) · [版本记录与实测](CHANGELOG.md)

## 安装与第一次使用

1. 在下载页选择 `setup-x64.exe` 安装，或将 `win-x64.zip` 完整解压，双击 `Luma.exe`。便携包内的 `Start-Luma.cmd` 可以直接打开设置。
2. 在「快捷启动」中拖入文件、文件夹或软件。把鼠标移到屏幕顶边中央即可唤出浮岛，点入口打开，点文件夹右侧箭头可以逐级浏览。
3. 需要一次打开多个目标时，在「动作」中新建简单动作，拖入目标、排好顺序后保存。带分支的动作可使用进阶画布。
4. 在「桌面整理」预览图标位置，点「按当前规则整理」后生效。需要恢复时点「撤销上次整理」。
5. 在「偏好设置 → 打开与唤出」选择点击或悬停唤出，并设置文件夹的标签页与窗口复用方式。托盘菜单可再次打开设置。

支持 Windows 10 22H2 及以上的 x64 系统，本版实机验证使用 Windows 11。安装包和便携包内置 .NET 运行时，并使用 Microsoft Edge WebView2。Luma 主程序和安装器未签名。每件下载都附有 SHA-256 校验文件。

## 从源码运行

开发环境需要 Windows、Node.js 22.12 或更高版本，以及 `native/global.json` 指定的 .NET 10 SDK。以下命令在项目根目录的 PowerShell 中运行。

```powershell
npm ci
npm test
npm run build
Push-Location native
dotnet test Luma.sln -c Release
Pop-Location
```

运行 `npm run dev` 可预览前端。构建完整的 Windows 程序后，可直接打开本地设置窗口。

```powershell
pwsh -File ./scripts/build-native.ps1
& "./APP/Luma/Luma.exe" --settings
```

## 打包

下面的第一步生成便携包，检查包内文件，并将桌面交互测试留给单独的验收环境。第二步从同一份便携内容构建安装器。两种下载件及对应的 SHA-256 文件都输出到 `APP/`。

```powershell
pwsh -File ./scripts/package-release.ps1 -Version 0.10.1 -DeferDesktopChecks
Expand-Archive -LiteralPath ./APP/luma-quick-launch-0.10.1-win-x64.zip -DestinationPath ./releases/installer-input
pwsh -File ./scripts/build-installer.ps1 -Version 0.10.1 -SourceDirectory ./releases/installer-input/luma-quick-launch-0.10.1-win-x64 -BootstrapCompiler
```

## 项目结构

| 目录 | 内容 |
| --- | --- |
| `src/`、`public/` | React 与 TypeScript 界面、浮岛、设置、动作编辑器和图标 |
| `native/Luma.Host/` | Windows 原生宿主、托盘、热键、Shell 与 WebView2 桥接 |
| `tests/`、`native/tests/` | 浏览器交互、原生单元与桌面集成测试 |
| `assets/`、`installer/`、`scripts/` | 品牌原图、安装器与构建脚本 |
| `docs/` | [原生接口协议](docs/内核接口协议.md)、[数据结构](docs/contracts/)与使用说明 |

用户设置保存在 `%LOCALAPPDATA%\Luma`。升级前可在设置里导出备份。
