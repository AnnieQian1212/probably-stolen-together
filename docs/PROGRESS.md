# 进度（PROGRESS）

规格以 [SPEC.md](SPEC.md) 为准，游戏系统细节见 [GAME_SYSTEMS.md](GAME_SYSTEMS.md)。

## 阶段

| 阶段 | 内容 | 状态 |
|---|---|---|
| 0 | 准备：环境、反编译、GAME_SYSTEMS.md、SPEC.md、项目骨架 | ✅ 完成（Q1、Q2 已确认） |
| 1 | 网络层接口 + IP 直连；连接校验；光标同步、名字和颜色 | 🧪 代码完成（已改为官方 mod），等两台电脑实测 |
| 2 | Steam 大厅、好友邀请（降级方案）、从好友列表"加入游戏" | 🧪 代码完成，等和阶段 1 一起实测（[TESTING.md](TESTING.md)） |
| 3 | 主机权威框架；营业阶段同步；顾客、对话、选项、推进对话 | ⏳ |
| 4 | 拖放、手上物品显示、旋转、冲突处理；金钱 | ⏳ |
| 5 | 议价（交易平板 + 议价按钮） | ⏳ |
| 6 | 窗口规则和标记；鉴定结果私有 | ⏳ |
| 7 | 两人准备才换日；外出投票、地点、外面购买；房租和结算 | ⏳ |
| 8 | 完整快照、中途加入、断线重连、客机存档保护、主机自动存档 | ⏳ |
| 9 | 发布到 Steam 创意工坊（需要游戏开发者验证） | ⏳ |

## 2026-11-22 路线调整：改用官方 mod 系统

