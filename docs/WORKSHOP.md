# 创意工坊页面文字

下面每一段代码框里的内容可以直接复制到 Steam 创意工坊（它用 BBCode 格式：`[h1]` 是标题，`[list][*]` 是列表，`[b]` 是加粗）。中文简介和英文简介可以都放在描述里（先中文后英文），也可以只放一种。

---

## 标题

```
Probably Stolen Together
```

## 简介（中文）

```
[h1]双人联机[/h1]
和一位 Steam 好友一起经营同一家当铺：同一个存档、同一天，两个人同时在店里。

[h2]怎么玩[/h2]
[list]
[*]两个人都订阅这个模组，版本要一样。第一次进游戏时在"改装件"菜单里批准一次（会提示它要用网络和 Steam）。
[*]主机：主菜单「联机」→「创建房间」→ 选一个存档。
[*]客机：主菜单「联机」→「加入房间」→ 在 Steam 好友列表里右键主机 →「加入游戏」。
[*]F6 显示或隐藏左上角的联机信息。
[/list]

[h2]两个人一起做什么[/h2]
[list]
[*]店里的物品、钱、天数两边一样；谁挪东西对方都看得到。
[*]顾客、对话、买卖和议价两个人都能操作。
[*]开店、关店、出门、去哪里、回店、睡觉、结束这一天，都要对方同意。
[*]外出拾荒、配给站、博士那里，两个人一起去。
[*]机器、电话、王哥的升级页面、治安档案两边同步。
[*]设置里可以选"两边同步打开窗口"：对方打开、拖动、关上窗口，你这边也跟着。
[/list]

[h2]注意[/h2]
[list]
[*]只支持两个人。
[*]玩的是主机的存档。客机联机期间不会写入自己的存档。
[*]只能用已有的存档创建房间。想用新存档，先在"新游戏"里开一局，再回来创建房间。
[*]主机装的模组客机也要装、版本一样；客机多装的模组没关系。
[*]需要 Steam。模组只通过 Steam 和好友连接，不连别的网站，不读写自己文件夹以外的文件。
[*]还在测试，可能有问题。遇到问题请留言说明发生了什么，最好附上两个人的游戏日志：
C:\Users\你的用户名\AppData\LocalLow\Questing Goose Studio\Probably Stolen\Player.log
（出问题后先别重开游戏，日志每次启动会被覆盖。）
[/list]
```

## Description (English)

```
[h1]Two-player online co-op[/h1]
Run the same pawn shop with a Steam friend: one save, one day, both of you in the shop at the same time.

[h2]How to play[/h2]
[list]
[*]Both players subscribe to this mod (same version). The first time, approve it in the Mods menu (it asks for network and Steam access).
[*]Host: main menu "Co-op" → "Host a room" → pick a save.
[*]Friend: main menu "Co-op" → "Join a room" → right-click the host in your Steam friends list → "Join Game".
[*]F6 shows or hides the co-op info in the top-left corner.
[/list]

[h2]What you share[/h2]
[list]
[*]Items, money and the day are the same on both screens; you see each other move things.
[*]Both players can handle customers, dialogue, buying, selling and bargaining.
[*]Opening and closing the shop, going out, travelling, returning, sleeping and ending the day all need the other player's agreement.
[*]Scavenging, the commissary and Dr. Jackson's place: you go together.
[*]Machines, phone calls, Wild's upgrade network and the security record are shared.
[*]Option "Open windows on both screens": when your partner opens, drags or closes a window, yours follows.
[/list]

[h2]Notes[/h2]
[list]
[*]Two players only.
[*]You play on the host's save. The joining player's own saves are never written while connected.
[*]Rooms use an existing save. For a new save, start it from New Game first, then come back and host.
[*]The joining player needs every mod the host has, same versions. Extra mods on the joining side are fine.
[*]Requires Steam. The mod only connects to your friend through Steam; it doesn't contact any other site or touch files outside its own folder.
[*]Still in testing. If something goes wrong, please comment with what happened and, if you can, both players' game logs:
C:\Users\<your user name>\AppData\LocalLow\Questing Goose Studio\Probably Stolen\Player.log
(Don't restart the game first; the log is overwritten on every launch.)
[/list]
```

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

## 标签建议

创意工坊上传时如果能选标签：`Multiplayer`、`Co-op`、`Gameplay`（按游戏提供的标签选）。

---

## 怎么上传（steamcmd）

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

**以后更新**：打包新版本 → 把 vdf 里的 `changenote` 改成这次的更新说明（`publishedfileid` 不要动）→ 再运行一次同样的命令。订阅的人会自动收到更新。每次更新开发者也要审核。
