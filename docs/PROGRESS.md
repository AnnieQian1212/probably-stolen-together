# 进度（PROGRESS）

规格以 [SPEC.md](SPEC.md) 为准，游戏系统细节见 [GAME_SYSTEMS.md](GAME_SYSTEMS.md)。

## 阶段

| 阶段 | 内容 | 状态 |
|---|---|---|
| 0 | 准备：环境、反编译、GAME_SYSTEMS.md、SPEC.md、项目骨架 | ✅ 完成，等你确认 SPEC 的待确认项 Q1（Q2 已确认） |
| 1 | 网络层接口 + LiteNetLib；连接校验；光标同步、名字和颜色 | ⏳ 未开始 |
| 2 | Steam 大厅、好友邀请、从好友列表"加入游戏" | ⏳ |
| 3 | 主机权威框架；营业阶段同步；顾客、对话、选项、推进对话 | ⏳ |
| 4 | 拖放、手上物品显示、旋转、冲突处理；金钱 | ⏳ |
| 5 | 议价（交易平板 + 议价按钮） | ⏳ |
| 6 | 窗口规则和标记；鉴定结果私有 | ⏳ |
| 7 | 两人准备才换日；外出投票、地点、外面购买；房租和结算 | ⏳ |
| 8 | 完整快照、中途加入、断线重连、客机存档保护、主机自动存档 | ⏳ |

## 阶段 0 完成情况

- [x] 游戏目录：`D:\Steam\steamapps\common\Probably Stolen`（来自 `D:\Steam\steamapps\libraryfolders.vdf`）
- [x] Unity 2021.3.45f2，Mono 后端，游戏程序集引用 netstandard 2.1，所以 mod 用 `netstandard2.1`
- [x] Steamworks.NET 2025.163（SDK 1.63）是游戏自带的，直接引用；没有 Facepunch.Steamworks
- [x] .NET SDK 10.0.404 装在用户目录；ilspycmd 11.2
- [x] 反编译到 `D:\github-repo\ps-decompiled\`（仓库外）
- [x] 官方 mod 系统调研，写进 GAME_SYSTEMS.md 第 17 节
- [x] GAME_SYSTEMS.md、SPEC.md（含修改记录）
- [x] 项目骨架能编译，编译后自动部署到游戏目录（和可选的第二台电脑）
- [ ] **MelonLoader 还没装**（官方 v0.7.3），需要你装好后跑一次游戏，发 `MelonLoader\Latest.log` 给我，确认：
  - 日志里有 `[Coop] Probably Stolen Together v0.1.0 已加载`
  - 诊断段里 `HarmonyLib 绑定到` 是哪个文件
  - 3 个官方创意工坊 mod 仍然显示"运行中=True"
  - `ModSteamGuard 已守护的方法数`

## 待确认（规格没覆盖、先按"主机说了算、先到先得"处理的）

阶段结束时一起问。
1. 关店（结束营业）是否也要两人都同意？目前是任何一方都可以点，先到先得。
2. 外出时的背包由发起提议的人选，另一方投票时能看到。是否需要两个人各自选？游戏状态里只有一个背包。

## 已知问题和风险

- **0Harmony 版本**：游戏引用 Harmony 2.4.2，MelonLoader 带 HarmonyX 2.10.2，程序集名相同。游戏用到的 API 在 HarmonyX 里签名都在，但运行时绑定哪一份要实测。如果官方 mod 在装 MelonLoader 后不正常，需要另想办法。
- **客机的顾客对象**：游戏的顾客对象带大量回调，不能序列化。客机要用主机发来的数据造一个"壳"顾客来驱动对话和交易平板。阶段 3、5 的主要工作量和风险都在这里。
- **官方 mod 的兼容性**：你装的 Smart Inventory Arrange 会 patch 28 个方法（库存整理），可能和我们的拖放同步冲突。两边 mod 列表相同时才能连，但这个 mod 的行为能不能被主机统一控制，要到阶段 4 测试。
- **金钱没有统一入口**：大约 40 处直接写 `playerCash`，所以金钱用"主机每帧检查、变了就广播"的方式同步。
- **第二台电脑（Mac）**：通过兼容层或虚拟机跑 Windows 版。在 Wine/CrossOver 下装 MelonLoader 要把 `version.dll` 设成"原生优先"（`WINEDLLOVERRIDES="version=n,b"`），阶段 1 测试时给具体步骤。
