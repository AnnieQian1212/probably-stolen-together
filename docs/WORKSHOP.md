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

## 标签

steamcmd 的上传配置和网页都改不了标签，用 `tools\WorkshopTags` 这个小工具（通过已登录的 Steam 客户端设置，不用密码，也不会把客户端挤下线）。Steam 客户端要开着并且在线。

```
D:\github-repo\probably-stolen-together\tools\WorkshopTags\bin\Release\net10.0\win-x64\WorkshopTags.exe
```

- 不带参数：设成 `Mod`、`Gameplay`、`Multiplayer`、`Co-op`
- 带参数：设成指定的标签，例如 `WorkshopTags.exe Mod Gameplay Multiplayer Co-op QoL`（会替换掉原来所有的标签）
- `--check`：只检查能不能连上 Steam，什么都不改

编译（工具没编译过时）：`dotnet build tools\WorkshopTags -c Release`

标签不改模组文件，游戏按文件指纹认模组，所以玩家不用重新批准。但开发者的人工审核怎么判断看不到，为了不多一次审核：**等下次发新版本时，steamcmd 上传完马上运行这个工具**，一起审。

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
