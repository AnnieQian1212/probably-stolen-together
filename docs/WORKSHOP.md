# 创意工坊页面文字

下面每一段代码框里的内容可以直接复制到 Steam 创意工坊。中文简介和英文简介可以都放在描述里（先中文后英文，中间空一行），也可以只放一种。

---

## 标题

```
Probably Stolen Together
```

## 简介（中文）

```
和一位 Steam 好友一起经营同一家当铺：同一个存档、同一天，两个人同时在店里。
买卖议价、机器、电话、外出拾荒都两边同步，开店、出门、睡觉这类大事要两个人都同意。
两个人都订阅后，主机在主菜单「联机」里创建房间，朋友从 Steam 好友列表加入游戏。
```

## Description (English)

```
Run the same pawn shop with a Steam friend: one save, one day, both of you in the shop at once.
Trading, bargaining, machines, phone calls and trips outside are shared, and big calls like opening up, going out or sleeping need both players to agree.
Both subscribe, the host picks Co-op → Host a room in the main menu, and the friend joins through the Steam friends list.
```

## 更新说明 v0.3.0

```
v0.3.0
- Updated for game version 1.0.
- 1.0 content works in co-op: hidden stash, stock pages, gun order rewards and faction deals, reactor upgrades, programmable chips, ruined machines, out-of-stock sign.
- Both players need this version to connect (0.2.x can't connect).
```

（中文：跟进游戏 1.0；1.0 的新内容联机能用：隐藏储物箱、柜台翻页、枪匠以货抵酬和阵营订单、反应堆升级、可编程打印芯片、废墟机器、缺货告示牌。两个人都要更新到这个版本才能连上，0.2.x 连不上。）

## 更新说明 v0.2.1

```
v0.2.1
- Lower latency: when the client moves items in the backpack, counters, showcase or boxes, they land at once instead of waiting for the host.
- Changes on the host side reach the client sooner.
- Both players need this version to connect (0.2.0 and 0.2.1 can't connect).
```

（中文：降低操作延迟，客机在背包、柜台、展示柜、箱子里挪东西松手就到位；主机这边的变化更快传到客机。两个人都要更新到这个版本才能连上，0.2.0 和 0.2.1 连不上。）

## 更新说明 v0.2.0

```
v0.2.0
- The client's item use (food, meds, lottery, unpacking...), tools (magnifier, labelers, scanners) and trades (barter, info, gun orders, wholesale) now work properly.
- Game over, joining while the host is outside, and leaving to the menu are handled.
- Many smaller sync fixes. Both players need this version to connect.
```

（中文：客机的使用物品、工具、各种交易现在都正常了；结局、主机在外面时加入、回主菜单都处理了；还有很多同步的小修复。两个人都要更新到这个版本才能连上。）

## 更新说明 v0.1.5（第一次上传）

```
第一个创意工坊版本。
First Workshop release.
```

## 以后更新说明的写法

每次更新写两三行，说明改了什么、两个人是否都要更新（版本不一样连不上）。例如：

```
v0.1.6
- 修复：……
- 两个人都要更新到这个版本才能连上。

v0.1.6
- Fixed: ...
- Both players need this version to connect.
```

## 更新到创意工坊（一步完成，推荐）

用 `tools\WorkshopPublish` 这个工具：按 `workshop\probably_stolen_together.vdf` 把模组文件夹、封面、更新说明、可见性和标签（`Mod`、`Gameplay`、`Multiplayer`、`Co-op`）一次提交。
它通过已登录的 Steam 客户端上传，不用输账号密码，也不会像 steamcmd 那样把 Steam 客户端挤下线。Steam 客户端要开着并且在线。

```
D:\github-repo\probably-stolen-together\tools\WorkshopPublish\bin\Release\net10.0\win-x64\WorkshopPublish.exe
```

- 双击或在 cmd 里运行：先列出要上传的内容（物品、模组版本、封面、更新说明、可见性、标签），输入 `y` 回车才开始上传
- `--tags-only`：只改标签，不上传文件
- `--check`：只检查能不能连上 Steam，什么都不改

每次发新版本：打包新版本 → 改 vdf 里的 `changenote`（`publishedfileid` 不要动）→ 运行这个工具。订阅的人会自动收到更新。每次更新开发者也要审核。

编译（工具没编译过时）：`dotnet build tools\WorkshopPublish -c Release`

---

## 第一次创建物品（steamcmd）

游戏没有上传按钮，用 Valve 的命令行工具 steamcmd 上传（模组教程 dragonpan2/probably-stolen-modding 的 "Publishing with steamcmd" 一节，标注"经开发者审阅"）。

1. 第一次上传前，在 Steam 网站上同意一次创意工坊协议：https://steamcommunity.com/sharedfiles/workshoplegalagreement
2. 装 steamcmd：从 Valve 官方下载 https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip ，解压到例如 `C:\steamcmd`，先双击运行一次 `steamcmd.exe` 让它自己更新，看到 `Steam>` 后输入 `quit`。
3. 上传配置文件是仓库里的 `workshop\probably_stolen_together.vdf`：
   - 上传的文件夹：`dist\ProbablyStolenTogether`（打包后的 4 个文件）
   - 预览图：`dist\preview.png`（小于 1 MB，可以换成自己的图）
   - 第一次上传设成隐藏（`visibility` 2），自己订阅测过再公开
   - 没写简介：上传后在网页上把这个文件上面的简介贴进去（以后用 steamcmd 更新时也不会把网页上的简介冲掉）
4. 运行（`<账号名>` 是 Steam 登录用的账号名，不是昵称；会问密码和手机令牌验证码）：

```
C:\steamcmd\steamcmd.exe +login <账号名> +workshop_build_item "D:\github-repo\probably-stolen-together\workshop\probably_stolen_together.vdf" +quit
```

5. 上传成功后 steamcmd 会打印物品编号，并写回 vdf 文件里的 `publishedfileid`。物品页面：`https://steamcommunity.com/sharedfiles/filedetails/?id=<编号>`。在页面上：粘贴简介、选标签、需要时加更多截图。
6. 开发者要审核（他们说用网络的模组人工审核，最长 24 小时）。
7. 自己订阅测试：游戏 `Mods` 里如果还留着本地的 `ProbablyStolenTogether`，游戏会用本地的、忽略创意工坊的。要测创意工坊版本就先把本地那份移走。测好后在物品页面把可见性改成公开。

**以后更新**：用上面的 `WorkshopPublish`（一步完成）。steamcmd 只在创建新物品时需要；用 steamcmd 上传会把 Steam 客户端挤下线，上传完要重开 Steam。
