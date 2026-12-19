# 进度和待办

设计见 `design.md`。

## 现在

原生面板做完了，界面是接近 macOS 的风格，用户看过、确认了效果。已经接用户的真实 HA 核对过：
- 主界面：环境胶囊、各类磁贴、设备卡；
- 「更多设备」：按设备分组，带星标；
- 详情页。

开机启动 2026-10-18 在用户电脑上重启实测过：开机后自动启动，设置也读到了（用户把 v0.1.0 x64 装在 `%LOCALAPPDATA%\Programs\HaTray`）。之前「开了却没启动」不是程序的问题：那时的程序是从 Claude 桌面版里启动的，Claude 是 MSIX 打包应用，从它里面开的进程写 HKCU 和 `%LOCALAPPDATA%` 都被重定向进 Claude 的包里，真实注册表里没有这个值。所以从 Claude 里启动的调试版测不了开机启动，设置也和用户自己开的程序是两份。

## 待做

- Windows 提醒：事件、枚举、二值和数值订阅已实现，见 `design.md` 第 11 节。仍需普通用户权限验证通知注册、通知中心、移除和冷启动点击；不做跨来源合并。
- 用户实际操作一遍：开关、滑条、±、弹出菜单、星标放到主界面、Esc 返回。
- `design.md` 4.1 表里有的类型还没用真设备试过：窗帘、门锁、播放器、扫地机、热水器、警报。演示数据里有样例。
- 传感器 24 小时曲线（`design.md` 4.1 sensor 一行，第二期）。
- 已发布 v0.1.0（2026-10-18）：https://github.com/RomeliFeng/ha-tray/releases/tag/v0.1.0，x64 和 ARM64 两个 zip。ARM64 包没在实机上试过。
- v0.2.0（2026-10-25）：提醒、关于窗口、512px PNG 图标。
- v1.0.0（2026-12-19）：修复重连循环异常终止、退出卡死与已卸载集成图标报错，增加 WebSocket 心跳与断线立即重试；WinUI 3 亚克力托盘右键菜单；统一单窗口设置（合并通用、连接、通知、关于，同步暗色标题栏）；新增编译期 UI 检查。
- 发版步骤：`dotnet publish src\HaTray -c Release -p:Platform=x64 -r win-x64 --self-contained false -p:DebugType=none -p:DebugSymbols=false -o dist\build-win-x64`（ARM64 同理），实测能启动，扫一遍发布文件里的个人资料，打成「HaTray 文件夹 + LICENSE」的 zip。`DebugType=none` 不能省：调试信息会把本机路径写进 exe。每次推送、发布前都先跑 `tools\check-privacy.ps1`，并先问用户。
