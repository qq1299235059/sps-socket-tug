# SPS Socket Tug · QuickStart 样例

> 目标：**拖入预制件 → 填 3 个框 → 直接上传 Avatar**。
> 本样例只包含一个挂好推荐默认参数的配置物体，不包含任何模型、材质或动画，不会改动你的 Avatar。

---

## 1. 这个包是做什么的？

当 VRChat 里的 VRCFury **SPS Socket** 被 Plug 拔出时，插件会让 Socket 周围的皮肤像被“粘住”一样被带出一段平滑漏斗；
超过阈值后“啵”地崩开并带一点软肉回弹。所有变形都由 NDMF 在**上传时**生成，原始 FBX / 材质 / FX 控制器一个字节都不会被改动，
上传完成后也不会在 Avatar 上残留任何运行时脚本。

---

## 2. 两种使用方式（任选其一）

### 方式 A：使用本目录的预制件（推荐新手）

1. 把 `SpsSocketTug_QuickStart.prefab` 拖进 Hierarchy，放到 Avatar 根节点下；
2. 选中它，在 Inspector 中把 **SPS 插槽** 拖到你的 VRCFury SPS Socket 物体；
3. 点击 **自动找 Body**，并拖入沿模型 UV0 绘制的黑白灰度（或 RGBA）遮罩贴图（可点击 **绘制规范...** 查看标准）；
4. 顶部状态灯显示「已就绪」即可上传。

### 方式 B：直接挂在现有 SPS Socket 物体上（推荐老手）

1. 选中 Avatar 上已有的 **VRCFury SPS Socket** 物体；
2. 菜单 **GameObject ▸ SPS Socket Tug ▸ 添加 SPS Socket Tug 组件**；
3. Inspector 中点击 **自动填充插槽与网格**；
4. 拖入拉扯区域遮罩贴图，确认「已就绪」后直接上传。

---

## 3. Inspector 四大页签速览

| 页签 | 作用 |
| :--- | :--- |
| **基础设置** | 绑定 SPS 插槽 / 皮肤网格 / 拉扯遮罩、快捷手感预设、Scene 实时预览（热力图 / 变形线框 / 细分网格 / 距离标尺）。 |
| **拉扯手感** | 拔出阶段示意图、最大拉长距离 / 起拉位置 / 激活深度 / 集中度、跟随拉扯的形态键（支持触发~满值距离区间）与速度回弹。 |
| **菜单与适配** | 游戏内总开关（1 bit）、Plug 粗细适配轮盘（8 bits，实时控制口径形态键与拉扯幅度）、Modular Avatar 菜单无缝安装目标。 |
| **变形模式** | 在自动选择 / 形态键变形 / GPU 实时细分（支持 lilToon & Poiyomi 同源细分）/ 动骨物理回弹之间切换，及遮罩通道格式。 |

---

## 4. 遮罩绘制规范（`Tools ▸ SPS Socket Tug ▸ 遮罩绘制规范...`）

推荐使用 **黑白灰度图（单通道）**，在 PS / Substance Painter / Blender 中沿角色主贴图 UV0 直接绘制：

- **纯黑 (0%)**：完全静止不动，周围无关区域务必保持纯黑；
- **柔和灰 (1~99%)**：柔边笔刷羽化过渡带，决定拉扯弧度与自动细分加密区域；
- **纯白 (100%)**：入口核心区域，按最大拉长距离完整跟随；
- **导入设置**：512×512 或 1024×1024 PNG，关闭 sRGB、关闭 Mipmap、无压缩（Inspector 支持一键优化）。

---

## 5. 常见问题

**Q：顶部红了“未找到 VRCFury SPS Socket”？**
A：确认目标物体的父级（或它自己）挂有 VRCFury 的 SPS Socket；也可以点横幅里的 **选择已有 Socket ▾**，从当前 Avatar 的所有 Socket 中挑一个。

**Q：网格没有开启 Read/Write？**
A：选中 Body 的 FBX，在 Model 导入设置勾选 **Read/Write Enabled**，或在 Inspector 里点 **修复网格 Read/Write** 一键修改。

**Q：遮罩有黑边 / 色块？**
A：点击 **优化源贴图导入设置**（关闭 sRGB、压缩与 Mipmap）。烘焙器生成的贴图已经自动使用这套设置。

**Q：上传后没有任何效果？**
A：确认组件所在物体没有被禁用；确认 Avatar 使用的 FX 层没有被其他插件覆盖；并且上传时 NDMF 已成功执行（Console 里无红色报错）。
本插件是**构建期**工具：它不产生运行时脚本，所有网格/材质/动画都在 NDMF 构建时生成。因此它是否在 Play Mode 里生效，取决于 NDMF 的 **Apply on Play**（NDMF 菜单里默认开启）——开启时进入 Play Mode 会跑一遍同样的构建流程，可直接看到效果；关闭时必须在 VRChat SDK 的 Build & Test / Upload 流程中才会生成。

---

## 6. 相关文件

- 组件源码：`Packages/com.vrc.sps-socket-tug/Runtime/Components/SpsSocketTugComponent.cs`
- 遮罩绘制规范：`Packages/com.vrc.sps-socket-tug/Editor/UI/SpsMaskGuideWindow.cs`
- 详细技术规范：包内 `Documentation~`（若已提供）
