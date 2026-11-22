# Probably Stolen Together

《深空当铺：可能是偷的》（Probably Stolen）双人联机 mod，使用游戏自带的官方 mod 系统（目标发布到 Steam 创意工坊）。

本仓库只包含 mod 源代码，**不包含任何游戏文件**。编译和运行需要你自己在 Steam 上安装的正版游戏。

## 文档

- [docs/SPEC.md](docs/SPEC.md)：规格（以它为准）
- [docs/PROGRESS.md](docs/PROGRESS.md)：进度和已知问题
- [docs/GAME_SYSTEMS.md](docs/GAME_SYSTEMS.md)：游戏系统笔记

## 编译

1. 安装 .NET SDK（8 或更新）。
2. 复制 `Directory.Build.props.user.example` 为 `Directory.Build.props.user`，填写游戏目录 `GameDir`；如果要同时部署到第二台电脑，再填 `SecondGameDir`。
3. 运行 `dotnet build`。编译后会自动把 mod 部署到游戏的 `Mods\ProbablyStolenTogether\`（`manifest.xml` + `ProbablyStolenTogether.dll`）。
4. 第一次需要在游戏的"模组"菜单里启用本 mod 并重启游戏。
5. 网络冒烟测试（不需要游戏）：`dotnet run --project tests/NetSmokeTest`。

## 游戏内

- 主菜单"联机"按钮：创建房间、IP 加入
- F7：打开联机面板（查看状态、本机 IP、断开）
- F8：导出当前状态到 `LocalLow\Questing Goose Studio\Probably Stolen\ModData\probably_stolen_together\dumps\`
- 日志：同一目录下的 `Player.log`，搜索 `[Coop]`
- 按键和端口可以在"模组"菜单里本 mod 的设置中改
