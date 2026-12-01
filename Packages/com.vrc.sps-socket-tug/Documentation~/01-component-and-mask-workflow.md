# 01. 组件、Inspector 与遮罩工作流

> **状态：组件、自定义 Inspector、编辑期预览、遮罩烘焙器均已实现。**
> 本文讲清「怎么挂 / 面板上每个按钮做什么 / 遮罩到底怎么被解释 / 烘焙器怎么用」。

---

## 1. 三种挂载方式

| 方式 | 操作 | 适合 |
| :--- | :--- | :--- |
| **菜单添加** | 选中 VRCFury `SPS Socket` 物体 → `GameObject ▸ SPS Socket Tug ▸ Add to Selection (添加组件)` | 已有 Socket 的老手 |
| **脚手架** | 选中 `Body` 网格 → `GameObject ▸ SPS Socket Tug ▸ Setup on Selected Body` | 还没有 Socket、想一键起个骨架 |
| **手动** | `Add Component` → `SPS Socket Tug` | 想自己控制 |

- 菜单添加会顺带解析真正的 Socket 并写进 `targetSpsSocket`，再跑一次 `SpsTugUiUtil.AutoWire`
  自动补 `targetMesh`；全部走 `Undo`。
- 脚手架会在 `Body` 前方 0.02m 建一个 `SPS Socket (Tug)`（调用 `FuryComponents.CreateSocket`），
  并在其下挂好组件、填好两个槽。Socket 位置/朝向仍需按角色微调。
- `Reset()` 只做两件事：把 `targetSpsSocket` 填自身；在根节点下找名为 `Body` 的
  `SkinnedMeshRenderer` 填进 `targetMesh`。

一个物体只能挂一个组件（`[DisallowMultipleComponent]`）；一个组件只服务一个 Socket。

---

## 2. Inspector 面板

### 2.1 顶部诊断横幅

实时检查并给四色提示，能修的都给按钮：

| 情况 | 横幅 | 一键修复按钮 |
| :--- | :--- | :--- |
| 找不到可编辑组件 | 黄色 | — |
| 缺 Socket | 红/黄 | `选择已有 Socket ▾`（枚举当前 Avatar 下所有 VRCFury SPS Socket） |
| 缺 Target Mesh | 黄 | `自动定位 Body`（优先按名称，兜底按三角形数量） |
| 缺遮罩 | 黄 | `一键烘焙初始遮罩...`（打开烘焙器） |
| 遮罩导入设置不理想（sRGB / 压缩 / Mipmap） | 蓝 | `优化源贴图导入设置`（三个开关一次关掉） |
| 网格未开 Read/Write | 黄 | `修复网格 Read/Write`（改 FBX 的 Model 导入设置并重导） |
| 全部就绪 | 绿 | `✔ 已就绪 | 预计后端：…` |

「预计后端」是 `DescribeBackend(component)` 的结果，用来提前告诉你 Auto 会走哪条路。

### 2.2 基础三要素

`① SPS Socket`、`② Target Mesh`、`③ Stretch Mask` 三个槽，外加
`Auto-fill from this object（自动填充）`（等价于 `Reset()` 的智能填充）。
多选时支持批量编辑（不同组件后端不一致会提示）。

### 2.3 编辑期预览（`SpsTugScenePreview`）

- `Preview Stretch` 滑条：在 Scene 视图用**线框叠加**演示当前
  `maxPullDistance` / `falloffPower` / `rimPinchStrength` 下的漏斗形状；
- `Show Mask Heatmap`：红 = Pull、绿 = Pinch（唇缘圈）、蓝 = Tess（细分边界）；
- `显示拉伸变形线框`：按当前参数绘制变形后的线框。

**不改网格、不进磁盘**；Play Mode 下不生成预览（面板会显示「Play Mode 下不生成编辑期预览」）。
它只是「看一眼形状」，真正的形变仍要构建/进 Play Mode。

### 2.4 高级折叠面板（默认折叠）

与源码序列化分组一一对应：实现后端 / 目标跟踪模式 / 网格隔离策略 / 遮罩通道模式 →
几何与唇缘 → 动力学与回弹 → 细分与 Pass 同步 → 路径 C PhysBone。
路径 C 面板会额外提示「以下参数仅在实现后端为路径 C 时生效」。

