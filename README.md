# SPS Socket Tug

面向 VRChat Avatar（NDMF + VRCFury + Modular Avatar）的非破坏性 **SPS Socket 拔出拉扯变形插件**。

当 Plug 从 VRCFury SPS Socket 拔出时，周围皮肤会按遮罩平滑带出并随距离联动指定形态键，超过上限后自然弹回并附带果冻过冲；全部改动均在 NDMF 上传构建期非破坏性生成，绝不修改原始 FBX 或残留非白名单脚本。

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
- VRCFury（提供 SPS Socket 深度/速度参数注入）
- Modular Avatar（可选；检测到时自动无缝挂入 MA 菜单系统）

---

## 核心特性

- **现代化 UI Toolkit Inspector**：四大清晰页签（`基础设置` / `拉扯手感` / `菜单与适配` / `变形模式`），带 Painter2D 拔出阶段示意图、拉扯/回弹双曲线图、可搜索形态键选择器与非破坏性 Scene 实时预览。
- **三种变形引擎自由选择**：
  - **形态键变形**：零材质改动，100% 兼容所有第三方/加密着色器；
  - **GPU 实时细分**：DX11 硬件过渡带动态细分，**同源适配 lilToon 与 Poiyomi（9.x / 10.x 解锁版 & Thry 锁定版）**，光照/MatCap/描边/阴影 100% 一致；
  - **动骨物理回弹**：程序化骨骼 + `VRCPhysBone` 真实物理晃动与可选四向斜拔倾斜。
- **保留模型原始平滑法线**：绝不重算破坏二次元角色手工平滑面部法线。
- **形态键 / 动骨通用「提前预细分网格」**：编辑期一键按遮罩无裂缝预细分网格资产（保留全部原生形态键与蒙皮权重，支持一键还原），上传构建期零耗时。
- **游戏内总开关 + Plug 粗细适配轮盘 + MA 无缝菜单**：
  - 1 bit Bool 总开关随时停用并归零全部拉扯与联动形态键；
  - 8 bits Float 粗细适配轮盘（标准 `Override` 层 + 2D 粗细缩放），实时适配不同粗细的 Plug；
  - 自动适配 Modular Avatar（置于 `MA Menu Group` / `MA Menu Item` 下自动并入，或通过 `MA Menu Installer` 安装到指定子菜单）。
- **`.spstug` 便携式预设导出 / 导入**：将全部参数与无损 PNG 遮罩打包为单个 `.spstug` 文件，便于向他人分发模型预设。

---

## 许可协议

[MIT License](./LICENSE)
