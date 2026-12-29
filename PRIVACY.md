# 隐私说明 / Privacy

最后更新：2026-12-28

## 本软件如何处理数据

| 项目 | 说明 |
|---|---|
| 屏幕读取 | 仅通过 Windows GDI 读取游戏所在显示器的屏幕像素，用于本地识别与评分。 |
| OCR | 使用 Windows 自带 `Windows.Media.Ocr`（简体中文）在本机识别；不调用云 OCR，不上传图片。 |
| 网络 | 本软件不进行任何网络请求，不包含遥测、统计、广告、自动更新或模型下载。 |
| 游戏数据 | 不读取游戏内存、文件、账号凭据、登录令牌或组队/聊天信息；不修改游戏文件或注册表。 |
| 输入 | 不安装键鼠钩子。默认不发送任何输入；**可选自动锁定/收藏（v1.2.3 新增；v1.2.4 起仅背包详情页执行；默认关闭）**：仅当用户在设置中启用并保存后，命中自设阈值时短移系统鼠标并左键点击游戏内锁定/收藏图标；v1.2.4 起只在背包圣遗物详情页执行，角色页自动点击暂停；点击前读图标状态、已激活不点、最多 2 次尝试，完成后恢复鼠标位置。 |
| 本地设置 | `%LOCALAPPDATA%\GenshinArtifactScore\settings.json`（或不可写时 exe 同目录/当前目录的 `data\settings.json`）：保存 10 项权重、明细开关、数字颜色区间/色值、自动锁定/收藏的两个开关与独立阈值（v1.2.4 默认权重与默认区间见 README；已有设置不被覆盖）。 |
| 本地日志 | `...\logs\app.log`：记录启动/退出、识别到的词条数值、耗时、窗口位置、识别模式与错误；用于排查问题。日志不包含账号密码或令牌。 |
| 截图 | 正常运行时不保存截图。仅当用户显式使用 `--grab-screen` 或演示模式 `--capture` 时，保存用户指定路径的本地 PNG。 |

## 会发送到网络的数据

**无。** 正常运行时不会向任何服务器发送数据；不使用在线 OCR、不下载更新、不采集使用统计。

你通过 GitHub Issues 等方式反馈问题时，所提交的日志/截图由 GitHub 托管，受 GitHub 隐私政策约束；请自行决定是否提供，并遮挡 UID、账号名、好友名等个人信息。本仓库的公开截图已对 UID 做模糊处理。

## 数据删除

- 删除 `settings.json` 可重置权重、明细/颜色与自动操作开关（自动操作恢复默认关闭）；
- 删除 `logs\app.log` 可清除本地日志；
- 卸载：删除解压目录及 `%LOCALAPPDATA%\GenshinArtifactScore\`（若存在）即可；本软件不写注册表、不安装服务/驱动。

## 儿童与敏感信息

本软件不面向儿童，不主动收集任何个人信息。请勿在公开 Issue 中上传包含 UID、账号、好友列表或聊天内容的截图。

---

# English Summary

The app performs screen capture and OCR **entirely locally** using Windows OCR. It makes no network requests, has no telemetry, does not read or modify game memory/files, does not collect account credentials, and does not use input hooks. Input is not simulated by default; the **opt-in, default-off auto lock/favorite** feature (v1.2.3) left-clicks only the in-game lock/favorite icon after reading its state when a user-set score threshold is met, and restores the mouse afterwards. Settings (including auto-action switches/thresholds) and diagnostic logs are stored locally under `%LOCALAPPDATA%\GenshinArtifactScore\` (or a portable `data\` fallback). Screenshots are only saved when you explicitly request it via CLI/demo capture. Public repository screenshots have game UIDs blurred.
