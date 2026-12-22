<div align="center">

<img src="assets/icon.png" width="88" alt="">

# CallStrip

**同时开着好几个会？一眼看清哪边听得到你，点一下就静音对的那个。**

Windows 上的置顶小条，分别显示你在每个 Zoom / Google Meet 会里的麦克风、摄像头和扬声器。

[English](README.md) · 简体中文

![演示：每个会各占一段，切换其中一个 Zoom 会的麦克风，让另一个 Zoom 会在本机不出声](docs/demo.gif)

</div>

## 为什么做它

常见的静音工具关的是整个系统的麦克风。同时开着几个会、只想在其中一个会里说话时，这没有用。CallStrip 分别读取和点击每个会自己的静音按钮，所以小条上显示的就是每个会里的真实状态。

## 能做什么

进会时自动出现，会都结束后自动收起。每个会各占一段，不限数量。同一个软件开了几个会时会编号（**Zoom 1**、**Zoom 2**），鼠标停在名字上能看到入会时间，或者是哪个 Meet。

| 按钮 | 显示什么 | 点一下 |
|---|---|---|
| **麦克风** | 绿色：会里的人听得到你。红色带斜杠：已静音。灰色带 `?`：读不到，鼠标停上去看原因 | 切换你在这个会里的麦克风 |
| **摄像头** | 同一套颜色，绿色表示会里的人看得到你 | 切换你在这个会里的摄像头 |
| **扬声器** | 白色：正在播放。红色：已在本机静音。灰色：还没有声音 | 只让这个会在本机不出声，会里的人照样听得到你。会有倒计时提示，10 分钟后自动恢复 |
| **×** | | 隐藏，这一轮会开完后自动恢复 |

- **不抢焦点**：正在别的窗口打字也能点，鼠标指针不会被挪走。
- **别人看不到**：共享屏幕、录屏、截图里都没有它。
- **失败会如实显示**：软件自己的按钮真的变了才算成功；没变就描红，悬停能看到试过哪些办法。
- **不联网**：不用账号，不用浏览器扩展，数据不离开你的电脑。
- 拖动空白处可以挪位置，下次还在那里。
- 界面有英文和简体中文，跟随 Windows 显示语言。

## 安装

需要 Windows 11（或 Windows 10 2004 以上）、Zoom 桌面客户端，Google Meet 要用 Chrome 打开。不用编译，也不用装运行环境，用的是系统自带的 Windows PowerShell 5.1。

```powershell
git clone https://github.com/jeffyqwang/callstrip
cd callstrip
powershell -ExecutionPolicy Bypass -File install.ps1
```

然后进一个会就能看到。`install.ps1` 会给当前用户建一个计划任务：登录时启动，意外停掉后一分钟内拉起来。不需要管理员权限，也不复制文件，所以请保留这个文件夹；挪了位置就再跑一次。

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1 -Status      # 看状态和最近日志
powershell -ExecutionPolicy Bypass -File install.ps1 -Uninstall   # 停掉并卸载
```

## 命令

可以绑到快捷键或启动器（Raycast、PowerToys、AutoHotkey 等）：

| 脚本 | 作用 |
|---|---|
| `src\callstrip-ctl.ps1` | 显示 / 隐藏小条，没在运行就启动。`-Status` 只看状态 |
| `audio\app-mute.ps1` | 让所有 Zoom 会在本机静音 / 恢复。`-App Meet` 换成 Meet，另有 `-On`、`-Off`、`-Status` |

## 测试情况

| | 情况 |
|---|---|
| Windows 11，Zoom 和 Chrome 为简体中文，各开一个会 | 在真实会议里用过 |
| 同一个软件开几个会 | 用模拟的会议窗口测过，**还没用真实会议测** |
| Zoom 和 Chrome 为英文、日文、繁体中文 | 按钮文字已写进去，**还没在真实会议里确认** |
| Windows 10 | 2004 以上应该能用，没测过 |

按钮是按文字识别的。遇到不认识的文字会显示灰色 `?`，不会显示错误的状态，Zoom 的那段文字会记进日志。碰到这种情况欢迎提 issue，附上 `tests\probe-readonly.ps1` 的输出（只读，不点任何按钮）和软件语言。

## 已知限制

- **Meet 的标签页要露在外面**：是当前标签页，或者画中画小窗开着时才读得到，否则显示 `?`。同时开几个 Meet 时，请各放一个 Chrome 窗口。
- **点 Meet 的按钮偶尔没反应**：按钮会描红，需要再点一次。原因还没找到。
- **让 Meet 在本机静音时，整个 Chrome 都不出声**：Windows 只能按程序静音。带 `--user-data-dir` 单独启动的 Chrome 不受影响。
- Google Meet 只支持 Chrome，暂不支持 Edge 等浏览器。
- 同时进几个 Zoom 会，需要你的 Zoom 账号和设置允许。

工作原理、文件说明和测试方法见[英文说明](README.md#how-it-works)。

## 许可证

[MIT](LICENSE)。CallStrip 是独立项目，与 Zoom、Google 没有关联，也未获其认可。Zoom 和 Google Meet 是各自所有者的商标。
