# 扩展模式与虚拟显示器

镜像主屏无需虚拟显示器驱动。扩展模式可以选用现有副屏。如果电脑只有一块屏幕，可以按以下步骤新建虚拟屏。

## 为什么需要驱动

Windows 的桌面只能铺在真实或虚拟的显示设备上。PadScreen 将选定屏幕的画面传到平板或手机。要保留独立桌面，可以先创建虚拟屏。

PadScreen 使用 [ParsecVDisplay](https://github.com/nomi-san/parsec-vdd) 管理虚拟屏。第三方工具和驱动的来源见[第三方说明](third-party.md)。

## 安装步骤

1. Windows 端 PadScreen → “扩展模式”卡片 → **安装虚拟显示器**（驱动 setup 已内置在安装包的 `vdd/` 目录，不会联网下载）。
2. 程序请求管理员权限，直接静默安装包内官方 setup。
3. 安装完成后回到 PadScreen → **刷新列表** → **添加虚拟屏**。
4. Windows 设置 → 系统 → 显示：
   - 选择“**扩展这些显示器**”；
   - 点“标识”，把虚拟屏拖到主屏的左边或右边（和平板/手机的物理位置一致最好）。
5. PadScreen 的“显示器”下拉框选带“**虚拟**”标记的那块；
   “模式”选“**扩展 · 虚拟显示器**”。

## 常见问题

- **安装后没有 vdd.exe**：打开开始菜单的 ParsecVDisplay，点 `Add display`，再回 PadScreen 点“刷新列表”。
- **虚拟屏是黑的**：在 Windows 显示设置里确认虚拟屏处于“扩展”而不是“已断开”；把窗口拖到虚拟屏方向。
- **重启后虚拟屏不见了**：重新打开 ParsecVDisplay 点 `Add display`；或在 PadScreen 点“添加虚拟屏”。
- **想卸载**：Windows 设备管理器 → 显示适配器 → Parsec Virtual Display Adapter → 卸载设备；再用 ParsecVDisplay 卸载驱动。
- **安装包安全吗**：`vdd/ParsecVDisplay-setup.exe` 为官方 Release 原包，未修改；`tools/vdd/README.txt` 记录来源与许可。

## 手动安装

如果自动脚本失败：

1. 打开 <https://github.com/nomi-san/parsec-vdd/releases>。
2. 下载 `ParsecVDisplay-*-setup.exe`。
3. 右键以管理员身份运行，按向导安装。
4. 打开 ParsecVDisplay → `Add display`。
5. 回 PadScreen 点“刷新列表”。

> 虚拟显示器驱动属于第三方软件，安装/卸载风险由用户自行承担；PadScreen 与 Parsec 无隶属关系。