---

## 3. 遮罩语义

### 3.1 两种通道模式（`SpsTugMask.Load`）

| 通道 | `SingleChannelAutoDerive`（默认） | `FourChannelRGBA` |
| :--- | :--- | :--- |
| **R** | `Pull = gray` | `Pull = R` |
| **G** | `Pinch = smoothstep(0.72, 0.98, gray)` | `Pinch = G` |
| **B** | `Tess = smoothstep(0.005, 0.25, gray)` | `Tess = B` |
| **A** | `Stiffness = 0.5` | `Stiffness = A` |

四个通道的实际作用：

| 通道 | 作用 | 谁在用 |
| :--- | :--- | :--- |
| `Pull` | 轴向牵引权重（`pow(smoothstep, exponent)`） | 三路都用（B 烘焙 / A 着色器 / C 权重剥离） |
| `Pinch` | 唇缘径向收束权重 | 路径 A、B |
| `Tess` | 细分范围（路径 A 的 Hull 因子 / 路径 B 的三角形分类阈值 0.01 / 路径 A 的切分范围） | 路径 A、B |
| `Stiffness` | 衰减指数调制 `falloffPower * lerp(0.65, 2.2, stiffness)` | 路径 A、B |

### 3.2 两个判定（别再混淆）

| 判定 | 依据 | 用途 |
| :--- | :--- | :--- |
| `HasActiveArea` | **R 或 G 或 B** 任一 > 0.001 | 判断「这张遮罩是不是全黑」；全黑 → 警告「将不会产生任何变形」 |
| `HasPullArea` | **R 或 G** 任一 > 0.001 | 判断「会不会真的动」；只有 B → 警告「只绘制了 B（细分缓冲）通道…实际不会产生任何形变」 |

也就是说：

- 只画 R/G（没画 B）→ **有效**，正常形变（细分缓冲带为空，只是细分/收口少一点）；
- 只画 B（没画 R/G）→ **不会形变**，会收到专门警告；
- 全黑 → 「遮罩全黑」警告。

### 3.3 单通道模式怎么画（新手）

1. 白 = 动，黑 = 不动；
2. 洞口中心最白（1.0），向外平滑过渡到 0；
3. 想要唇缘收口，最内圈必须画到 0.72 以上（低于 0.72 处 `Pinch` 恒为 0）。

### 3.4 四通道模式怎么画（进阶）

- **R**：主形变区（从洞口向外衰减的圆斑）；
- **G**：仅洞口最内圈，控制贴住 Plug 的范围；
- **B**：比 R 略大一圈的缓冲带（路径 A 用它切分、路径 B 用它选三角形），**建议略大于 R/G**；
- **A**：0.5 附近最稳（<0.3 更平缓摊开，>0.8 更集中在洞口）。

### 3.5 贴图导入设置

| 设置 | 要求 | 原因 |
| :--- | :--- | :--- |
| `Read/Write Enabled` | **不需要**（遮罩） | 解码走 `Graphics.Blit` + `ReadPixels` |
| sRGB | 无所谓 | 若勾了，会把线性值转回作者绘制值 |
| 压缩 | 建议 `None`（烘焙器就是这么设的） | DXT/BC 色块会被当成权重跳变 |
| Mipmap | 建议关闭 | CPU 采样不用 mipmap，白占内存 |
| Wrap | 建议 `Clamp` | 采样本身 `Clamp01` |

> 网格（不是遮罩）**必须** Read/Write Enabled。

### 3.6 UV 语义

遮罩在目标网格**第 0 套 UV（`mesh.uv`）**上采样：

- 无 UV0 → 烘焙器把 UV 当 `(0,0)`（等于全部同权重）；校验器会直接报错拦下；
- 几何靠近洞口但 UV 在别处 → 不会被拉动；
- UV 在遮罩区但几何在别处 → 会被一起拉动（UV 空间遮罩的固有语义）。

---

## 4. 遮罩烘焙器（`Tools ▸ SPS Socket Tug ▸ Mask Baker (遮罩烘焙器)...`）

