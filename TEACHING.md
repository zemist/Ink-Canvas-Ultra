# Ink Canvas Ultra 教学定制版

基于 muqiu-pika/Ink-Canvas-Ultra v26.12.1。定制版在 custom 分支开发，master 用于保留上游版本。首个安装包版本为 26.12.1.1。

## 安装与使用

先保存当前板书并退出程序，运行安装包。覆盖安装沿用官方 AppId，使用与原先相同的 Windows 用户、安装模式和目录。安装前备份已有的 Settings.json 和插件开关配置到 %LOCALAPPDATA%\Ink Canvas Ultra\SetupBackup。不会备份全部教学文件，请自行留存重要板书。安装程序不会删除已有的其他插件。

在设置的高级选项勾选「扩展屏幕时，优先在副屏显示画板」。白板底部的「云相册」可插入本地或 Seafile 图片，详见 [使用说明](CloudAlbum/README.md)。工具栏和截屏跟随画板。请在上课前实机检查触摸映射与截图。

## 编译与发布

- 在 Windows 上使用 .NET SDK 8、Visual Studio MSBuild（.NET Framework 4.7.2 桌面开发工具）和 Inno Setup 6.7.3。编译器 Languages 目录需有 ChineseSimplified.isl。仓库内的 Directory.Build.targets 使用本地 COM 互操作程序集，干净检出时请传入 VS 的 MSBuild.exe 路径。
- 同步更新 Ink Canvas/Properties/AssemblyInfo.cs、Ink Canvas/app.manifest、Teaching.iss 和 AutomaticUpdateVersionControl.txt 中的四段版本。末段从 1 开始。
- 在仓库根目录运行 .\Build-Teaching.ps1 -MSBuild "MSBuild.exe" -Compiler "ISCC.exe"。两个程序不在 PATH 时用完整路径。测试通过后检查 dist 下的 EXE 及版本文件。
- 为 custom 分支的对应提交建立 custom-四段版本号 标签，正式发布到 zemist/Ink-Canvas-Ultra 并设为最新，附上 dist 中的 Ink.Canvas.Ultra.V四段版本号.Setup.exe 和 AutomaticUpdateVersionControl.txt 两个文件。仅推送源码不会让客户端收到更新。更新开关沿用用户原设置。
