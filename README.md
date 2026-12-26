# AzothLab — ROG Azoth Extreme（夜魔 EX）自制灯效与 OLED 屏幕工具

## 键盘当前状态

> 更新于 **2026-12-24**。设计灯效前先看这里：键帽一换，光的样子就全变了。换了硬件就先改这一节。

| 部位 | 现在是什么 | 对灯光的影响 |
|---|---|---|
| 键帽 | 半透明黑色 PC 帽 | 整颗帽子的顶面和侧面都透光，颜色能连成片；帽顶正中轴心处有一小块暗影；字符是白色的，不靠灯光显示 |
| 长键 | Tab、Caps、Enter、两个 Shift、Backspace | 每个键只有一颗灯，灯附近亮，两端偏暗 |
| 空格 | 同款 PC 帽 | 只有正中轴体处一个光点，不会整条亮 |
| 外壳 | 金色金属壳，斜向刀纹 | 金色边框一直在画面外圈 |
| 连接 | USB 有线 | 灯效和传屏幕都走这根线 |

上一套键帽：黑色不透光 PBT（到 2026-12-24 为止），光只从字符和键缝漏出来，比现在暗得多。墨战、蜂巢换色、一闪、落键谱是按那套键帽设计的。

> Unofficial lighting + OLED toolkit for the **ASUS ROG Azoth Extreme** keyboard on Windows: a 30 fps per-key lighting engine with ~100 designs, a tray switcher, and an OLED animation uploader — no Armoury Crate or Gear Link needed.
>
> **非官方项目**，与 ASUS / ROG 无关。ROG、Azoth、Gear Link 是 ASUS 的商标。仓库里**不包含**任何 ASUS 的程序、固件或官方图片素材。使用风险自负——写错命令最坏情况是键盘控制接口卡住，拔插 USB 即可恢复（本工具从不写键盘闪存）。

键盘：ROG AZOTH EXTREME，有线 USB `0B05:1B3F`，ANSI 81 键，OLED 184×97。控制接口是 HID `MI_01`（usage page `0xFF00`，收发 65 字节）。

## 能做什么

- **键盘灯效**：电脑实时算、约 30 帧/秒推到每个键。赤轮、故障星空、双层球、弹球、摆浪、双龙戏珠、心电（跟打字速度联动）、彩虹系列、官方渐变预设、万花筒 I / VI、精密齿轮、霓虹方块、金库重栓、苍穹地平仪、金缮、锦鲤、指尖系列（墨战 / 蜂巢换色 / 一闪 / 落键谱，知道你按的是哪个键）……大部分都有多套配色（蓝紫、青绿、金黄、银白、粉、粉金……）。也能一键调用键盘固件自带的 10 种灯效。
- **灯塔提示**：Claude 桌面端发 Windows 通知时，键盘中央亮一下“灯塔”，叠加在当前灯效上。
- **OLED 屏幕**：任意图片 / GIF 编码上传（实测 6.7 MB、187 帧也能存）；最近 24 个上传一键切回；动画库（`oled\library\<动画>\<变体>.gif`）；固件自带的 6 个动画秒切，且不会冲掉已上传的自定义动画。
- **托盘切换器**：分「键盘区」和「屏幕区」，每个选项前面都有图标——灯效图标由引擎实时渲染成迷你键盘，GIF 图标是 GIF 自己的画面。屏幕上传期间自动拦住切灯效，避免两边抢通信通道。菜单只建一次，点开即出；换灯效由正在跑的动画程序直接接手，不用重启。
- **静默模式**：全键盘熄灭 + 关屏，适合睡觉时开着电脑跑任务。

## 快速开始

环境：Windows 10/11，Windows PowerShell 5.1（自带），.NET Framework 4.x（自带，`Add-Type` 用它编译 C#）。不需要装别的。

```powershell
# 第一次运行会自动把 AzHid.cs + AzFx.cs 编译成 AzLight.dll
powershell -ExecutionPolicy Bypass -File .\azfx.ps1 -Design designs\chilun.json   # 应用一个灯效
powershell -ExecutionPolicy Bypass -File .\azfx.ps1 -Status                       # 看状态
powershell -ExecutionPolicy Bypass -File .\azfx.ps1 -OledImage C:\path\to\a.gif   # 传图到屏幕
wscript .\launch-tray.vbs                                                          # 打开托盘切换器
powershell -ExecutionPolicy Bypass -File .\tools\make-shortcut.ps1                     # 桌面快捷方式（可选）
```

