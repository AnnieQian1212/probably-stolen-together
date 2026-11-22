# Probably Stolen Together

《深空当铺：可能是偷的》（Probably Stolen）双人联机 mod，基于 MelonLoader。

本仓库只包含 mod 源代码，**不包含任何游戏文件**。编译和运行需要你自己在 Steam 上安装的正版游戏。

## 文档

- [docs/SPEC.md](docs/SPEC.md)：规格（以它为准）
- [docs/PROGRESS.md](docs/PROGRESS.md)：进度和已知问题
- [docs/GAME_SYSTEMS.md](docs/GAME_SYSTEMS.md)：游戏系统笔记

## 编译

1. 安装 .NET SDK（8 或更新）和 [MelonLoader](https://github.com/LavaGang/MelonLoader/releases) 0.7.3。
2. 复制 `Directory.Build.props.user.example` 为 `Directory.Build.props.user`，填写游戏目录 `GameDir`；如果要同时部署到第二台电脑，再填 `SecondGameDir`。
3. 运行 `dotnet build`。编译后会自动把 `ProbablyStolenTogether.dll` 复制到游戏的 `Mods\`，把 `LiteNetLib.dll` 复制到 `UserLibs\`。
4. 网络冒烟测试（不需要游戏）：`dotnet run --project tests/NetSmokeTest`。

## 游戏内按键

- 主菜单"联机"按钮：创建房间、IP 加入
- F7：打开联机面板（查看状态、本机 IP、断开）
- F8：导出当前状态到 `UserData\ProbablyStolenTogether\dumps\`
- 按键可以在 `UserData\MelonPreferences.cfg` 的 `[ProbablyStolenTogether]` 段里改
