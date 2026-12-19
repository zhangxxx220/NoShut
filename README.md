# NoShut · 锁机

一个 25KB 的 Windows 锁机小工具：**一键锁住键盘鼠标 + 关屏，但整台电脑和后台程序继续运行**，按你设定的组合键即可解锁。
出门在外怕家里人顺手把你电脑关机、动你东西的时候用。

- 单文件、纯 .NET Framework 4.8（Win10/Win11 自带），不装运行库、不联网、不写注册表启动项
- 界面是深色玻璃卡片风格，锁屏上直接显示当前时间和解锁快捷键
- 开源 MIT，代码就一个 `NoShut.cs`

## 下载

到 [Releases](https://github.com/zhangxxx220/NoShut/releases) 下载：

| 文件 | 说明 |
| --- | --- |
| `NoShut.exe` | 免安装绿色版，双击即用，配置写在 exe 旁边的 `config.ini` |
| `NoShut-win64.zip` | 同上，打包了 exe + config.ini + 说明 |

## 怎么用

1. 双击 `NoShut.exe` → 右下角托盘出现盾牌图标。
2. 双击托盘图标打开设置：
   - **解锁快捷键**：点进输入框，直接按你想用的组合键（默认 `Ctrl+Alt+Shift+L`）
   - 是否禁用电源键 / 合盖休眠、是否隐藏开始菜单里的关机项、锁定后多少秒关屏、多少分钟自动解锁
3. 托盘右键 → **锁定**（或命令行 `NoShut.exe --lock`）。
4. 解锁：按那组快捷键；或者运行 `NoShut.exe --unlock`；或者托盘右键 → 解锁。

> ⚠️ 锁上以后键盘鼠标对本机就失效了（只放过解锁快捷键），**先把快捷键记住**。忘了的话用另一台机器/远程运行 `NoShut.exe --unlock` 也能救回来。

## 它到底做了什么

| 动作 | 实现 | 需要管理员吗 |
| --- | --- | --- |
| 全屏遮罩（多显示器全覆盖、不进 Alt+Tab、关不掉） | 每个屏幕一个无边框置顶窗口 | 不需要 |
| 键盘失效、鼠标点击失效、鼠标锁在左上角 | 低级键盘/鼠标钩子（`WH_KEYBOARD_LL` / `WH_MOUSE_LL`），只放过解锁组合键 | 不需要 |
| 通知区被遮住（任务栏、开始菜单点不到） | 遮罩置顶盖住 | 不需要 |
| 关掉显示器但系统继续跑 | `WM_SYSCOMMAND + SC_MONITORPOWER` | 不需要 |
| 阻止自动睡眠/休眠 | `SetThreadExecutionState` 每 30 秒续一次 | 不需要 |
| 电源键 = 不操作、合盖 = 不操作、待机/休眠超时 = 从不 | `powercfg` 改当前用户当前电源方案 | 通常不需要（本机实测普通权限可写；被组策略锁死的机器要） |
| 开始菜单里的「关机 / 重启 / 睡眠」变灰 | `...\Policies\Explorer\NoClose=1` | **需要**（Win10/11 把 Policies 键设成普通用户不可写） |
| 锁定期间任何程序发起的关机/重启被拒 | 遮罩窗口拒绝 `WM_QUERYENDSESSION` | 不需要 |

也就是说：普通双击就能锁上，而且「按电源键」「点关机」都关不掉；想让开始菜单里的关机项直接变灰，再右键以管理员身份运行。

## 说清楚它做不到什么

这不是虚拟机级别的安全隔离，别指望它防住专业的：

- **`Ctrl+Alt+Del` 拦不住**（Windows 的安全注意序列，任何用户态程序都拦不住），对方从这里可以调出任务管理器把 NoShut 结束掉。结束之后遮罩和钩子会随之消失，但电源策略可能还留着 —— 所以托盘菜单里保留了「退出」并会自动还原电源设置；被强杀的话跑一下 `NoShut.exe --unlock` 就恢复了。
- **长按电源键 5 秒硬断电拦不住**，拔电源、拔电池也拦不住。软件层面没有任何办法阻止硬件断电。
- 锁定期间有人点关机，Windows 会弹一个「此应用正在阻止关机」的提示（在遮罩底下看不见），点不到就等于关不了；但对方如果是管理员，用命令行 `shutdown /p`（强制、不问应用）仍然能立刻关机。
- 锁机期间**不影响**正在跑的后台程序：下载、编译、训练、远程桌面服务都照常。

## 命令行

```
NoShut.exe            启动托盘（不锁定）
NoShut.exe --lock     启动并立即锁定
NoShut.exe --unlock   解除锁定并还原电源设置（应急用，不需要界面）
NoShut.exe --selftest 自检：把环境信息写到 %TEMP%\noshut-selftest.log
```

外部脚本要控制已经在跑的实例，往 `%TEMP%\noshut.cmd` 写 `lock` / `unlock` / `exit` 即可（程序每 0.7 秒取一次并删除文件）。

## 配置文件 `config.ini`

```ini
hotkey=Ctrl+Alt+Shift+L        ; Ctrl / Alt / Shift / Win + 任意键
blockPowerButton=1             ; 禁用电源键、合盖休眠
hideShutdownMenu=1             ; 隐藏开始菜单关机项
turnOffDisplay=1               ; 锁定后关屏
turnOffDisplayAfter=20         ; 多少秒后关屏，0 = 不关
autoUnlockMinutes=0            ; 多少分钟后自动解锁，0 = 不自动
```

## 自己编译

```powershell
# 方式一：Windows 自带编译器，零依赖
.\build.ps1

# 方式二：装了 .NET SDK
dotnet build NoShut.csproj -c Release
```

推送到 `main` 分支会触发 GitHub Actions，自动编译并把 `NoShut.exe` 发到 Release。

## 许可

MIT，见 [LICENSE](LICENSE)。
