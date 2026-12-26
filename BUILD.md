# Codex 额度助手源码

Windows x64，C# 和 WinForms。安装 .NET 8 SDK，解压后在含 CodexQuota.csproj 的目录打开命令提示符。首次还原依赖需能访问 NuGet。普通构建无需 Python。

## 普通版与离线测试

~~~bat
dotnet publish -c Release -o app
app\CodexQuota.exe --check check.txt
type check.txt
dotnet build -c Debug
bin\Debug\net8.0-windows\win-x64\CodexQuota.exe --simulate simulation.txt
type simulation.txt
~~~

普通版运行需要 .NET 8 桌面运行时和本机 Codex CLI。正式运行与原助手共用当前用户状态和单实例锁，先退出旧助手再启动新程序。日常使用见 README.md。

## 独立检查图标和演示界面

~~~bat
app\CodexQuota.exe --check-icons
echo %ERRORLEVEL%
app\CodexQuota.exe --preview preview.png
~~~

图标测试短暂打开演示窗口并注册托盘图标，验证 EXE 中的图案、窗口大小图标和托盘配置。退出码 0 表示通过。截图模式使用虚拟账号。这两个命令均不连接真实账号。图标源文件为 CodexQuota.ico，编译时同时写入 Windows 可执行文件与程序集资源。

构建输出位于 app 目录，仓库根目录的 CodexQuota.exe 是已编译的发布版本。更新发布文件时请同步更新 SHA256SUMS.txt。请勿提交任何本机配置或登录缓存。

## 代码导览

- Program.cs、Desk.cs 负责入口、单实例、界面和托盘。
- Core.cs、Engine.cs 负责账号匹配、状态存储、Codex 通信、额度调度和去重。
- Desktop.cs、ClientControl.cs、Terminals.cs 负责登录缓存交换、客户端控制、托盘修复和终端管理。
- Checks.cs、Simulation.cs 提供离线检查与模拟测试。
