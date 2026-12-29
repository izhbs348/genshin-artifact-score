# 免责声明 / Disclaimer

最后更新：2026-12-28

> 使用、下载、构建或分发本软件（“原神圣遗物评分助手”，下称“本软件”）即表示你已阅读、理解并同意以下全部内容。如果你不同意，请勿使用或分发本软件。

## 1. 非官方声明

- 本软件是**非官方、个人学习与游戏辅助工具**，与米哈游 / HoYoverse（“miHoYo”）及其关联公司**没有任何关联、合作、赞助或认可关系**。
- “原神”、游戏界面、角色、圣遗物、图标及其它游戏内容/素材的相关权利归 miHoYo 所有。本仓库中的游戏截图仅用于说明本软件的显示效果、OCR 与布局验证及演示；相关版权归原权利人所有。
- 本软件不是游戏外挂或作弊器，也不提供任何游戏内数值修改、账号代练、抽卡预测等功能。自 v1.2.3 起提供一个**默认关闭的可选功能**：分数达到用户自设阈值时，自动点击游戏内官方的「锁定 / 收藏」按钮（详见第 2 节）。

## 2. 工作原理与风险提示

- 本软件通过 Windows GDI 捕获屏幕像素，调用 Windows 内置 `Windows.Media.Ocr` 在**本机离线**识别界面文字，按用户设置的词条权重计算分数，并绘制一个透明、置顶、点击穿透的悬浮评分卡。
- 默认只读：本软件**不**读写游戏内存、不修改游戏文件或注册表、不注入 DLL/进程、不安装键盘鼠标钩子、**不**联网、不上传截图、不收集账号信息。
- **可选自动锁定 / 收藏（v1.2.3 新增；v1.2.4 起仅背包详情页执行；默认关闭）**：只有用户在设置中明确启用并保存后，程序才会在命中自设阈值时短移系统鼠标并向游戏内「锁定 / 收藏」按钮发送左键点击；v1.2.4 起只在背包圣遗物详情页执行，角色页自动点击暂停；每次点击前读取图标状态，已激活不点，最多重试 2 次，完成后恢复鼠标位置。该功能需要本工具与游戏同权限，属于自动化输入，可能违反游戏用户协议并带来账号风险；不启用时程序不发送任何输入。请自行评估是否启用。
- **但是：在游戏中使用任何第三方工具（包括屏幕读取/叠加类工具）都可能违反游戏用户协议，并可能导致账号处罚、封禁等后果。** 本软件不对账号安全作任何保证；是否使用、如何使用以及由此产生的一切后果，均由使用者自行判断并承担。
- 请遵守所在地区法律法规及游戏用户协议。请勿将本软件用于商业代练、账号交易、破坏游戏公平性或任何违法用途。

## 3. 评分仅供参考

- 默认双暴公式（每 0.1% 暴击率 0.2 分、每 0.1% 暴击伤害 0.1 分）仅是根据常见圣遗物评分习惯设置的**示例默认值**，不代表游戏官方评价，也不代表角色实际收益。
- 所有 10 项词条权重均可由用户自行修改；不同角色、配队、武器、圣遗物套装下，词条真实价值差异很大。评分结果仅供娱乐与辅助参考，使用者应自行判断圣遗物优劣。
- OCR 可能因分辨率、HDR、画面滤镜、字体/UI 改动、遮挡、动画等出现漏识别或误识别；请结合游戏内实际数值核对。开发者不保证识别结果 100% 准确。

## 4. 无担保与责任限制

- 本软件按 **MIT License** 以“现状（AS IS）”提供，不附带任何明示或默示的担保，包括但不限于适销性、特定用途适用性、不侵权、无错误、不中断或与特定游戏版本兼容。
- 在适用法律允许的最大范围内，作者/贡献者对因使用、无法使用、误用本软件，或因依赖其评分/识别结果而产生的任何直接、间接、附带、特殊、惩罚性或后果性损失（包括但不限于账号处罚、数据丢失、设备损害、利润损失）**不承担任何责任**。
- 本软件可能随时更新、变更功能或停止维护；不承诺对任何特定游戏版本、界面布局、操作系统版本或硬件环境持续兼容。

## 5. 第三方组件与素材

- Windows OCR、.NET、WinForms、Windows 字体（Microsoft YaHei UI、Noto Sans SC、Noto Serif SC、Bahnschrift 等）归各自权利人所有，遵循其许可条款。
- 参考截图由项目作者采集/提供；公开仓库中的游戏截图与样例已对游戏 UID 做模糊处理，仅用于展示与测试。
- 本软件不包含任何第三方 OCR 模型、抽卡数据、账号数据或游戏内资源文件。

## 6. 完整许可

本软件的代码以 **MIT License** 发布，详见 [LICENSE](LICENSE)。MIT 许可中的免责条款适用于本软件；本文件中的额外风险提示不改变 MIT 许可授予的权利，但使用本软件即视为你理解并接受上述第三方工具合规风险由使用者自行承担。

---

# English Summary

This is an **unofficial, personal, fan-made screen-reading aid**, not affiliated with, endorsed by, or sponsored by miHoYo/HoYoverse. It reads on-screen pixels locally with Windows OCR, computes user-configurable artifact scores, and displays a click-through overlay. It does **not** modify game memory/files, inject code, or access the network. Since v1.2.3 there is an **opt-in, default-off auto lock/favorite** feature that, when explicitly enabled and a user-set score threshold is met, briefly moves the mouse and left-clicks the in-game lock/favorite icon after reading its current state; it sends input only when enabled and requires matching privilege level. Automated input may violate game terms and carries account risk; do not enable it unless you accept that risk.

However, **using any third-party tool in a game may violate its terms and may put your account at risk**. You are solely responsible for deciding whether to use it and for complying with applicable laws and game terms. Scores are for reference only and may be inaccurate. The software is provided “AS IS” under the MIT License, without warranty of any kind; the authors are not liable for any loss or damage arising from its use. See [LICENSE](LICENSE).
