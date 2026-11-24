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
3. 运行 `dotnet build`（开发版，带测试功能）。编译后会自动把 mod 部署到游戏的 `Mods\ProbablyStolenTogether\`（`manifest.xml` + `ProbablyStolenTogether.dll`）。
   正式版（发布用，不含测试功能）：`dotnet build src/ProbablyStolenTogether -c Release -p:CoopDeploy=false`，加 `-p:CoopDeploy=false` 是为了不覆盖游戏目录里的开发版。
4. 第一次需要在游戏的"模组"菜单里启用本 mod 并重启游戏。
5. 网络冒烟测试（不需要游戏）：`dotnet run --project tests/NetSmokeTest`。

## 改界面文字

所有界面文字都在 `src/ProbablyStolenTogether/Localization/zh.csv`（中文）和 `en.csv`（英文）里，每行是 `键名,文字`：
- 只改逗号后面的文字，键名不要动；`{0}`、`{1}` 这类占位符要保留；`\n` 表示换行；`#` 开头的是注释。
- 改完运行 `dotnet build` 会复制到游戏里；也可以直接改游戏目录 `Mods\ProbablyStolenTogether\Localization\` 里的文件，重启游戏生效（不用编译）。注意下次编译会用仓库里的版本覆盖游戏目录里的。
- 某个键在中文文件里找不到时，会退回用英文文件里的文字。
- 改完可以运行 `powershell -ExecutionPolicy Bypass -File tools\check-localization.ps1` 检查键名有没有写错、占位符有没有漏。

## 游戏内

- 主菜单"联机"按钮：直接打开选存档界面创建房间（好友从 Steam 好友列表"加入游戏"）
- F6：隐藏/显示左上角的联机信息
- F8（仅开发版）：导出当前状态到 `LocalLow\Questing Goose Studio\Probably Stolen\ModData\probably_stolen_together\dumps\`
- 日志：同一目录下的 `Player.log`，搜索 `[Coop]`
- 按键可以在"模组"菜单里本 mod 的设置中改