用户决定发布到创意工坊（玩家不熟悉手动装 mod）。改动见 SPEC 修改记录第 29-36 条：
- 入口从 MelonLoader 改为游戏的 `IMod`（`CoopMod`），常驻的 `CoopRunner` 负责每帧更新、IMGUI 和延时任务。
- mod 文件夹 `Mods\ProbablyStolenTogether\`：`manifest.xml` + `ProbablyStolenTogether.dll`（开发时带 pdb）。manifest 声明 `network`、`steam`。
- IP 直连从 LiteNetLib 改为主线程非阻塞 TCP（`TcpTransport`），协议序列化改为自己的 `NetWriter/NetReader`。
- 日志写进 `Player.log`；设置用游戏的 `ModConfig`（"模组"菜单里本 mod 的设置）；导出写到 `ModData\probably_stolen_together\dumps\`。
- 自查编译出来的 dll：没有线程、文件、反射、`Marshal`、指针、外部链接、协程等会被游戏安全扫描标记的调用。

## 阶段 1 完成情况

- [x] 网络层接口 `ITransport` + `TcpTransport`（TCP 7777，主线程非阻塞，带 4 字节魔数过滤陌生连接）
- [x] 协议 `Net/Protocol.cs`：所有消息集中定义，带协议版本号（当前 1）
- [x] 握手校验：协议版本、mod 版本、游戏版本（`Application.version` + `PlayerStore.VERSION`）、正在运行的官方 mod 列表。差异显示缺少的、多出的、版本不同的，工坊 mod 有"工坊页面"按钮（Steam 叠加层）
- [x] 主菜单"联机"按钮（复制"模组"按钮；失败时在左下角显示备用按钮）+ 联机面板：创建房间（选存档 → 选 IP）、IP 加入
- [x] 光标同步：游戏区归一化坐标，每秒 20 次，100ms 插值，带颜色（P1 橙、P2 蓝）和名字；不在同一画面时右上角显示"P2 在 xxx"
- [x] 左上角联机状态条（角色、对方名字、延迟）；F7 打开联机面板；F8 导出状态
- [x] 联机期间保持后台运行、关闭失焦降帧
- [x] 客机存档保护的基础部分（提前做了：联机时客机不执行 `SaveGame`/`InitialSave`）
- [x] 网络冒烟测试 `tests/NetSmokeTest`（本机回环：序列化、握手、光标顺序、300KB 大消息、陌生连接、断开、连接失败），全部通过
- [ ] 两台电脑实测（见阶段 1 测试清单）

## 阶段 2 完成情况

用户 2026-11-22 决定：第二台测试机改为本机上的虚拟机，阶段 1、2 一起测，先做阶段 2。

- [x] `SteamP2PTransport`：ISteamNetworking 的 P2P（`SendP2PPacket/ReadP2PPacket`），允许中转；Hello/HelloAck 建连、Bye 断开、15 秒超时；主机只接受自己大厅里的成员；可靠包上限约 1MB（大数据要在上层分片，阶段 8 处理）
- [x] `SteamLobby`：仅好友可见、2 人的大厅；大厅数据标记 `pst=1`；rich presence `connect = +connect_lobby <id>`；7 位左右的房间码（大厅 ID 低 32 位，去掉 I/O 的 34 进制，解码对不上时退回完整 ID）
- [x] 从好友列表"加入游戏"：游戏开着时处理 `GameLobbyJoinRequested_t`、`GameRichPresenceJoinRequested_t`；游戏没开时解析启动参数 `+connect_lobby <id>`
- [x] 邀请：按 Q1 方案打开 Steam 好友列表 + 房间码 + 复制按钮；自查确认没有调用任何被 `ModSteamGuard` 拦截的接口
- [x] Steam 回调里不直接关闭会话，统一推迟到下一帧
- [x] 面板：首页加"房间码加入"；建房时 Steam 在前、IP 在后；主机状态页显示房间码
- [x] 新增文字 24 条（zh/en 各 116 条）；`tools/check-localization.ps1` 检查键名和占位符
- [ ] 实测（见 [TESTING.md](TESTING.md)）
- [ ] 异地联机（中转）：虚拟机和主机在同一台电脑上测不到，以后再测

## 待确认（规格没覆盖、先按"主机说了算、先到先得"处理的）

阶段结束时一起问。
1. ~~关店是否要两人都同意~~ ✅ 已确认：两人都同意才关（SPEC 第 5 节，修改记录第 38 条）。
2. ~~外出时谁选背包~~ ✅ 已确认：出门要双方同意，背包谁先选定算谁的（SPEC 第 13 节，修改记录第 39 条）。
3. 新增了 F7 打开联机面板（游戏内也能看状态、断开）。规格里没有，F7 目前没被游戏占用，可以在本 mod 的设置里改。（未回复，暂按现状保留）

## 阶段 9 要做的（发布）

- 向游戏开发者（Questing Goose Studio）申请验证：创意工坊上声明了 `network` 的 mod，未经开发者验证玩家无法启用（`ModTrustList.VerifiedOnlyCapabilities`）。从代码看验证是按版本（文件哈希）进行的，每次更新可能都要重新验证。申请渠道代码里看不出来，需要你去问开发者。
- 上传工具：游戏本身没有上传功能。可用 Valve 官方的 SteamCMD（`workshop_build_item`）上传，或者写一个小工具用 Steamworks 上传。
- 发布包用正式版编译：`dotnet build src/ProbablyStolenTogether -c Release -p:CoopDeploy=false`，取 `bin/Release/netstandard2.1/` 里的 `ProbablyStolenTogether.dll`、`manifest.xml` 和 `Localization\` 文件夹。正式版不含测试功能（F8 导出和画面提示）。
- 发布包里不放 pdb。

## 已知问题和风险

- **开发者验证**：见阶段 9。这是发布到创意工坊的硬性前提，不在我们控制之内。
- **客机的顾客对象**：游戏的顾客对象带大量回调，不能序列化。客机要用主机发来的数据造一个"壳"顾客来驱动对话和交易平板。阶段 3、5 的主要工作量和风险都在这里。
- **完整快照（阶段 8）**：本 mod 不声明 `files` 能力，不能直接读写存档文件（`SaveFiles` 整个类受限），快照要在内存里序列化游戏状态。
- **官方 mod 的兼容性**：你装的 Smart Inventory Arrange 会 patch 28 个方法（库存整理），可能和我们的拖放同步冲突。两边 mod 列表相同时才能连，但这个 mod 的行为能不能被主机统一控制，要到阶段 4 测试。
- **界面风格**（2026-11-22 按反馈改）：联机面板改用游戏自带的 `CustomUIManager` 窗口（和"模组设置"同一个模板 `optionUIPrefab`）；对方光标的名字牌、状态条、"P2 在 xxx"提示改用 UGUI + 游戏字体（`FontLoader`）和游戏配色（`NewGameStyle`）。只有主菜单按钮复制失败时的备用按钮还是 IMGUI。
- **阶段 1 客机不同步游戏状态**：客机连上后留在自己的游戏里，可以自己读一个存档进店面看光标，两边店里的东西不一样是正常的（阶段 3 开始同步）。
- **金钱没有统一入口**：大约 40 处直接写 `playerCash`，所以金钱用"主机每帧检查、变了就广播"的方式同步。
- **每次重新编译 dll 哈希会变**：本地 mod 可能要重新批准一次。游戏的"模组"菜单里可以给本地 mod 开"开发者模式"（`ModTrustState.DeveloperMode`），开了以后不用每次重新批准。
