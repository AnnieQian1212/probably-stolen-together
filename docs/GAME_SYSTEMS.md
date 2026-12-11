# 游戏系统笔记（GAME_SYSTEMS）

基于游戏 **0.46D**（`Application.version`）/ `PlayerStore.VERSION_NUMBER = "VERSION 100-Rev13"` 的反编译结果。
文件名均指反编译目录 `..\ps-decompiled\Assembly-CSharp\` 下的文件，`文件:行号` 只对这个版本有效，游戏更新后要重新核对。
几乎所有游戏类都在全局命名空间。

> 下文"拦截点"里：**客机 Prefix** = 客机上阻止原方法、改为发请求给主机；**主机 Postfix** = 主机执行后广播结果。

---

## 0. 总体结论（影响架构的几条）

1. **店铺里没有实时时钟。** 一天按事件推进：`StoreStation.dayCounter`（整数天数）+ `PlayerStore.storeState`（`MORNING → OPEN → CLOSED`）。不存在"时间流逝"，也就无所谓"打开窗口暂停时间"。
2. **游戏没有暂停功能。** 全部代码里没有任何 `Time.timeScale` 赋值；Esc 菜单 `EscapeUIManager.OpenEscapeMenu`（:30-50）只是显示面板。唯一的"暂停"标志 `Interactable.isPaused` 只在选项框打开时屏蔽点击（EmporiumEntry.cs:1790/1812）。
3. **但有两类实时/后台模拟：**
   - 每秒：`EmporiumEntry.Update` 每秒调用所有物品的 `onOneSecondItemFunc`（EmporiumEntry.cs:546-559），涉及冰箱、加热板、化学反应、自动屠宰机等。
   - 每晚：`PlayerStore.EndNight`（PlayerStore.cs:1691-1770）里所有物品的 `onCycleEndEarly/onCycleEnd/onCycleEndLate`，涉及水培、水产、畜牧、酒架、熔炉、打印机、自动售货机、漏斗搬运等约 37 个文件。
4. **随机数没有统一种子。** `RNG` 封装（RNG.cs）基本走 `UnityEngine.Random` 全局状态，有 115 个文件调用。另外还有零散的 `System.Random`。两台机器各算各的一定会分叉，所以**所有带随机数的逻辑只能在主机跑**。
5. **物品有全局唯一 ID**：`GameItem.uniqueId`，由 `PlayerStore.GetUniqueID()` 分配，会存档。可以直接用作跨机器主键。**顾客没有实例 ID**，而且顾客对象里有大量委托和 lambda 组成的对话链，不能序列化。
6. **店内只有一个固定画面。** 桌子、底下的柜子、展示柜、库存都是同一个画布上的固定窗口（PixelWindow），不存在"切换到柜子画面"。真正的画面切换只有三种：出门（afterhour）、射击模式、看顾客的放大模式。
7. **游戏有官方 mod 系统，可以和 MelonLoader 共存**，但它的 `ModSteamGuard` 会拦截 Steam 邀请接口（见第 17 节）。

---

## 1. 时间、日夜、营业循环、进入下一天

| 项 | 位置 |
|---|---|
| 天数 | `StoreStation.dayCounter`（StoreStation.cs:23），`StoreStation.StartDay()`（:61-78）里 `++` |
| 阶段 | `PlayerStore.StoreState { CLOSED, OPEN, MORNING }`（PlayerStore.cs:9-14），字段 `storeState`（:549） |
| 星期 | `dayCounter % 7`（PlayerStore.cs:1512） |
| 遗留代码 | `TurnManager`（每回合 20 分钟）、`RaidManager`、`GameMaster` 是飞船/突袭原型，店铺流程不调用 |

**一天的流程：**
1. **开店**：`StoreShutterButton.OnClick`（:59）→ `OpenShutter`（:91）
   - `PlayerStore.OnShutterOpened`（PlayerStore.cs:1289）：`CheckCrime`（:4022），然后 `StoreClientManager.GenerateClient()` **一次性生成当天全部顾客**放进 `clientStack`，再 `HandleFutureClientQueue()`（:1414）
   - `PlayerStore.OpenShutter`（:1182）：`storeState = OPEN`
   - `OnShutterDoorOpenMorning`（StoreShutterButton.cs:108，早间赠品、分红等）
   - `PlayerStore.OnLateShutterOpen`（:1188，mob/sec/hitman/炸弹等"等候客"）
   - `ModHook.OnShutterOpenedEarly/Late` 事件
2. **营业**：叫顾客、对话、议价（第 3-5 节）
3. **关店**：`StoreShutterButton.EndAndClose`（:214）→ `PlayerStore.EndDay`（:1682）：`storeState = CLOSED`，`DismissClientStack`
4. **可选：出门**（第 9 节）
5. **睡觉**：`StoreBedroll.OnClick`（:21），或在外面时 `MapUIManager.Sleep`（:123）→ `EndOfDayUIManager.OpenUI`（勾选夜间服务的平板）→ `OnEndDayButtonClick`（:241）。在黑屏回调里依次执行：
   `PlayerStore.EndNight` → `StoreEventManager.OnDayEnd` → `BeginDay`（含 `StoreStation.StartDay`）→ `SaveGame`（EndOfDayUIManager.cs:277）
6. **早上**：`StartOfDayUIManager.OpenUI`（:47）→ `InitPanel`（:120-124）会**执行并清空** `PlayerStore.nightlyAction` 和 `nightLogs`。这是游戏逻辑，不只是显示。

**拦截点**
- 客机 Prefix：`StoreShutterButton.OnClick`、`StoreBedroll.OnClick`、`EndOfDayUIManager.OnEndDayButtonClick` → 改为请求
- 客机 Prefix 返回 false：`PlayerStore.OnShutterOpened`、`EndNight`、`StoreStation.StartDay`、`StoreEventManager.OnDayStart/OnDayEnd`、`AfterhourEvents.OnNewDay`、`StartOfDayUIManager.InitPanel` 里执行 `nightlyAction` 的部分
- 主机：订阅 `ModHook.OnShutterOpened*/OnShutterClosed*/OnGoingSleep*/OnWakingUp*` 作为流程节点广播

## 2. 房租和每日结算

- **房租不在结算画面扣。** 收租日 `GetRentDayCounter()==0` 时，`StoreClientManager.CheckRentDay`（:508-553）往当天顾客队列里加入房东（不可打发）。玩家在**对话选项**里选付不付：`PlayerStore.OnRentPaid`（:1479，`playerCash -= rentValue+temporaryRent`，并 `RentIncrease`）/ `OnRentNotPaid`（:1490）。对话在 StoreClientList.cs:2616-2686。有房贷时走 `PayWeeklyMortgage`（:4013）。
- **每日结算 = `EndOfDayUIManager`**：一块勾选夜间服务的平板。勾选的服务费在 `EndNight` 里扣（PlayerStore.cs:1709-1722）。早上的 `StartOfDayUIManager` 显示夜间日志（`NightLog`）。

## 3. 顾客：生成、排队、进店离店

- **生成**：`StoreClientManager.GenerateClient()`（:149-193）依次执行二十多个 `HandleXxxClient`（剧情、检查、通缉、普通顾客……），中间穿插 5 个 `ModHook.OnGenerateCustomer*` 事件，最后用 `ClientGenCheck`（:376）按 `identifier` 去重。
  - 普通顾客人数：`GetNormalCustomerCount`，按店铺吸引力算，限制在 0-6（:1426）；用 `PickClient`（:201）→ `RandomClientPool.Pick` 加权抽取
  - 生成时就会掷骰：台词和折扣（如 `StoreClientList.CreateScavGeneral` :1552），是否拒收违禁品（`StoreClient.CompleteClientCreation` :596-603），外观在第一次 `GetSprite`（:865-873）时才随机
  - 要卖的货往往在**对话结束回调**里才生成（如 `AddScavGeneralStock` StoreClientList.cs:1566-1590 → `PlayerStore.AddDirectSellingItemToTable` :2545）
- **数据**：`StoreClient` 字段有 `identifier`（类型 ID）、`displayName`、`spriteName`、`clientIntent`（BUY/SELL/SELLNBUY/BARTER/DIALOGUE…，StoreClient.cs:15）、预算、买卖标签、`isWanted`、`isAug`，另有一串 `Dialogue` 和大量委托（:132-178），**不能序列化**
- **排队**：同一时间店里只有一个顾客 `PlayerStore.currentClientInstance`（:162）。`clientStack` 是当天的待访名单；`WalkerManager` 生成背景路人，纯表现
- **叫下一位**：`StoreBell.RingBell`（StoreBell.cs:125；点击或热键 `call_next_customer` 默认 B）→ `PlayerStore.TryCallNextClient`（:1368）→ `GetNextClient`（:1331，取 `clientStack[0]`）→ `StoreUIManager.QueueClientArriveAnimation`（:574）
- **自动叫号**：`StoreClientMono.OnLeft`（:275-309）在 `callNextWhenPossible` 时 0.5 秒后自动叫下一位
- **进店**：走路动画 `StoreClientMono.StartApprochingStore`（:196）→ `OnArrived`（:312，推测由 DOTweenPath 事件触发）→ `StoreUIManager.OnNextClientArrived`（:641）→ 0.25 秒后 `StartMainDialogue`
- **离店**：`PlayerStore.DismissCurrentClient`（:1627）：执行 `OnDismiss`，`currentClientInstance = null`，删除柜台上非玩家所有的物品（`RemoveNotOwnedItemFromTable` :1661），播放离店动画，打断对话。店里有顾客时按铃走 `TryPlayerDismissCurrentClient`（:1609）

**拦截点**：客机 Prefix `StoreClientManager.GenerateClient`、`HandleFutureClientQueue`（返回 false）、`StoreBell.RingBell`（转请求）。主机 Postfix `GetNextClient`、`DismissCurrentClient` 广播。客机侧要用主机发来的名字、外观、意图、预算构造一个"壳" `StoreClient` 来驱动界面，不执行任何委托。

## 4. 对话、对话选项、空格

- **数据**：`Dialogue`（Dialogue.cs）是链表：`title`（"PLAYER"、"SEC" 或其他，其他即顾客）、`plainText`、`nextDialogue`、`choices: List<(GameItem, Dialogue, Action)>`、`startAction`、`endAction`、`endActionDelay`（默认 1.1 秒）、`priority`。文本来自本地化表（`LocHelper.GetLocalizedDialogue` :167）
- **显示**：`DialogUIManager.StartDialogue`（:244）先比较优先级（:250-261），再执行 `startAction`，然后调 `DisplayClientText`、`DisplayerPlayerText` 或 `DisplaySecText`（:533/:645/:561）。这些方法用 Febucci 插件 `TypewriterByCharacter` **逐字打印**
- **一句打完**：`OnCurrentTextDisplayed`（:320）在延迟后执行 `endAction`（:327-343）。**大量游戏逻辑在这里**，例如生成货物、打开交易界面。之后有选项就显示选项，否则自动前进或等玩家按键
- **前进**：`ContinueConversation`（:414）
- **选项**：`DisplayChoice`（:486）。点击 `DialogChoiceBubble.OnDialogChoiceClick`（:29）→ `DialogUIManager.SelectChoice(index)`（:513）：执行 `Item3`，把当前对话设为 `Item2`，0.5 秒后 `ContinueConversation`
- **空格**：`advance_dialogue` 默认 Space（KeyBindHelper.cs:121）。`StoreUIManager.Update`（:248-256）里读，调 `DialogUIManager.OnAdvancePressed`（:152）和 `DialoguePhoneUIManager.OnAdvancePressed`。点击气泡也走同一个方法（:205-218）。按键效果：
  - 正在打字 → 立即显示整句，并标记 `isSkipCurrentDialog`，接着**立即执行 `endAction`**（:354）
  - 已显示完 → 下一句；最后一句则结束对话并执行 `endAction`（`FinishConversationNow` :175）
  - 正在显示选项 → 无效
  - **不会一次跳过整段对话**
- **本地选项**：`autoNextDialog`、`enableTypewriterEffect`、`dialogSpeed`、`autoCallNext`、`instantCallNextCustomer`

**拦截点**：客机 Prefix `SelectChoice`、`OnAdvancePressed`（转请求）。客机绝不执行 `startAction/endAction`。主机 Postfix `StartDialogue`、`ContinueConversation`、`Display*Text`、`DisplayChoice`、`SelectChoice` 广播文本和选项。

## 5. 议价（收货、卖货）

**两个方向共用一块交易平板 `NegociationUIManager`**，用 `ResolveMode`（:288）切换模式。模式名是从**顾客**角度起的：
- `Mode.Buying` = 顾客买，也就是**我们卖货**
- `Mode.Selling` = 顾客卖，也就是**我们收货**
- 另有 `Barter`（以物易物）、`InfoDealer`（情报）、`GunOrder`（枪械订单）

**价格**：没有出价和还价的回合。价格是 `GameItem.GetNegociatedValue()`（GameItem.cs:1740），由物品价值加 ItemFeature 修正算出。

**交易按钮（NegociationUIManager）**
- 卖货："出售 n 件" `OnSellAllClick`（:831）→ 预算够就 `SellMultiple`（:1448），不够就 `OpenConfirmPanel`（:1528），确认框的 `OnConfirmPanelYes`（:1547，无视预算强卖）/ `OnConfirmPanelNo`（:1567）
- 收货："购买" `OnBuyAllClick`（:893）→ `BuyMultipleItem`（:1422）；"接受批发" `OnWholesaleClick`（:1276）
- 以物易物、情报、枪械订单："接受" `OnOfferAcceptClick`（:1327，以物易物走 `PlayerStore.AcceptBarter` :3156）；左右箭头 `OnLeft/RightArrowButtonClick`（:1576/:1581）
- 其他：议价开关 `OnBargainClick`（:255）、缩放 `OnResizeClick`（:246）、点行选中商品 `OnRowClick`（:1152）
- 打开平板：点击顾客 `StoreClientMono.OnClick`（:333）→ `ToggleUI`（:231）；批发顾客在 `StoreClient.OnIntroduced`（:883）时自动打开

**议价按钮（BargainUIManager，由 `OnBargainButton` :546 分发）**：每种议价**对每个顾客只能用一次**，状态存在私有字段（:66-92），换顾客时 `Refresh`（:1119）重置。对话播放中或顾客走动时不可点（:336）。
- 让利 -10/-25/-50/-75%（`OfferDiscount` :784）、多付 +%（`OfferBuyingMarkup` :987）：必定接受
- 加价 +%（`OfferMarkup` :808）、压价 -%（`DemandBuyingDiscount` :1001）：掷 `RNG.GetRandomInt(0,99)`，阈值 `100 - 2p + 声望/6 (+15 活动顾客) + dealMaker`。失败可能拒绝但留下，也可能谈崩（声望 -3，`clientIntent` 改为 DIALOGUE，对话结束后 `DismissCurrentClient`）
- 勒索 20%（`Blackmail` :903）、威胁 20%（`ThreatenAug` :1054）：随机判定，影响声望
- 效果是给柜台商品加 ItemFeature 来改价（`ApplyOwnedItemFeature`/`ApplyNonOwnedItemFeature` :1441/:1460）

**成交**
- 卖货：`PlayerStore.SellItem`（:2725）：违禁品检查 `PerformOnSoldCheck`、扣顾客预算、`playerCash += 售价`、声望 `StoreReputation.OnItemTraded`、`SetItemOwned(false)`。物品留在柜台上，顾客离开时被删除
- 收货：`PlayerStore.BuyItem`（:2654）：`OnItemBought` 设为玩家所有，`playerCash -= 价格`，`MoveDealItemToInventory`
- 成交后播一次 `acceptDealDialogue`（:1481）或 `StoreClient.OnDealAccepted`（:628）；生意做完就播 allDone 对话，对话结束后顾客离开
- `PlayerStore.TryReinspectBeforeSale`（:2822）：顾客可能当场揭穿瑕疵，声望 -4

**拦截点**：客机 Prefix 所有 `NegociationUIManager.On*Click` 和 `BargainUIManager.OnBargainButton`（private，用 AccessTools）→ 转请求。兜底拦截 `PlayerStore.SellItem/BuyItem/AcceptBarter`。`BargainUIManager` 的"已用过"状态要用反射同步到客机。

## 6. 顾客相关的其他系统

- 举报和逮捕：`StoreSecButton.OnClick`（:73）→ `PlayerStore.OnCustomerReported`（:3451）→ `StoreUIManager.StartArrestSequence`（:860）；奖励在 `GrantWantedCaptureReward`（:3388）
- 通缉犯：`HandleWantedClient`（StoreClientManager.cs:1639，随机），`PlayerStore.OnCriminalVisit`（:1934）
- 安全检查：`HandleInspectionClient` / `ResetInspection`（:717/:697）；安保顾客发现赃物是随机判定（StoreClient.cs:1093-1150）
- 开枪：`Shotgun.cs:73` → `StoreUIManager.EnterShootingMode`（:1125）→ `Shoot`（:1287）→ `PlayerStore.OnWantedClientShot`（:3417）
- 当面质问瑕疵：`InspectionUIManager.OnConfront`（:323）
- 没有通用的顾客耐心计时；`clientImpatience` 只用于估价服务（AppraisalServiceHelper.cs:155-177）

## 7. 物品、格子、拖放、旋转

**区域**（都是 `EmporiumEntry.Instance` 上的属性，同一画面上的固定窗口，由 `EmporiumEntry.Validate()` :609-657 摆位）

| 区域 | 字段 | 尺寸 | 说明 |
|---|---|---|---|
| 库存（屏幕下方） | `invElement` / `invWindow` | 24×10（可变 28/20/16 宽） | 玩家主库存 |
| 议价桌 / 称重区 | `backInvinvElement` / `backInvWindow` | 18×4 | identifier "backInv"；放上去的物品就是 `currentNegociatedItem`（PlayerStore.cs:2873），**买卖都用它** |
| 顾客区 | `frontInvinvElement` / `frontInvWindow` | 18×4（可扩展到 14×21） | 顾客带来的东西放这里，紧贴议价桌上方；开店时显示 |
| 展示柜 | `showcaseElement` | 7×5 | |
| 垃圾桶 | `trashInvElement` | 单格 | |
| 外出地面 | `afterhourInventory` | | 回店时地面物品丢失 |
| 容器（储物箱等） | 物品的 `contentWindow.child` | 不定 | 双击打开（ItemMouseDoubleClickHandler.cs:177）；机器多格用 `MachineHelper.GetBodyStorage(item, idx)` |

- **物品 ID**：`GameItem.uniqueId`（GameItem.cs:68），来自 `PlayerStore.currentUniqueId`（:588）/ `GetUniqueID()`（:757）。固定装置是 -101/-102/-103。查找用 `EmporiumEntry.FindItemByUniqueID`（:1578，线性遍历）。`GetSplitItem`（拆分堆叠）和 `CloneLinked` 会领**新** id，所以客机不能自己生成物品，id 必须以主机为准
- **格子**：库存形状 `inventoryShape`；物品形状 `modifiedShape`（`minX/minY` 是所在格，另有 `orientation` 0-3 和 `flipped`）。能否放下由 `GameGridInventory.TryInventorySlot`（:640-693）判断，同一格不能重叠
- **序列化**：`PlayerStore.EncodeItem`（:976）/ `DecodeSaveItem`（:1109）。注意 `EncodeNode` 会往 `savedItemFeatureList` 追加，网络序列化要另写
- **拖放 `ItemMouseDragHandler`**：
  - 按下：`OnEventPress`（:83-144）
  - 开始拖：`StartDrag`（:400-453）。**物品不离开原库存**，只显示一个假图层（Alt 拖 1 个，Shift 拖一半）
  - 拖动中：`Drag`（:455-577），找目标格子并标红或标绿
  - 放下：`EndDrag`（:579-655）依次尝试：机器 Tab → 放进格子 `SlotMarker.TryAcceptOnce`（:607）→ 放进容器 → 堆叠 → 对物品使用（`GameItem.Target`）。放不下时物品其实没动过，自然回到原位
  - 其他移动路径：`ItemQuickTransferHandler`、`ItemMultiSelectHandler`、`ItemSelectHandler`、`GraphUtils.TryAccept*`
  - 最底层：`GameGridInventory.UncheckedAccept/Expel`（:713/:745）、`GameSlotInventory.UncheckedAccept/Expel`（:500/:539）
- **旋转**：**只在拖动中**能旋转。E 顺时针、Q 逆时针、F/鼠标中键翻转、R 复位，单件时滚轮也能旋转（KeyBindHelper.cs:106-111，ItemMouseDragHandler :104-136、:226-245）。拖动中的状态在 `GameItemElement.tempShape`（:85），放下后写进 `modifiedShape`
- **所有权**：`IS_OWNED_TAG` 决定物品能否拖动（GeneralHelper.cs:188-203、:285）

**拦截点**：客机 Prefix `StartDrag`（向主机请求锁定物品）、`EndDrag`（转请求，只做视觉清理）；覆盖其他路径的话 Prefix `SlotMarker.TryAcceptOnce/StackItemUnchecked` 等。主机 Postfix `UncheckedAccept/Expel` 广播所有移动。

## 8. 鉴定

- **放大镜是一件物品** `"magnifier"`（ToolDirectory.cs:227-245），要求目标带 `INSPECTABLE_TAG`。用法：拖到物品上（`EndDrag` → `GameItem.Target` :1086），或选中放大镜后点物品（ItemSelectHandler :275）→ `InspectionUIManager.OnInspectItem`（:159-197），按物品类型打开香烟、燃料、邮票、注射器等专用鉴定面板；估价物品打开估价面板（:600/:673）
- 别搞混：`StoreMagnifyingGlass` → `StoreUIManager.EnterMagnifyingMode`（:1205）是**换相机放大看顾客**，和鉴定物品无关
- **结果存在哪**：瑕疵是物品标签（如 `CIGARETTE_COLOR_ISSUE`）；真假和成色在 `ItemFeature`（:25-83）的 `fakeCondition/realCondition/isFeatureExposed/isFeatureDiscovered/isPublicHidden/valueModifier` 里；质问成功后 `ExposeFeature()` 并加 `ALREADY_CONFRONTED_TAG`
- **`IsExposed` 影响游戏逻辑**：`GetCurrentValueMod`（ItemFeature.cs:380）→ `AccumulateFeatureStages`（GameItem.cs:1711）决定价格，顾客 AI 也会读它（StoreClient.cs:729-738）。所以 exposure 必须由主机统一管理并共享，"只对鉴定者显示"只能在显示层做
- **所有显示鉴定信息的地方**：
  1. `InspectionUIManager` 各面板
  2. 议价平板的特征列表（NegociationUIManager.cs:1227、:1259-1274）
  3. 笔记本（NotebookUIManager.cs:89-96）
  4. 物品 tooltip `GameItemElement.GetTooltipBasic`（:972-1164，估值行 :1033-1046），以及 IngotPurityHelper :223、DurabilityHelper :228、`WaterFeatureHelper.CreateWaterFeatureTooltip`
  5. 扫描器 UI：ChemScanner :330、WaterScanner :244、WaterStrip :181
- **拦截点**：客机 Prefix `ItemFeature.SetExposed`（:446）/ `ExposeFeature`（:147）/ `DiscoverFeature`（:293）→ 转请求。上面 1-5 号显示代码要按"这个玩家是否鉴定过这件物品"过滤。

## 9. 关店后出门、地图、目的地、外面的商店

- **出门条件**：`StoreDoor.OnClick`（:40），要求 CLOSED、`visitLeftTonight > 0`、已解锁外出、没有重伤、没有 crackdown 等
- **流程**：`StoreDoor.Clicked`（:56）→ 后柜台有东西时先 `MapUIManager.OpenGoOutsideConfirm`（:134）→ **选背包** `StoreResponse.ShowAfterhourResponse`（存进 `EmporiumEntry.selectedBackpack`）→ `MapUIManager.OpenUI`（:93）：黑屏，`TransitUI.Open` + `EmporiumEntry.OnLeaveStore`（:698）
- **地图 `TransitUI`**（静态类）：列出 `AfterhourLocation.GetDiscovered()`，每页 5 个；点卡片 `Select`（:352），点出发 `OnTravelClicked`（:126）→ `MapUIManager.Travel(loc)`（:171）；关闭 `MapUIManager.CloseUI`（:109）不消耗外出次数
- **Travel**（有 inTransit 防重入）：在黑屏中 `OnGoingOutside` → `Current = loc` → `ShowStage`（:305）→ `loc.Arrive()` → `OpenLocationPanel`（:356）→ visits++
- **返回**：`MapUIManager.Return`（:212）→ 地面上还有东西时先警告 → `ReturnNow`（:237）→ `loc.Leave()` → `OnReturning`（:281）：`Current = null`，`visitLeftTonight--`，`TransferAfterhourToInv` 只带回口袋和背包里的东西，**地面物品丢失**
- **地点**（`AfterhourLocation.EnsureVanilla` :191）：
  - `dumping_ground`：拾荒，`ScavHelper.ScavengeDumpingGrounds`（随机）
  - `commissary`：配给站。`CommissaryElement.OnBuyClick`（:26）→ `CommissaryData.BuyItem`（:190）。**扣的是 `commissaryData.redeemedCredit`（食品券代币），不是现金**，买到的东西进 `afterhourInventory`
  - `dr_jackson`：发明家。`Arrive`（:90）把他当成顾客（`ActivateClientOutsideStore` :455），买东西走**普通议价平板**，扣现金
  - 另外还有官方 mod 注册的地点（`ModHelper.AddAfterhourLocation`）
- **当前位置**：`MapUIManager.Instance.Current`（null 表示在店里）、`IsOutside`、`IsInTransit`、`TransitUI.IsOpen`、`PlayerStore.playerLocation`（IN_STORE/INVENTOR）
- **事件**：`ModHook.OnLeavingStore*/OnReturningStore*/OnAfterhourArrive*/OnAfterhourLeave*`。注意 `OnGoingOutside`（:265）中途会误触发一次"回店"，判断位置要以 `Current` 为准

## 10. 弹出窗口

游戏里有**三套互相独立**的窗口系统，没有统一的基类或栈：
1. **PixelWindow**（不是 MonoBehaviour）：`Show()`（:601）、`Show(mousePos, worldTranslation, bool)`（:632）、`Hide()`（:677）、`Destroy()`（:689）、`ToFront()`（:799）。打开的窗口登记在 `WindowsHandler.visibleWindows`。店里固定的有 `invWindow/backInvWindow/frontInvWindow/showcaseWindow/trashInvWindow/afterhourWindow/responseWindow`（`StoreUIManager.IsInnateWindow` :531）。物品的 `contentWindow`（容器）和 `examineWindow` 也是 PixelWindow
2. **CustomUI 窗口**（UGUI）：`CustomUIManager.CreateWindow(id, title, layerId, …)`（:397），`CustomUIWindow.Show/Hide/Close`（:86/:95/:115）。使用者有地图 `transit_system`、地点面板 `afterhour_location`、议价平板、结算平板、选项 `game_options`、读档、制作人员名单
3. **纸面面板**：约 35 个 `XxxUIManager` 单例，`OpenUI/CloseUI` 基本就是 `panel.SetActive`，例如电话、PC、笔记本、配给站、鉴定面板。层级靠 `PaperPanelFocusStamp`；`StoreUIManager.CloseUI(string)`（:999）按名字关
- **Esc**：`StoreUIManager.ResolveEscape()`（:410）依次关闭：选项 → 结算 → Esc 菜单 → 地图 → 遮罩 → 拖拽 → 最上层窗口 `CloseTopmostEscapeTarget`（:474）→ 最后才打开 Esc 菜单
- **拦截点**：Postfix `PixelWindow.Show/Hide`、`CustomUIManager.CreateWindow` 与 `CustomUIWindow.Show/Hide/Close`，以及各 `XxxUIManager.OpenUI/CloseUI`

## 11. 暂停

- 游戏**没有暂停**：没有任何 `Time.timeScale` 赋值（已用全文搜索复核），Esc 菜单不暂停，打开任何窗口也不暂停
- 打开窗口时照常运行的实时逻辑：每秒的物品模拟（第 0 节）、电话计时器 `PhoneUIManager.Update`（:66-90）、各种 `MetaHelper.WaitAndDo` 协程
- 窗口失焦时帧率会被限制到 10fps（EmporiumOption.cs:741-745），主机切到后台时网络更新也会跟着变慢

## 12. 存档读档

- 文件：`save_{slotId}.es3`（SaveFiles.cs:112），索引 `saves_index.es3`（:37），历史备份 `save_{slot}_day{N}_{时间}.es3`。目录是 `Application.persistentDataPath`（LocalLow\Questing Goose Studio\Probably Stolen）
- 存档：`PlayerStore.SaveGame`（:875）→ `RotateIntoHistory` → `WriteSlotFile`（:945），写 `"playerStore"`、`"storeStation"` 两个键
- **自动存档只在两处**：睡觉后（EndOfDayUIManager.cs:277），新游戏时 `InitialSave`（:858）。**白天的进度不落盘**
- 读档：`LoadGameUI.LoadSlot`（:667）设置 `NewGameData.saveSlot/saveFile` → 载入场景 "InventoryScene" → `EmporiumEntry.Start`（:373-393）→ `PlayerStore.LoadGame`（:984）
- 内容：`PlayerStore` 的全部 `[ES3Serializable]` 字段（钱、房租、顾客管理器、声望、人脉升级、服务、健康、交易所、afterhour 状态……）和各库存的 JSON；`StoreStation` 的 `dayCounter` 和 `storeEventManager`。`currentClientInstance` 这类当前状态不存档
- 设置和 mod 启用顺序存在另一个文件 `SaveFile.es3`，不是存档槽

## 13. 金钱

- `PlayerStore.playerCash`（public int，:33）
- 方法入口：`ModCash`（:3834，`ModHelper.AddCredit` 也走它）、`PayMoney`（:2507）、`BuyItem`、`SellItem`、夜间服务费
- **没有统一入口**：大约 40 处代码直接写这个字段，Harmony 拦不全。做法：主机每帧检查 `playerCash`，变了就广播；客机直接用主机的值覆盖
- 另一种货币：配给站食品券 `commissaryData.redeemedCredit`

## 14. 随机事件

全部在主机的换日或开店时掷骰：
- 站点新闻：`StoreEventManager.OnDayStart`（:90）→ `QueueEvent`（:332）、`HandleNewEventNormale`（:357）、`PickRandomEventByType`（:410）、`PickRumorEvent`（:555）；到期在 `OnDayEnd`（:156）处理
- 夜间（在 `EndNight` 里）：入室盗窃 `HandleInsurance`（:2060）、破坏 `HandleVandalism`（:2143）、`LouBombHelper.OnNight`、`HealthData.OnSleep`
- 开店时 `CheckCrime`（:4022）、各种特殊顾客
- Afterhour 事件：`AfterhourEvents.OnNewDay`（:230-279）
- 其他随机系统：彩票、刮刮乐、自动售货机、养殖、化学、拾荒、战利品表

## 15. 输入、鼠标坐标

- 只用旧 Input Manager。`InputActionManager.Update`（:80）读 `Input.mousePosition`；快捷键走 `KeyBindHelper.GetKeyDown(id)`（可改键）；打字时 `StoreUIManager.IsAnyTyping` 会屏蔽快捷键
- 默认键：E/Q 旋转、F 翻转、R 复位、右键菜单或取消、Delete 丢弃、S 排序、Ctrl/Shift/Alt 快速移动、P 钉住、K 选项、O 操作提示、**Space 推进对话**、**B 叫下一位**、1-0 工具栏
- **F8**：正常情况下没被占用；但如果游戏目录有 `dev.txt`，F8 会打开开发者控制台（DevTools.cs:16-50）。玩家也可能把某个功能改绑到 F8
- **游戏区**：`LetterboxManager`（DontDestroyOnLoad）强制 16:9，对外提供 `GameAreaX/Y/Width/Height`，有黑边时会把 Overlay 画布改成 Camera 模式（`ConvertCanvases` :523）。PixelWindow 画布的逻辑分辨率约 960×540（`EmporiumEntry.UpdateScaleFactor` :934）
- **光标同步坐标**：用游戏区归一化坐标 `u = (mx - GameAreaX) / GameAreaWidth`，`v = (my - GameAreaY) / GameAreaHeight`（游戏自己在 StoreUIManager.cs:1275-1276 就这么算）。接收方反算成屏幕坐标，再用 `RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, screen, canvas.worldCamera)` 转成画布坐标。超出 [0,1] 时隐藏光标
- **画面判定**：在店里还是外出看 `MapUIManager.Instance.Current`、`IsInTransit`；店内的特殊相机模式看 `StoreUIManager.isShootingMode`、`isMagnifyingMode`

## 16. 游戏版本号

- 2026-12-11 起游戏是 **1.0.1.5**（Steam build 27316719）。0.46D 时 `Application.version` = "0.46D"、`VERSION_NUMBER = "VERSION 100-Rev13"`
- 1.0 起官方 mod 系统的版本检查用 `ModGameVersion.Current`（写死 "1.0.1.5"）：manifest 的 `<GameVersions>` 里写 "1.0.1.5" 或 "1.0.1"（前缀匹配）算覆盖；0 开头的旧版本号算"1.0 以前的编号，忽略"；不接受开区间。只影响 mod 列表里的颜色和"版本不符"提示，不拦加载
- `PlayerStore.GAME_VERSION = "1.0.1.5"`、`VERSION_NUMBER = "VERSION 101-Rev5"`，主菜单显示用，也存进存档的 `saveVersion`
- 1.0 的 manifest 还能写 `<Builds><Build><MinGameVersion>…</MinGameVersion><Folder>…</Folder>…`，按游戏版本选不同的 DLL（本 mod 没用）

## 17. 官方 mod 系统、MelonLoader、Steam

**官方 mod 系统**
- `ModLoader` 是首个场景里预置的对象（`DontDestroyOnLoad`）。Awake 时扫描 `<游戏目录>/Mods/` 下的**子文件夹**（每个子文件夹要有 manifest.xml 和列出的 DLL），然后扫描已订阅的创意工坊条目
- **能加载代码 mod**：`Assembly.LoadFrom` → 找到第一个 `IMod` 实现 → `new Harmony("mod."+ID).PatchAll(asm)` → `Init` → `OnEnable`
- **Mods 根目录下直接放的 .dll 会被完全忽略**，只有子文件夹才会被当成 mod。本 mod 已改为官方 mod，放在 `Mods\ProbablyStolenTogether\`（见 SPEC 第 0 节）
- 运行时读取列表：`ModLoader.Mods`（`List<LoadedMod>`）。可用字段：`Manifest.ID/Name/ModVersion`、`IsEnabled`（正在运行）、`Source`（Local/Workshop）、`WorkshopId`、`LoadError`
- 安全层（`ModScanner`、`ModCapability`、`ModTrust`、`ModTrustList`、`ModReflect`）**只作用于官方 mod 清单里列出的 DLL**，不扫描 MelonLoader 的 mod
- **`ModSteamGuard`**：只要本局真的加载了官方 mod 的 DLL 就会安装，之后不卸载，每 10 秒自检一次并重装被移除的补丁。它会 patch 下面这些 Steam 方法，而且 **Prefix 一律 `return false`，不区分调用者**（ModSteamGuard.cs:196-213，已复核）：
  - `SteamMatchmaking.InviteUserToLobby`、`SendLobbyChatMsg`
  - `SteamFriends.ActivateGameOverlayInviteDialog`（包括 ConnectString 版本）、`InviteUserToGame`
  - `SteamUser` 的鉴权票据和语音接口，创意工坊写操作
  - **不受影响**：`CreateLobby/JoinLobby/SetLobbyData`、`SetRichPresence`、`GetPersonaName`、`ActivateGameOverlay`、`ActivateGameOverlayToUser`、`ActivateGameOverlayToWebPage`、`SteamNetworkingSockets.*`、`SteamNetworkingMessages.*`、`SteamNetworkingUtils.*`、`Callback<T>`
  - **风险**：如果被拦的调用发生在官方 mod 的栈帧里（比如在它的 ModHook 回调中），那个 mod 会被永久停用。所以 `ModSteamGuard.GuardedCount > 0` 时**绝不能调用被拦的接口**
- 开发者控制台：Quantum Console，只有游戏目录有 `dev.txt` 时才启用；有用的命令有 `mod-steam-guard`、`mod-scan`
- **1.0.1.5 的变化**（2026-12-11 对比）：创意工坊 mod 用 network 不再需要开发者认证（`WORKSHOP_VERIFIED_ONLY_CAPABILITIES` 标了"2026-11-09 撤销，永远 false"）；新增 `window` 权限（低风险）；`ModSteamGuard` 不再拦 `Application.OpenURL`，新拦了控制台的 `QuantumConsoleProcessor.InvokeCommand`；`ModHook` 新增 `OnGameOver(endingId)`；同 ID 的本地 mod 和创意工坊 mod 同时存在时用本地的，创意工坊那份跳过

**和 MelonLoader 共存**
- 可以共存，Mods 文件夹互不干扰
- Harmony 版本：游戏引用的是 0Harmony 2.4.2，MelonLoader 0.7.3 自带 HarmonyX 2.10.2，两者程序集名都叫 `0Harmony`。游戏用到的 16 个 Harmony API 在 HarmonyX 2.10.2 里签名都还在。**运行时到底绑定哪一份还要实测**：启动诊断会打印 `typeof(Harmony).Assembly` 的位置
- 游戏代码里没有检测 MelonLoader、BepInEx、Doorstop 的逻辑
- 不要自己调 `SteamAPI.Init`；卸补丁用 `UnpatchSelf`，不要用不带参数的 `UnpatchAll`

**Steam**
- `SteamManager`（level0 预置，`DontDestroyOnLoad`）：`RestartAppIfNecessary(4348910)` → `SteamAPI.Init`；`Update` 里每帧 `SteamAPI.RunCallbacks`（:118-124），所以我们注册的 `Callback<T>` 能直接收到
- 游戏自己用到的 Steam 功能：成就、语言、创意工坊、网页叠加层、鉴权票据。**没有用 rich presence、大厅、好友邀请或 P2P**，不会和我们冲突
- Steamworks.NET 版本 2025.163（SDK 1.63），在 `Managed\com.rlabrecque.steamworks.net.dll`，mod 直接引用它

## 18. 1.0 新内容（2026-12-11 对比 0.46D，路径在 ps-decompiled\Assembly-CSharp\）

和联机有关的几处，以及 mod 怎么处理（SPEC 修改记录第 119 条）：

- **读档**：`PlayerStore.LoadGame` 每一步包在 `GuardedLoadStep` 里，出错跳过不中断；新增自定义难度（`CustomDifficulty.LoadRun(customDifficultyCode)`）、违禁品加价（`ScaleContrabandMarkup`）、隐藏储物箱（`dumpingGroundStashInvJSON`）。mod 的快照照这个顺序载入
- **隐藏储物箱**（`HiddenStashHelper`）：在垃圾场拾荒时有概率发现（`RollDiscovery`，只在主机）；用材料修 4 次才能打开；第一次打开生成战利品（`OnOpened`，私有）。在垃圾场时摆在地上（`afterhourInventory` 右下角），离开时收进 `EmporiumEntry.stashHolderElement`（`Park`），到达时摆回（`OnArriveDumpingGround`，两边都会跑）。存档前临时收起（`ParkForSave`/`RestoreAfterSave`）。mod 把存放处作为第 22 号固定格子同步，战利品只在主机生成。地上"有没有东西"用 `HasLooseItemsOnGround`（不算储物箱）
- **柜台分页**（`StockPageHelper`）：卖家的货放不下前柜台时分页，没显示的页放在临时格子里（不同步，翻页时主机那边物品进出前柜台，客机跟着增删）。平板上的翻页按钮 `OnStockPagePrevClick/NextClick`
- **枪匠订单**：`GunOrderData` 新增以货抵酬（`isItemReward`、`isRewardPickOpen`、`rewardAllowance`，平板"拿走物品" `OnRewardTakeClick` → `GunOrderItemReward.TakeItems`）和阵营订单（`factionId`、`isFactionDealAccepted`，开关 `OnFactionDealToggleClick`）
- **固定物品**：`ItemPinHelper.SetPinned` 会调 `PlayerStore.OnCounterItemPinChanged`，后柜台上自己的东西取消固定时当成刚放上去（可能开始议价）
- **确认框**：`MachineHelper.SetupCancelAction`（打印机、DNA 操作机右键取消正在做的活）、`RuinedMachineHelper.RequestDismantle`（拆还有东西的废墟机器）都先弹 `GenericConfirmationUIManager.OpenPanel`
- **只在本机打开的窗口**：缺货告示牌（`OutOfStockSignHelper`，改的是标签 `OUT_OF_STOCK_SIGN_OFF_STRING`，主机生成顾客时读）、反应堆升级（`ReactorUpgradeWindow`，点节点 `ReactorUpgradeGraph.Spend`）、可编程打印芯片（`ProgrammableChipHelper` 的 Activate/Delete/ScanAllOwned）
- **废墟机器**（`RuinedMachineHelper`）：第一次打开窗口时生成零件（`PopulateSection`，带随机）；拿走零件会触发防拆装置（`MarkTampered`、`FireAntiTampers` 毁掉相连的零件）
- **搅拌机自动搅拌**（`MachineBlender.OnItemInserted`）：放进东西就搅拌，和饲料机一样只该在主机发生
- **多选拖动整组旋转**：`ItemMultiSelectHandler.FormationShape`（私有）给出旋转后每件的位置
- **结局表**（`GameEnding`）：其他 mod 注册的结局可以带 `RunOnTriggered`
- 只在夜里运行的新机器（弹药压制机、回收机、拆解机、重新包装机、材料压实机等）、模块编程器、反应堆充能都在主机，换日快照带过去
- 不要给 `ChemicalHelper`、`WaterHelper.IsEmpty/IsWet/GetTotalVolume`、`Liquid` 打补丁：`ChemicalHelper.IsReactionSkipAllowed` 发现这些方法上有任何 Harmony 补丁就关掉"静置容器跳过反应"的优化，夜里化学模拟会变慢
