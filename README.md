# SPS Socket Tug

面向 VRChat Avatar（NDMF + VRCFury + Modular Avatar）的非破坏性 **SPS Socket 拔出牵引变形插件**。

当 Plug 从 VRCFury SPS Socket 拔出时，周围皮肤会按遮罩平滑带出并随距离联动指定形态键，超过脱钩极限后自然弹回并附带果冻过冲；全部改动均在 NDMF 上传构建期非破坏性生成，绝不修改原始 FBX 或残留非白名单脚本。

> 完整架构说明、参数指南与故障排查请参阅包内文档：[`Packages/com.vrc.sps-socket-tug/README.md`](Packages/com.vrc.sps-socket-tug/README.md)，变更记录请参阅 [`CHANGELOG.md`](Packages/com.vrc.sps-socket-tug/CHANGELOG.md)。

---

## 通过 VPM (VRChat Creator Companion) 安装

本插件已收录至统一 VPM 订阅源 **[Hajimi VRC Packages](https://github.com/qq1299235059/hajimi_vrc_package)**：

- **VPM 订阅页（一键添加到 VCC）**：https://qq1299235059.github.io/hajimi_vrc_package/
- **VPM 订阅源 JSON URL**：
  ```
  https://qq1299235059.github.io/hajimi_vrc_package/index.json
  ```
- **VCC 快捷添加链接**：
  `vcc://vpm/addRepo?url=https%3A%2F%2Fqq1299235059.github.io%2Fhajimi_vrc_package%2Findex.json`

### 前置依赖
- Unity 2022.3 + VRChat SDK - Avatars `>= 3.7.0`
- NDMF (`nadena.dev.ndmf`) `>= 1.5.0`
- VRCFury (`com.vrcfury.vrcfury`) `>= 1.0.0`（提供 SPS Socket 深度/速度参数注入）
- Modular Avatar（可选；检测到时直接调用公开 API 无缝挂入 MA 菜单系统）

---

## 核心特性

- **四语言现代化 UI Toolkit Inspector（中 / 日 / 英 / 韩）**：四大清晰页签（`基础设置` / `牵引设置` / `菜单与适配` / `变形模式`），带 Painter2D 拔出阶段示意图、牵引/回弹双曲线图、可搜索形态键选择器、全模块可折叠卡片与非破坏性 Scene 实时预览。
- **三种变形引擎自由选择**：
  - **形态键变形**：零材质改动，100% 兼容所有第三方/加密着色器；
  - **GPU 实时细分**：DX11 硬件过渡带动态细分，**同源适配 lilToon 与 Poiyomi（9.x / 10.x 解锁版 & Thry 锁定版）**，光照/MatCap/描边/阴影 100% 一致；支持 Inspector 一键清理着色器缓存；
  - **动骨物理回弹**：程序化骨骼 + `VRCPhysBone` 真实物理晃动与可选四向斜拔倾斜。
- **精细手感与 WD-Off 安全**：支持内部抽拔强粘连 + 向内推回缓动、中速越过脱钩极限零滞涩瞬切回弹、保留模型原始平滑法线，并自动检测 Avatar 现有 FX 控制器以适配 WD-On / WD-Off。
- **游戏内菜单控制（四语言本地化 + 扁平矢量图标）**：
  - 总开关（1 bit Bool）、仅在 SPS 吸附时生效的半径调节轮盘（8 bits Float）、手动摆拍牵引轮盘（8 bits Float）+ 0-bit 本地一键复位按钮；
  - 自动适配 Modular Avatar（或回退 VRCFury 菜单），菜单标签随编辑器当前语言自动本地化。
- **`.spstug` 便携式预设导出 / 导入** & **编辑期提前预细分网格**（支持一键还原）。

### 推荐 `.gitignore` 条目（使用 GPU 细分路径时）

```gitignore
Assets/Generated/SpsSocketTugCache/
Assets/Generated/SpsSocketTugCache.meta
```

---

## 许可协议

[MIT License](./LICENSE)