想用官方动画做动画库：官方屏幕动画原图可以在 Gear Link 网页版夜魔 EX 设备页里找到（184×97 GIF）。自己下载后按 `tools\setup-library.ps1` 里的结构放进 `oled\library\`。本仓库不分发这些素材。

## 文件

| 文件 | 作用 |
|---|---|
| `azfx.ps1` | 总入口：`-Design x.json` 应用灯效；`-Stop`；`-Status`；`-Flash`（灯塔）；`-OledImage` / `-OledUpload` 上传屏幕；`-OledPreset 0..5` 切固件自带动画；`-OledShowCustom` 切回自定义动画；`-Busy` 查询是否正在传屏幕（传的时候其他命令都会被拒绝） |
| `AzHid.cs` | Windows HID 读写（带读写超时） |
| `AzFx.cs` | 灯效引擎（所有动画、场景切换、灯塔叠加、打字速度检测）+ 屏幕编码 / 上传（`AzOled`） |
| `tray.ps1` / `launch-tray.vbs` | 托盘菜单 / 无窗口启动器 |
| `designs\*.json` | 灯效方案（见下） |
| `notif-watch.ps1` | 监听 Windows 通知，看到 Claude 的就触发灯塔（只看通知来源，不读内容） |
| `switch-lib.ps1` | 托盘和 `azfx.ps1` 共用：查询是否正在传屏幕；把新灯效直接交给正在跑的动画程序（写 `switch.txt`） |
| `recent-lib.ps1` | 「最近上传」记录的读写 |
| `restore-onboard.ps1` / `handback.ps1` | 切回板载灯效 / 交还给官方软件 |
| `tools\` | 不常用的脚本：`setup-library`（用下载好的官方 GIF 搭动画库）、`test-thumbs`（把托盘所有图标渲染成总览图）、`make-shortcut` / `set-icon`（桌面快捷方式）、`az`（发原始 HID 命令，底层调试）、`notif-*` / `toast-*`（通知诊断） |
| `_archive\` | 旧备份和一次性文件，只在本机，不进 git |

运行时会生成日志、状态文件、`AzLight.dll`、`oled\` 缓存等，都在 `.gitignore` 里。个人设置放 `local-config.json`（不进 git），目前只有一项：`{ "benchUrl": "…" }`，托盘里「打开手机灯效台」用。

## 方案文件格式（designs\*.json）

```json
{ "name": "故障星空·粉金", "family": "故障星空", "skin": "粉金", "type": "animated", "effect": "glitch",
  "colors": ["#0a0206", "#ff1e78", "#ffb400", "#ffc0d8"], "speed": 1, "fps": 30 }
```

- `type`
  - `animated`：电脑实时推送，`effect` 选引擎里的效果，`colors[0]` 一般是底色
  - `static`：逐键，`base` + `keys` 按键名上色
  - `scenes`：多个方案按前台程序名 `match` 切换，`rotate` 秒数轮播
  - `hardware`：键盘固件自带灯效，`mode` = static / breathing / colorcycle / reactive / wave / ripple / starrynight / quicksand / current / raindrop，可带 `color1` / `color2`、`speed`（slow/normal/fast）
  - `silent`：全黑 + 关屏
- `effect`（animated）：galaxy、flow、breathe、rain、pulse、fire、wheel（赤轮）、glitch（故障星空）、audio、balls、orb、pendulum（摆浪）、dragons（双龙）、ecg（心电）、rainbow / rainbow-diag / rainbow-ring / rainbow-spin / colorcycle、gradwave（官方渐变预设）、kaleido / kaleido-glass / kaleido6（万花筒）、inkwar（墨战）、hive（蜂巢换色）、slash（一闪）、score（落键谱）
- `boost`：白天增强，电脑推送的灯效默认开（该亮的地方拉满，只变亮不变暗，空格单独拉满）；写 `false` 可以让某个方案保持原样
- `family` + `skin`：托盘按 family 归成一级菜单，同 family 的多个 skin 展开成二级菜单

## 协议笔记

**灯效**（参考：开源项目 G-Helper）
- `12 00` 读状态：[10] 当前灯效模式，[11] 当前配置（6 = 配置 1）
- `51 2C mode 00 speed bright colormode 00 02 R G B R2 G2 B2 R3 G3 B3`：板载模式（不写闪存）；wave / ripple / quicksand 要分块发
- `51 2C 0F …` 进入直控；`C0 81 n 00 (led R G B)×n` 逐键颜色，每包最多 14 键，回 `C0 82`
- `50 55` 写入闪存——**本工具从不发送**，所以拔插一次就回到官方设置
- LED 编号 = 列 × 8 + 行

**屏幕**（参考：Gear Link 网页版的设备脚本）
- 184×97；每帧顺时针转 90° 后按 RGB565 小端存储
- 文件头：静态图 `01 00 E8 03`；动画 `[帧数 u16][每帧毫秒 u16 …]`，随后是全部帧
- `61 01 00 00 <总包数 u32>` 开始；`61 02 <剩余序号 u32> <58 字节>` 序号倒数到 0，键盘每 20 包确认一次（`[7][8]=00 00` 正常，`FF AA` 表示从 [3..6] 重传）；`61 03` 播放已存的自定义动画
- 约 16 KB/秒（硬件限制）；实测 6.7 MB（187 帧）可以存下
- `61 00 00 00 idx`：固件自带动画 0–5（rog-logo、city-rog、building-rog、rog-explosion、cityfirework、rog-shines），不影响已存的自定义动画
- `69 00 00 00 0/1`：屏幕关 / 开；`68` 亮度；`63` 时间；`64` 电量；`65` 通知；`66` 硬件监控；`67` 音乐模式；`6B` 是 KPS 模式的独立自定义图位
- `24 xx` 查询类命令里有几个会让接口卡死，别乱发

## 排错

- **键盘不认命令 / 写入超时 / 状态显示 waiting**：拔插一次键盘 USB。
- **托盘没反应**：看 `tray.log`，重开托盘。
- **屏幕上传失败**：看 `oled\tray-upload.out`。上传有全局互斥锁，同一时间只能传一个。

## 想做但还没做

- 改键、宏、旋钮
- 屏幕的动态信息模式（时间、硬件监控、通知、音乐）
- 无线 / 蓝牙模式下的控制（目前只测过有线）

## 致谢

协议的灯效部分参考了 [G-Helper](https://github.com/seerge/g-helper)。大部分灯效由 Claude 和 Claude 派出的子代理设计、实现，键盘主人负责审美把关和实机验收。
