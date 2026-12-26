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

## 重建个人便携版

在已授权账号的原电脑上运行。需要 Python 3.9 或以上，以及本机官方客户端安装的命令行工具。打包脚本从本机助手配置提取名称、指纹、掩码、套餐与开关，自动寻找 CLI 目录。也可以在 pack_seed.py 后传入含 codex.exe 的可信目录。若历史版 CLI 不再可用，新打包的 CLI 版本会有差异。

~~~bat
python pack_seed.py
dotnet publish -c Release -r win-x64 --self-contained true -p:PersonalPackage=true -p:IncludeNativeLibrariesForSelfExtract=true -p:RuntimeFrameworkVersion=8.0.34 -o staged\portable
python make_personal_zip.py
~~~

产物为 CodexQuota-Personal-win-x64.zip，脚本会测试解压后的程序。个人包含身份配置，仅供自己使用。新电脑首次需重新授权。源码包不含个人预置数据、运行库和 CLI 二进制文件。

## 代码导览

- Program.cs、Desk.cs 负责入口、单实例、界面和托盘。
- Core.cs、Engine.cs 负责账号匹配、状态存储、Codex 通信、额度调度和去重。
- Desktop.cs、ClientControl.cs、Terminals.cs 负责登录缓存交换、客户端控制、托盘修复和终端管理。
- Checks.cs、Simulation.cs 提供离线检查与模拟测试。