打开方式二选一：菜单，或 Inspector 横幅里的 `一键烘焙初始遮罩...`。

**原理**

1. 以 Socket 原点 + 外法线为轴，按「柱面距离」算初始权重（内圈强、外圈弱）；
2. 从洞口最近的一圈顶点出发，沿网格**拓扑边**做 BFS 泛洪——只涂与洞口**拓扑连通**的皮肤，
   因此大腿内侧、闭合嘴唇、衣服内衬这些「距离很近但不相连」的部位不会被误涂；
3. 光栅化到 512 或 1024 的 RGBA 贴图，并做 **4~8 像素边缘膨胀**（防 Mipmap/双线性黑边）；
4. `EncodeToPNG` 保存到 `Assets/SpsTugMasks/<Avatar>_<Socket>_Mask.png`，
   导入设置自动改为：关 sRGB、`Uncompressed`、关 Mipmap；
5. 自动填进组件的 `stretchMask`。

**默认参数**

| 参数 | 默认 | 含义 |
| :--- | :--- | :--- |
| Inner Rim Radius | 0.008m | 洞口唇缘半径（G 通道最强的位置） |
| Outer Influence Radius | 0.045m | 最大带动范围（R 衰减到 0 的位置） |
| Axial Depth Clip | 0.035m | 纵向截断厚度，防止穿透到身体另一侧 |
| Normal Facing | 110° | 排除背向洞口法线的面 |
| Texture Size | 512 / 1024 | 输出分辨率 |

烘焙结果是**四通道**贴图；组件若仍处于单通道模式，只会读它的 R 通道（也能用，但浪费 G/B/A）。
想要精细控制就把 `maskChannelMode` 切到 `FourChannelRGBA`。

---

## 5. 参数速查（完整表见包内 README §5）

| 先调这些 | 默认 | 直觉 |
| :--- | :--- | :--- |
| `maxPullDistance` | 0.045 | 能拉多长（0.02 含蓄 / 0.06 明显） |
| `falloffPower` | 1.65 | 大 → 只在洞口深凹；小 → 带大片皮肤 |
| `rimPinchStrength` | 0.85 | 是否裹住 Plug |
| `snapBackDuration` | 0.12 | 崩开回弹速度 |
| `snapOvershootBounce` | 0.35 | 回弹过冲幅度 |
| `buildTimeSubdivLevels` | **0** | 路径 B 下开 1 就能改善轮廓；2 更快但顶点 ×16 |

单位是**模型局部单位**（缩放为 1 时≈米）。改完需重新构建（形变是构建期烘焙/装配的）。

---

## 6. 校验器消息对照

| 级别 | 消息片段 | 处理 |
| :--- | :--- | :--- |
| 错误 | `未指定目标网格 / 未指定拉伸遮罩 / 未找到 VRCFury SPS Socket` | 补槽位 |
| 错误 | `没有开启 Read/Write Enabled` | 勾 FBX Model → Read/Write |
| 错误 | `缺少 UV0` | 建模端展 UV 重导 |
| 错误 | `没有任何 Submesh` / `没有网格` | 检查渲染器 |
| 警告 | `目标渲染器没有任何材质` | 多半挂错物体 |
| 警告 | `目标网格与组件不在同一个 Avatar 根节点下` | 挂回同一根 |
| 警告 | `Socket 类型为 Ring / RingOneWay` | 反方向拔出不会带动网格（本工具只处理 +Z） |
| 警告 | `Add Light = None` | Socket 形变被关闭，不会产生测量数据 |
| 警告 | `遮罩贴图勾选了 sRGB` | 四通道模式下提示；构建时仍会自动还原 |
| 警告 | `遮罩贴图使用了压缩格式（DXT/BC）` | 改 `None` |
| 警告 | `最大拉出距离小于起始深度` | 几乎不会位移 |
| 警告 | `最大拉出距离 … 偏大` | >0.12，容易穿模 |
| 警告 | `遮罩「x」全黑…` / `只绘制了 B…` | 重画遮罩（见 §3.2） |
| 信息 | `已接入 Socket…后端：…遮罩：W×H` | 每个实例一行 |
| 信息 | `共形细分完成：层数 …顶点 A → B…` | 细分统计 |
