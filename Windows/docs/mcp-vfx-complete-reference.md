# MCP VFX and automation complete reference / MCP 特效与自动化工具总手册

English: the exhaustive, source-derived reference for all **sixty-nine** VFX/automation package tools in
`Windows/tools/Compositor.Mcp/EditorTools*.cs` plus the live `editor_cinema_flow`, with exact parameter
names, types, defaults, ranges, copy-paste JSON, reply fields and end-to-end director workflows.

中文：本手册覆盖 `Windows/tools/Compositor.Mcp/EditorTools*.cs` 中新增的**全部 69 个** package MCP 工具
（分镜装配、歌词、变速、镜头抖动、故障转场、漫画叠加、镜头光晕、动效模板、电影 LUT 调色、程序化音效、
形状动效、项目体检、成片导出，第 8–11 波的审片接触表、片尾字幕/水印/片尾卡、音频可视化、程序化氛围片、
遮罩揭示、音频混音、风格套装、3D 透视展示、AE 表达式烘焙，随后落地的贝塞尔速度曲线、矢量徽章、整片变速/
改帧率，以及第 12–14 波的模拟胶片损伤、画幅重构图、天气与余烬粒子、整排图层编排、主色提取与配色和谐、
真实镜头光学、剪辑表导出与外描边霓虹光；第 16–18 波的分屏与画中画、图层路径飞行、高燃动态标题 v2、
安全区字幕、程序化材质板、工程模板、直方图判读、快照差分与批量渲染；随后落地的音频闪避收尾、
水印品牌标记、素材表清理、封面海报、字幕进出与物理动效曲线；以及第 19–21 波的章节标记与目录、
绿幕/蓝幕抠像与去溢色；再往后是第 22–24 波的双镜转场、统计色彩匹配、社媒交付规格、关键帧批处理、
图层对齐与网格、WAV 波形包络与静音检测、大图层离线代理与蒙版形态学；收尾是第 25–27 波的字幕皮肤、
交付清单、色觉与对比度质检、图像增强、审片批注、智能构图、母带 EQ、里程碑备份与回滚、WAV 变速/倒放/
循环/去静音、电影画框与取景器 HUD），第 28–29 波再落一个 AE 式残影拖尾 `editor_motion_echo`
（经典 Echo / 红青分离残影 / 冲击波环），再加上 `EditorTools.cs` 中的 live 工具 `editor_cinema_flow`（§75）。
每个工具都给出
**与源码逐字一致**的参数名、类型、默认值、取值范围、可直接复制调用的最小 JSON、返回字段与拒绝条件。

> **零幻觉原则 / Zero-hallucination rule.** 本文每一个工具名、参数名、默认值、上限都来自源码本身，不是
> 从工具描述（description）转述推断的。凡描述与实现对不上的地方，本文以**实现**为准并显式标注
> （见 §81.3）。表格中的 `—` 表示"该工具没有这个参数/字段"，不是"有默认值但我没写"。
>
> Every tool name, parameter name, default and ceiling below was read out of the source, not inferred
> from the prose descriptions. Where a description and the implementation disagree, the implementation
> wins and the disagreement is called out (§81.3).

> **取样时间 / Snapshot.** 本手册的扫描时间是 **2026-12-05 16:45**（第 25–27 波落地之后），第 28–29 波落地后
> 又整树复核一次（23:35）。第 8–11 波的
> 9 个文件（`EditorTools.ContactSheet.cs`、`EditorTools.Credits.cs`、`EditorTools.AudioVisualizer.cs`、
> `EditorTools.Atmosphere.cs`、`EditorTools.MaskReveal.cs`、`EditorTools.AudioMix.cs`、
> `EditorTools.StyleBundle.cs`、`EditorTools.PerspectiveShowcase.cs`、`EditorTools.Expressions.cs`）
> 收在 §17–§25；随后三个文件（`EditorTools.BezierEasing.cs`、`EditorTools.VectorBadge.cs`、
> `EditorTools.TimelineRetime.cs`）收在 §26–§28；第 12–14 波的五个文件
> （`EditorTools.AnalogDamage.cs`、`EditorTools.AspectReframe.cs`、`EditorTools.WeatherParticles.cs`、
> `EditorTools.Choreography.cs`、`EditorTools.PaletteHarmony.cs`）收在 §29–§33；写稿期间又落地三个
> （`EditorTools.LensOptics.cs` → `editor_lens_optics` 在 §34，`EditorTools.Edl.cs` → `editor_export_edl`
> 在 §35，`EditorTools.NeonStroke.cs` → `editor_neon_stroke` 在 §36）；第 16–18 波的九个文件
> （`EditorTools.SplitScreen.cs`、`EditorTools.MotionPath.cs`、`EditorTools.KineticTitleV2.cs`、
> `EditorTools.SmartCaption.cs`、`EditorTools.ProceduralTexture.cs`、`EditorTools.ProjectTemplate.cs`、
> `EditorTools.ColorHistogram.cs`、`EditorTools.SnapshotDiff.cs`、`EditorTools.BatchRender.cs`）
> 收在 §37–§45；**写这一版期间**又落地六个（`EditorTools.AudioDucking.cs` → `editor_audio_ducking` 在 §46，
> `EditorTools.Watermark.cs` → `editor_watermark_branding` 在 §47，`EditorTools.AssetCleanup.cs` →
> `editor_asset_cleanup` 在 §48，`EditorTools.ThumbnailPoster.cs` → `editor_thumbnail_poster` 在 §49，
> `EditorTools.SrtSubtitle.cs` → `editor_srt_subtitle` 在 §50，`EditorTools.MotionCurve.cs` →
> `editor_motion_curve` 在 §51）；随后**第 19–21 波**再落地两个（`EditorTools.Chapters.cs` →
> `editor_chapter_markers` 在 §52，`EditorTools.ChromaKey.cs` → `editor_chroma_key` 在 §53）；最后
> **第 22–24 波**又落地八个（`EditorTools.Transitions.cs` → `editor_scene_transition` 在 §54，
> `EditorTools.ColorMatch.cs` → `editor_color_match` 在 §55，`EditorTools.SocialPresets.cs` →
> `editor_social_export_preset` 在 §56，`EditorTools.KeyframeTools.cs` → `editor_keyframe_tools` 在 §57，
> `EditorTools.LayerAlign.cs` → `editor_layer_align` 在 §58，`EditorTools.AudioWaveform.cs` →
> `editor_audio_waveform` 在 §59，`EditorTools.LayerProxy.cs` → `editor_layer_proxy` 在 §60，
> `EditorTools.MaskMorphology.cs` → `editor_mask_morphology` 在 §61）；接着**第 25–27 波**再落地十个
> （`EditorTools.SubtitleStyle.cs` → `editor_subtitle_style` 在 §62，`EditorTools.ProjectAudit.cs` →
> `editor_project_manifest_sheet` 在 §63，`EditorTools.ColorBlindness.cs` → `editor_color_accessibility` 在 §64，
> `EditorTools.ImageEnhance.cs` → `editor_image_enhance` 在 §65，`EditorTools.TimelineNotes.cs` →
> `editor_timeline_notes` 在 §66，`EditorTools.SmartCrop.cs` → `editor_smart_crop` 在 §67，
> `EditorTools.AudioEq.cs` → `editor_audio_eq` 在 §68，`EditorTools.ProjectBackup.cs` →
> `editor_project_backup` 在 §69，`EditorTools.AudioSpeed.cs` → `editor_audio_speed` 在 §70，
> `EditorTools.FilmFrame.cs` → `editor_film_frame` 在 §71）。其中 `editor_project_backup` 在开工扫描时还不存在、
> 写稿期间才落地（16:30），`editor_audio_speed`（16:34）与 `editor_film_frame`（16:40）不在工单的八个名字里、
> 但同样在扫描窗口内落地，本文一并收录（复核命令见 §81.1）。**第 28–29 波**又在扫描之后落了一个
> （`EditorTools.MotionEcho.cs` → `editor_motion_echo`，16:51，收在 §74）。
> **本版已覆盖当前树里的每一个 `EditorTools*.cs`**（69 个工具文件 +
> `EditorTools.cs` + `Program.cs`）；工具面仍在增长，使用前请重跑 §81.1 的重扫命令，以 `tools/list` 为准。
>
> This reference was swept on 2026-12-05 16:45 and re-swept at 23:35 after waves 28–29 landed. Waves 8–11 added
> nine tool files (§17–§25), three more
> followed (`EditorTools.BezierEasing.cs`, `EditorTools.VectorBadge.cs`, `EditorTools.TimelineRetime.cs`,
> §26–§28), waves 12–14 added five more (`EditorTools.AnalogDamage.cs`, `EditorTools.AspectReframe.cs`,
> `EditorTools.WeatherParticles.cs`, `EditorTools.Choreography.cs`, `EditorTools.PaletteHarmony.cs`,
> §29–§33), three more landed while this document was being written up (`EditorTools.LensOptics.cs` §34,
> `EditorTools.Edl.cs` §35, `EditorTools.NeonStroke.cs` §36), waves 16–18 added nine
> (`EditorTools.SplitScreen.cs`, `EditorTools.MotionPath.cs`, `EditorTools.KineticTitleV2.cs`,
> `EditorTools.SmartCaption.cs`, `EditorTools.ProceduralTexture.cs`, `EditorTools.ProjectTemplate.cs`,
> `EditorTools.ColorHistogram.cs`, `EditorTools.SnapshotDiff.cs`, `EditorTools.BatchRender.cs`, §37–§45),
> and six more landed during this very revision (`EditorTools.AudioDucking.cs` §46,
> `EditorTools.Watermark.cs` §47, `EditorTools.AssetCleanup.cs` §48, `EditorTools.ThumbnailPoster.cs` §49,
> `EditorTools.SrtSubtitle.cs` §50, `EditorTools.MotionCurve.cs` §51), followed by waves 19–21
> (`EditorTools.Chapters.cs` §52, `EditorTools.ChromaKey.cs` §53), and then waves 22–24 added eight more
> (`EditorTools.Transitions.cs` §54, `EditorTools.ColorMatch.cs` §55, `EditorTools.SocialPresets.cs` §56,
> `EditorTools.KeyframeTools.cs` §57, `EditorTools.LayerAlign.cs` §58, `EditorTools.AudioWaveform.cs` §59,
> `EditorTools.LayerProxy.cs` §60, `EditorTools.MaskMorphology.cs` §61), and waves 25–27 added ten more
> (§62–§71: `EditorTools.SubtitleStyle.cs`, `EditorTools.ProjectAudit.cs`, `EditorTools.ColorBlindness.cs`,
> `EditorTools.ImageEnhance.cs`, `EditorTools.TimelineNotes.cs`, `EditorTools.SmartCrop.cs`, `EditorTools.AudioEq.cs`,
> `EditorTools.ProjectBackup.cs`, `EditorTools.AudioSpeed.cs`, `EditorTools.FilmFrame.cs`). Three of them landed while
> this revision was being written and two were not on the work order; all exist in the tree and are documented.
> Waves 28–29 then added one more after the sweep (`EditorTools.MotionEcho.cs` → `editor_motion_echo` at 16:51,
> §74). Every `EditorTools*.cs` file present in the tree is covered; re-run §81.1 before trusting a later tree.

---

## 目录 / Contents

| 章节 | 内容 |
| --- | --- |
| §1 | 这本手册是什么 / What this is |
| §2 | **注册状态与验证方法** / Registration status (read this first) |
| §3 | 通用调用约定 / Call conventions |
| §4 | 全局上限 / Global limits |
| §5 | 全工具清单（本版 114 条）/ Full tool index |
| §6 | `editor_assemble_storyboard` 分镜装配 |
| §7 | `editor_import_lyrics` SRT/LRC 歌词 |
| §8 | `editor_time_remap` AE 变速 |
| §9 | `editor_camera_shake` 镜头抖动 |
| §10 | `editor_glitch_transition` 故障转场 |
| §11 | `editor_manga_overlay` 漫画叠加 |
| §12 | `editor_optical_flare` 镜头光晕 |
| §13 | `editor_motion_graphics` 广播动效模板 |
| §14 | `editor_apply_film_lut` 电影 LUT 调色 |
| §15 | `editor_synth_sfx` 程序化音效 |
| §16 | `editor_motion_shape` 形状动效 |
| §17 | `editor_export_contact_sheet` 审片接触表 |
| §18 | `editor_credits_endcard` 片尾字幕 / 水印 / 片尾卡 |
| §19 | `editor_audio_visualizer` 音频可视化 |
| §20 | `editor_atmosphere_backdrop` 程序化氛围片 |
| §21 | `editor_mask_reveal` 遮罩揭示 |
| §22 | `editor_mix_audio_tracks` 音频混音 / 交叉淡化 |
| §23 | `editor_apply_style_bundle` 一键电影风格套装 |
| §24 | `editor_perspective_showcase` 3D 透视展示 |
| §25 | `editor_apply_expression` AE 表达式烘焙 |
| §26 | `editor_apply_bezier_curve` 贝塞尔速度曲线 |
| §27 | `editor_vector_badge` 矢量徽章 |
| §28 | `editor_retime_timeline` 整片变速 / 改帧率 |
| §29 | `editor_analog_damage` 模拟胶片损伤 |
| §30 | `editor_reframe_aspect_ratio` 画幅重构图 |
| §31 | `editor_weather_particles` 天气与余烬粒子 |
| §32 | `editor_choreograph_layers` 整排图层编排 |
| §33 | `editor_extract_palette` 主色提取与配色和谐 |
| §34 | `editor_lens_optics` 真实镜头光学 |
| §35 | `editor_export_edl` 剪辑表导出（EDL / CSV） |
| §36 | `editor_neon_stroke` 外描边 / 霓虹光 / 漫画投影 |
| §37 | `editor_split_screen` 多画面分屏与画中画 |
| §38 | `editor_motion_path` 图层路径飞行 |
| §39 | `editor_kinetic_title_v2` 高燃动态标题 v2 |
| §40 | `editor_smart_caption` 安全区字幕与新闻条 |
| §41 | `editor_procedural_texture` 程序化材质板 |
| §42 | `editor_project_template` 一键工程模板 |
| §43 | `editor_color_histogram` 直方图与曝光判读 |
| §44 | `editor_snapshot_diff` 工程状态差分 |
| §45 | `editor_batch_render` 批量渲染队列 |
| §46 | `editor_audio_ducking` 音频闪避与收尾 |
| §47 | `editor_watermark_branding` 水印与品牌标记 |
| §48 | `editor_asset_cleanup` 素材表清理与去重 |
| §49 | `editor_thumbnail_poster` 封面与缩略图 |
| §50 | `editor_srt_subtitle` SRT / WebVTT 字幕进出 |
| §51 | `editor_motion_curve` 物理动效曲线 |
| §52 | `editor_chapter_markers` 章节标记与目录 |
| §53 | `editor_chroma_key` 绿幕抠像与去溢色 |
| §54 | `editor_scene_transition` 双镜转场 |
| §55 | `editor_color_match` 统计色彩匹配 |
| §56 | `editor_social_export_preset` 社媒交付规格 |
| §57 | `editor_keyframe_tools` 关键帧批处理 |
| §58 | `editor_layer_align` 图层对齐、分布与网格 |
| §59 | `editor_audio_waveform` 波形包络与静音检测 |
| §60 | `editor_layer_proxy` 大图层离线代理 |
| §61 | `editor_mask_morphology` 蒙版羽化与形态学 |
| §62 | `editor_subtitle_style` 字幕皮肤与排版 |
| §63 | `editor_project_manifest_sheet` 交付清单与就绪分 |
| §64 | `editor_color_accessibility` 色觉模拟与 WCAG 对比度 |
| §65 | `editor_image_enhance` 锐化 / 降噪 / 局部对比 |
| §66 | `editor_timeline_notes` 审片批注与导出 |
| §67 | `editor_smart_crop` 主体检测与构图 |
| §68 | `editor_audio_eq` 母带 EQ 与限幅 |
| §69 | `editor_project_backup` 里程碑备份与回滚 |
| §70 | `editor_audio_speed` WAV 变速 / 倒放 / 循环 / 去静音 |
| §71 | `editor_film_frame` 电影画框与取景器 HUD |
| §72 | `editor_audit_project_health` 项目体检 |
| §73 | `editor_export_video_hq` 成片导出 |
| §74 | `editor_motion_echo` 残影与拖尾 |
| §75 | `editor_cinema_flow` 导演编排（18 个 action） |
| §76 | 端到端五步链 / 5-step director chain |
| §77 | 另两条成品链 / Two more finished chains |
| §78 | 组合配方速查 / Combo recipes |
| §79 | 拒绝条件与恢复 / Refusals and recovery |
| §80 | 附录 A：参数指纹 / Parameter fingerprints |
| §81 | 附录 B：源码对照与复核 / Source anchors and re-verification |
| §82 | 附录 C：本手册不做假设 / What this manual does not assume |

### 工具分类统计 / Tools by category

**Package（VFX）工具 69 个，按主用途分类。** 分类只看"这次调用主要交付什么"，所以一个工具只出现在一行；
跨类的能力在它自己的章节里说明（例如 `editor_extract_palette` 主要做分析，但可选发布一条色卡；
`editor_chroma_key` 主要换像素，但顺带做去溢色；`editor_layer_proxy` 只做体积测量与代理，不改画面）。

| 分类 Category | 数量 | 工具 Tools |
| --- | --- | --- |
| **特效 Effects** | 17 | `editor_camera_shake`、`editor_manga_overlay`、`editor_optical_flare`、`editor_apply_film_lut`、`editor_atmosphere_backdrop`、`editor_apply_style_bundle`、`editor_vector_badge`、`editor_analog_damage`、`editor_weather_particles`、`editor_lens_optics`、`editor_neon_stroke`、`editor_procedural_texture`、`editor_chroma_key`、`editor_color_match`、`editor_mask_morphology`、`editor_image_enhance`、`editor_film_frame` |
| **转场 Transitions** | 3 | `editor_glitch_transition`、`editor_mask_reveal`、`editor_scene_transition` |
| **动画 Animation** | 16 | `editor_assemble_storyboard`、`editor_import_lyrics`、`editor_time_remap`、`editor_motion_graphics`、`editor_motion_shape`、`editor_credits_endcard`、`editor_perspective_showcase`、`editor_apply_expression`、`editor_apply_bezier_curve`、`editor_retime_timeline`、`editor_choreograph_layers`、`editor_motion_path`、`editor_kinetic_title_v2`、`editor_motion_curve`、`editor_keyframe_tools`、`editor_motion_echo` |
| **音频 Audio** | 7 | `editor_synth_sfx`、`editor_audio_visualizer`、`editor_mix_audio_tracks`、`editor_audio_ducking`、`editor_audio_waveform`、`editor_audio_eq`、`editor_audio_speed` |
| **排版 Design** | 8 | `editor_split_screen`、`editor_smart_caption`、`editor_project_template`、`editor_watermark_branding`、`editor_thumbnail_poster`、`editor_layer_align`、`editor_subtitle_style`、`editor_smart_crop` |
| **导出 Export** | 10 | `editor_export_contact_sheet`、`editor_export_video_hq`、`editor_reframe_aspect_ratio`、`editor_export_edl`、`editor_batch_render`、`editor_srt_subtitle`、`editor_chapter_markers`、`editor_social_export_preset`、`editor_project_manifest_sheet`、`editor_project_backup` |
| **诊断 Diagnostics** | 8 | `editor_audit_project_health`、`editor_extract_palette`、`editor_color_histogram`、`editor_snapshot_diff`、`editor_asset_cleanup`、`editor_layer_proxy`、`editor_color_accessibility`、`editor_timeline_notes` |
| **合计** | **69** | 每个工具在 §6–§74 各占一节 |

**整个工具面的计数（最后一次复核 2026-12-05 23:35）：**

| 族 Family | 数量 | 注册状态 Registered |
| --- | --- | --- |
| 基础包工具（`Program.cs`，`open_project` 等） | 6 | ✅ 全部已注册 |
| Live 编辑器工具（`EditorTools.cs`） | 39 | ✅ 全部已注册（含 `editor_cinema_flow`） |
| Package / VFX 工具（`EditorTools.*.cs`） | 69 | 1 ✅（`editor_export_video_hq`）+ 68 ⚠️ 待接入 |
| **合计** | **114** | 当前构建 `tools/list` = **46** 条；全部接入后 = **114** 条 |

---


## §1 这本手册是什么 / What this is

English: Compositor.Mcp is a stdio JSON-RPC server (`compositor-windows` 1.1.0) with two tool families.
**Live editor tools** (`editor_*`, 30-second named-pipe round trip) act on the document the running
window has open, including unsaved edits, and every mutation is one native Undo step. **Package tools**
run inside the server process, read a `.comp` package through `ProjectStore`, write it back atomically
with a digest guard, and need no running editor. This manual covers every package tool the tool files
declare (sixty-nine of them, §6–§74) and the live `editor_cinema_flow`; the base surface lives in
[mcp.md](mcp.md) and the CinemaFlow aesthetic charter lives in
[the AE replica cookbook](ae-replica-cookbook.md).

中文：Compositor.Mcp 是 stdio JSON-RPC 服务（`compositor-windows` 1.1.0），工具分两族：

- **Live（实时编辑器）**：`editor_*`，通过同用户命名管道 `Compositor.Editor.<PID>` 调用正在运行的窗口，
  作用于内存中的文档（含未保存修改），每次修改 = 一次原生撤销步骤；改动型调用必须带
  `documentToken` + `revision`。
- **Package（离线包工具）**：在服务进程内直接读写 `.comp` 包，不需要编辑器，一次性原子写回并做摘要校验
  （digest guard）。其中 `editor_synth_sfx` / `editor_mix_audio_tracks` / `editor_audio_ducking` /
  `editor_audio_eq` / `editor_audio_speed` 连包都不读，只处理 WAV；`editor_audio_waveform` 只读一个本地
  WAV、什么都不写；
  `editor_export_contact_sheet` 只读包、只写 PNG，`editor_chapter_markers` 只读包、只写一个文本文件，
  `editor_social_export_preset` 的 `list`/`ffmpeg_args`
  连包都不碰、`audit` 只读包，`editor_project_manifest_sheet` 只读包、什么都不写；
  `editor_project_backup` 整包复制/回滚（`restore` 会替换目标包）；
  `editor_credits_endcard` / `editor_vector_badge` / `editor_extract_palette` /
  `editor_chroma_key` / `editor_color_match` / `editor_mask_morphology` / `editor_layer_align` /
  `editor_layer_proxy` / `editor_image_enhance` / `editor_timeline_notes` / `editor_smart_crop`
  等只改内存文档，由宿主负责保存；`editor_analog_damage` /
  `editor_reframe_aspect_ratio` / `editor_weather_particles` / `editor_choreograph_layers` /
  `editor_scene_transition` / `editor_keyframe_tools` / `editor_subtitle_style` /
  `editor_color_accessibility` 需要显式 `projectPath` 或已打开的包，并自己原子写回。

本手册覆盖 package 工具这一"新波形"（**69 个**）以及 live 的 `editor_cinema_flow`。

### 1.1 权威源码文件 / Sources of truth

| 文件 | 提供的工具 |
| --- | --- |
| `EditorTools.Storyboard.cs` | `editor_assemble_storyboard` |
| `EditorTools.Lyrics.cs` | `editor_import_lyrics` |
| `EditorTools.TimeRemap.cs` | `editor_time_remap` |
| `EditorTools.CameraShake.cs` | `editor_camera_shake` |
| `EditorTools.GlitchTransition.cs` | `editor_glitch_transition` |
| `EditorTools.MangaOverlay.cs` | `editor_manga_overlay` |
| `EditorTools.OpticalFlare.cs` | `editor_optical_flare` |
| `EditorTools.MotionGraphics.cs` | `editor_motion_graphics` |
| `EditorTools.FilmLut.cs` | `editor_apply_film_lut`（**类名是 `EditorTools`，不是 `Program`**） |
| `EditorTools.SfxSynth.cs` | `editor_synth_sfx` |
| `EditorTools.MotionShape.cs` | `editor_motion_shape`（**类名是 `EditorTools`**） |
| `EditorTools.ContactSheet.cs` | `editor_export_contact_sheet`（**类名是 `EditorTools`**） |
| `EditorTools.Credits.cs` | `editor_credits_endcard`（**类名是 `EditorTools`；只改内存文档**） |
| `EditorTools.AudioVisualizer.cs` | `editor_audio_visualizer`（**类名是 `EditorTools`**） |
| `EditorTools.Atmosphere.cs` | `editor_atmosphere_backdrop`（**类名是 `EditorTools`**） |
| `EditorTools.MaskReveal.cs` | `editor_mask_reveal`（**类名是 `EditorTools`**） |
| `EditorTools.AudioMix.cs` | `editor_mix_audio_tracks`（**类名是 `EditorTools`**） |
| `EditorTools.StyleBundle.cs` | `editor_apply_style_bundle`（**类名是 `EditorTools`**） |
| `EditorTools.PerspectiveShowcase.cs` | `editor_perspective_showcase`（**类名是 `EditorTools`**） |
| `EditorTools.Expressions.cs` | `editor_apply_expression`（**类名是 `EditorTools`**） |
| `EditorTools.BezierEasing.cs` | `editor_apply_bezier_curve`（**类名是 `EditorTools`**） |
| `EditorTools.VectorBadge.cs` | `editor_vector_badge`（**类名是 `EditorTools`；只改内存文档**） |
| `EditorTools.AnalogDamage.cs` | `editor_analog_damage`（**类名是 `Program`，不是 `EditorTools`**；作用于已打开的包并自己写盘） |
| `EditorTools.AspectReframe.cs` | `editor_reframe_aspect_ratio`（**类名是 `EditorTools`**） |
| `EditorTools.WeatherParticles.cs` | `editor_weather_particles`（**类名是 `EditorTools`**） |
| `EditorTools.Choreography.cs` | `editor_choreograph_layers`（**类名是 `EditorTools`**） |
| `EditorTools.PaletteHarmony.cs` | `editor_extract_palette`（**类名是 `EditorTools`；只改内存文档**） |
| `EditorTools.LensOptics.cs` | `editor_lens_optics`（**类名是 `EditorTools`**） |
| `EditorTools.Edl.cs` | `editor_export_edl`（**类名是 `EditorTools`；只读包，可选写 `.edl`/`.csv`**） |
| `EditorTools.NeonStroke.cs` | `editor_neon_stroke`（**类名是 `EditorTools`**） |
| `EditorTools.TimelineRetime.cs` | `editor_retime_timeline`（**类名是 `EditorTools`**） |
| `EditorTools.Chapters.cs` | `editor_chapter_markers`（**类名是 `EditorTools`；只读包，可选写一个文本文件**） |
| `EditorTools.ChromaKey.cs` | `editor_chroma_key`（**类名是 `EditorTools`；只改内存文档，由宿主保存**） |
| `EditorTools.Transitions.cs` | `editor_scene_transition`（**类名是 `EditorTools`；自己读包、自己原子写回**） |
| `EditorTools.ColorMatch.cs` | `editor_color_match`（**类名是 `EditorTools`；只改内存文档**） |
| `EditorTools.SocialPresets.cs` | `editor_social_export_preset`（**类名是 `EditorTools`；只读包或纯计算，什么都不写**） |
| `EditorTools.KeyframeTools.cs` | `editor_keyframe_tools`（**类名是 `EditorTools`；自己读包、自己原子写回；常量名是 `KeyframeToolsName`**） |
| `EditorTools.LayerAlign.cs` | `editor_layer_align`（**类名是 `EditorTools`；只改内存文档**） |
| `EditorTools.AudioWaveform.cs` | `editor_audio_waveform`（**类名是 `EditorTools`；只读一个本地 WAV，什么都不写**） |
| `EditorTools.LayerProxy.cs` | `editor_layer_proxy`（**类名是 `EditorTools`；只改内存文档**） |
| `EditorTools.MaskMorphology.cs` | `editor_mask_morphology`（**类名是 `EditorTools`；只改内存文档**） |
| `EditorTools.SubtitleStyle.cs` | `editor_subtitle_style`（**类名是 `EditorTools`；自己读包、自己原子写回**） |
| `EditorTools.ProjectAudit.cs` | `editor_project_manifest_sheet`（**类名是 `EditorTools`；只读包，什么都不写**） |
| `EditorTools.ColorBlindness.cs` | `editor_color_accessibility`（**类名是 `EditorTools`；`audit_contrast` 只读，`simulate_layer` 自己原子写回**） |
| `EditorTools.ImageEnhance.cs` | `editor_image_enhance`（**类名是 `EditorTools`；只改内存文档**） |
| `EditorTools.TimelineNotes.cs` | `editor_timeline_notes`（**类名是 `EditorTools`；改内存文档，导出时才写一个文件**） |
| `EditorTools.SmartCrop.cs` | `editor_smart_crop`（**类名是 `EditorTools`；只改内存文档**） |
| `EditorTools.AudioEq.cs` | `editor_audio_eq`（**类名是 `EditorTools`；只处理本地 WAV，不读包**） |
| `EditorTools.ProjectBackup.cs` | `editor_project_backup`（**类名是 `EditorTools`；整包复制/校验/回滚，`restore` 会替换目标包**） |
| `EditorTools.AudioSpeed.cs` | `editor_audio_speed`（**类名是 `EditorTools`；只处理本地 WAV，不读包**） |
| `EditorTools.FilmFrame.cs` | `editor_film_frame`（**类名是 `EditorTools`；只改内存文档**） |
| `EditorTools.Diagnostics.cs` | `editor_audit_project_health` |
| `EditorTools.VideoExport.cs` | `editor_export_video_hq` |
| `EditorTools.cs` | 39 个 live 工具，含 `editor_cinema_flow` |
| `Program.cs` | 6 个基础包工具 + 工具注册表 |

实现细节的二次来源（默认值、上限、拒绝条件常常只在这里）：

| 文件 | 关键常量 |
| --- | --- |
| `Core/Editing/TimelineStoryboardAssembler.cs` | `MaxShots=128`、`MinMotionIntensity=0.2`、`MaxMotionIntensity=2.0`、`MinBeatsPerMinute=40`、`MaxBeatsPerMinute=240`、flash 5 帧 / sweep 9 帧 / chromatic 7 帧 |
| `Core/Editing/KineticLyricsLibrary.cs` | `MaxCues=90`、`MaxLineLength=1000`、`DefaultFps=30` |
| `Core/Editing/TimeRemapLibrary.cs` | `DefaultIntensity=0.8`、`DefaultHoldStep=2`、`MaxHoldStep=12`、`MaxRemapFrames=2000` |
| `Core/Editing/CameraShakeLibrary.cs` | `MaxShakeFrames=2000`、`MaxImpactFrames=480`、`DefaultSeed=42` 与各预设默认值（§9） |
| `Core/Editing/GlitchTransitionLibrary.cs` | 各 action 默认时长、`MinSpan=3`、`MaxSpan=240` |
| `Core/Editing/MangaOverlayLibrary.cs` | `MinimumClipFrames=2` 及全部上下限 |
| `Core/Editing/OpticalFlareLibrary.cs` | `DefaultStreakIntensity=0.85`、`DefaultLeakIntensity=0.75`、`MaxGhostCount=24` |
| `Core/Editing/MotionGraphicsTemplateLibrary.cs` | `MinSpanFrames=3`、`MaxSpanFrames=600` |
| `Core/Editing/FilmLutLibrary.cs` | `DefaultStrength=0.85`、`PresetGridSize=33`、`MinSize=2`、`MaxSize=65`、`MaxFileBytes=64 MiB` |
| `Core/Audio/SfxSynthLibrary.cs` | `DefaultSampleRate=48000`、`DefaultGain=.85`、`DefaultSeed=42`、`MinSampleRate=8000`、`MaxSampleRate=192000`、`MinClipSeconds=.01`、`MaxClipSeconds=30`、`MaxTimelineSeconds=300`、`MaxTimelineEvents=512` |
| `Core/Editing/EditorAutomation.CinemaFlow.cs` | 18 个 cinema_flow action 的**代码默认值** |
| `Core/Export/VideoExportService.cs` | `MaxFps=120`、`MaxCrf=51`、`MaxMotionBlurSamples=16`、`MaxThreads=64`、`MaxBatchSize=64` |
| `Core/Project/ProjectTimeline.cs` | `MaxFrames=216000`、`MaxKeyframes=40000` |
| `Core/Project/Limits.cs` | `MaxSide=30000`、`MaxSurfacePixels=200000000`、`MaxLayers=10000` |
| `Core/Export/ContactSheetExporter.cs` | `MaxCellsPerAxis=32`、`MinCellSide=8`、`EffectiveSampleCount = SampleCount ?? Columns * Rows` |
| `Core/Editing/CreditsAndEndCardLibrary.cs` | `MinimumClipFrames=2`、`MaxCreditsEntries=40`、`MaxTextLength=200`、`MinWatermarkOpacity=.05`、`DefaultWatermarkOpacity=.45`、`CornerNames` |
| `Core/Editing/AudioVisualizerLibrary.cs` | `DefaultBandCount=32`、`MinBandCount=16`、`MaxBandCount=64`、`MaxVisualizerFrames=600`、`MinFrequencyHz=40`、`MaxFrequencyHz=16000`、`MaxWavBytes=512 MiB` |
| `Core/Editing/AtmosphereBackdropLibrary.cs` | `MinimumClipFrames=2`、`MinHorizonFrac=.18`、`MaxHorizonFrac=.92`、`DefaultHorizonFrac=.55`、`MinStarCount=8`、`MaxStarCount=4000`、`DefaultStarCount=160`（另有 4 种 backdrop 名） |
| `Core/Editing/MaskRevealLibrary.cs` | `MinDurationFrames=2`、`MaxDurationFrames=240`、`DefaultDurationFrames=14`、`BlindsSlats=7`、`SlashAngleDeg=33` |
| `Core/Audio/AudioMixLibrary.cs` | `DefaultSampleRate=48000`、`MaxSourceSampleRate=384000`、`MaxChannels=8`、`MaxTracks=64`、`MaxMixSeconds=600`、`MaxTrackGain=16`、`DefaultDuckGainDb=-8`、`DefaultDuckThresholdDb=-30`、`DefaultDuckAttackSeconds=.08`、`DefaultDuckReleaseSeconds=.35`、`NormalizedPeak=.98` |
| `Core/Editing/CinemaStyleBundleLibrary.cs` | 5 个套装 id（`homelander_graphic_novel`…`retro_vhs_tape`）、`CinemaAspect=2.39`、5 个固定颗粒种子 |
| `Core/Editing/AspectRatioReframeLibrary.cs` | 4 个预设的画布（1080×1920 / 1080×1080 / 1920×1080 / 2560×1080）、`BackdropLayerName="Blur Backdrop"`、`BackdropBrightness=.72`、`BackdropWorkLongSide=360`、`BackdropRenderLongSide=720`、`BackdropBlurFraction=.035`、`MinimumBackdropBlur=2`、`MaximumBackdropBlur=24`、`MaximumPlacementSide=300000` |
| `Core/Editing/AnalogFilmDamageLibrary.cs` | `MinimumClipFrames=2`、`MinScratchCount=0`/`MaxScratchCount=64`、`MinDustCount=0`/`MaxDustCount=400`、`MinLineSpacingPx=1`/`MaxLineSpacingPx=64`、`MinBandCount=1`/`MaxBandCount=12`、`MinIntensity=0.05`/`MaxIntensity=1.0`、`MaxGateOffsetPx=50`、默认值 `8/45/0.55/4/0.32/4/0.75/2.5/42` |
| `Core/Editing/WeatherAndEmbersLibrary.cs` | `MinimumClipFrames=2`、`DefaultTimelineFrames=180`、`DefaultFramesPerSecond=24`、`DefaultIntensity=.85`、`MinIntensity=0`、`MaxIntensity=1`、`DefaultSeed=42`、`MinCount=10`/`MaxCount=600`、`MaxSpeed=1200`、`MaxGravity=800` |
| `Core/Editing/LayerChoreographyLibrary.cs` | `MaxLayers=64`、`MinStepFrames=1`/`MaxStepFrames=120`、`MinSlideDurationFrames=2`/`MaxSlideDurationFrames=600`、`MinSlideOffsetPx=1`/`MaxSlideOffsetPx=4000`、`MinDurationFrames=2`/`MaxDurationFrames=600`、`MinPaddingPx=0`/`MaxPaddingPx=2000`、`MaxFramesPerLayer=6000` |
| `Core/Editing/NeonStrokeLibrary.cs` | `EffectNames`（3 个）、`MinStrokeWidthPx=1`/`MaxStrokeWidthPx=200`/`DefaultStrokeWidthPx=8`、`MinGlowRadiusPx=3`/`MaxGlowRadiusPx=400`/`DefaultGlowRadiusPx=18`、`MinGlowIntensity=.05`/`MaxGlowIntensity=1`/`DefaultGlowIntensity=.85`、`MaxShadowOffsetPx=1024`、`DefaultShadowOffsetX=12`/`DefaultShadowOffsetY=12`、`MinShadowOpacity=.05`/`MaxShadowOpacity=1`/`DefaultShadowOpacity=.85` |
| `Core/Export/TimelineEdlLibrary.cs` | `DefaultTitle="COMPOSITOR_TIMELINE"`、`BlackReel="BL"`、`BlackName="BLACK"`、`AuxiliaryReel="AX"`、`MinFramesPerSecond=1`、`MaxFramesPerSecond=120`、`MaxReelLength=8` |
| `Core/Editing/LensOpticsPresetLibrary.cs` | `DefaultFisheyeK1=.28`、`MaxFisheyeK1=.75`、`DefaultChromaticShiftPx=6`、`MaxChromaticShiftPx=48`、`DefaultAnamorphicStrength=.65`、`DefaultAnamorphicSoftness=.45`、`DefaultTiltShiftFocusYFrac=.5`、`DefaultTiltShiftBandHeightFrac=.28`、`DefaultTiltShiftBlurRadius=6`、`MaxTiltShiftBlurRadius=96` |
| `Core/Editing/PaletteHarmonyLibrary.cs` | `DefaultColorCount=5`、`MinimumColorCount=1`、`MaximumColorCount=8`、`LayerNamePrefix="Palette_SwatchBar"`、`MinimumClipFrames=2`、`MaximumSamples=400000`、`AchromaticSaturation=.08`、`BarWidthShare=.86`、`BarHeightShare=.10` |
| `Core/Editing/PerspectiveShowcaseLibrary.cs` | `MinCarouselLayers=2`、`MaxCarouselLayers=16`、`MinimumSpanFrames=2`、`DefaultFlipFrames=18`、`MinTiltDeg=.5`、`MaxTiltDeg=45`、`DefaultTiltXDeg=14`、`DefaultTiltYDeg=18`、`MinPerspective=100`、`MaxPerspective=100000`、`DefaultPerspective=900`、`DefaultOrbitPerspective=950`、`DefaultOrbitRadiusPx=320`、`OrbitYawDeg=60`、`OrbitFarOpacity=.35`、`TrackYawLimit=85` |
| `Core/Editing/AnimationExpressionLibrary.cs` | `DefaultSeed=42`、`MaxExpressionFrames=2000`、`MinFrequencyHz=.01`、`MaxFrequencyHz=60`、`DefaultWiggleFrequencyHz=2`、`DefaultPendulumFrequencyHz=1.2`、`DefaultBounceDurationFrames=24`、`MaxBounceDurationFrames=480`、`DefaultDropHeightPx=220`、`MaxDropHeightPx=100000`、`DefaultElasticity=.55`、`MaxElasticity=.95`、`DefaultInitialAngleDeg=18`、`MaxInitialAngleDeg=360`、`DefaultDamping=1.5`、`MaxDamping=20`、`DefaultBpm=120`、`MinBpm=1`、`MaxBpm=1000`、`DefaultPulseScale=.08`、`MaxPulseScale=2` |
| `Core/Editing/CubicBezierEasingLibrary.cs` | `MaxCurveFrames=2000`、`BezierPreset`（12 个）、`Name()` 的 camelCase 名 |
| `Core/Editing/VectorBadgeLibrary.cs` | `MinimumClipFrames=2`、`MinimumSizeFraction=.05`、`MaximumSizeFraction=.95`、`DefaultSizeFraction=.34`、`LayerNamePrefix="VectorBadge_"`、`MaximumKeyedFrames=240` |
| `Core/Editing/TimelineRetimeLibrary.cs` | `MinFramesPerSecond=1`、`MaxFramesPerSecond=120`、`MinSpeedMultiplier=0.125`、`MaxSpeedMultiplier=8.0`、媒体片段自身的 0.125–8 速度区间 |
| `Core/Export/ChapterMarkerAndTocLibrary.cs` | `DefaultMinChapterFrames=30`、`YouTubeMinimumChapters=3`、`YouTubeMinimumChapterSeconds=10`、`MinFramesPerSecond=1`、`MaxFramesPerSecond=120`、`MaxTitleLength=200`、`FfmpegMetadataHeader=";FFMETADATA1"`、`FfmpegTimebase="1/1000"`、CRLF 行尾、`MaxHours=999` |
| `Core/Editing/ChromaKeyAndDespillLibrary.cs` | `MinSimilarity=0`/`MaxSimilarity=1`/`DefaultSimilarity=.45`、`MinSmoothness=0`/`MaxSmoothness=1`/`DefaultSmoothness=.25`、`MinDespillStrength=0`/`MaxDespillStrength=1`/`DefaultDespillStrength=1`、`GreenKeyColor=(0,1,0)`、`BlueKeyColor=(0,0,1)`、`LumaFloor=16`、`MinimumKeyChroma=.02`、`Operation="ChromaKey"` |
| `Core/Editing/TransitionPackLibrary.cs` | `MinDurationFrames=3`、`MaxDurationFrames=240`、`DefaultDipToColorFrames=16`、`DefaultWhipPushFrames=14`、`DefaultZoomPunchFrames=14`、`DefaultCrossDissolveFrames=18`、`MinPeakScale=1.05`、`MaxPeakScale=4.0`、`Directions=["left","right","up","down"]`、`DefaultDipColor=(0,0,0)` |
| `Core/Editing/ColorMatchTransferLibrary.cs` | `MinStrength=0`、`MaxStrength=1`、`DefaultStrength=0.85`、YCbCr 统计迁移（`ColorDistributionStats` 的 `Red/Green/Blue/Luma/ChromaBlue/ChromaRed` 均值与标准差） |
| `Core/Export/SocialMediaExportPresetLibrary.cs` | 7 个预设 id、`DefaultPresetId="youtube_1080p60"`、`MinimumAuditedDurationSeconds=1`、`SoftwareEncoderName="libx264"`、`HardwareEncoderName="h264_nvenc"`、`OutputExtension=".mp4"`、`SocialComplianceArea` 五个区、`GetAllPresets`/`GetPreset`/`AuditProjectForPreset`/`BuildFfmpegArgsForPreset` |
| `Core/Editing/KeyframeCleanupAndQuantizeLibrary.cs` | `DefaultSimplifyTolerance=.5`、`MinGridStepFrames=1`、`MinTimeScale=.125`、`MaxTimeScale=8.0`、`SimplifyRedundantKeyframes`/`QuantizeKeyframesToGrid`/`ReverseKeyframeSegment`/`StretchKeyframeTiming` |
| `Core/Editing/LayerAlignmentAndDistributeLibrary.cs` | `MaxLayers=256`、`MaxColumns=256`、`DefaultPaddingPx=32`、`DefaultGutterPx=16`、`MinCellPx=1`、`AlignmentNames`（7 个）、`AlignLayers`/`DistributeLayers`/`ArrangeLayersInGrid` |
| `Core/Audio/AudioWaveformEnvelopeLibrary.cs` | `MinBucketCount=1`、`MaxBucketCount=20000`、`DefaultBucketCount=400`、`MinFps=1`、`MaxFps=240`、`DefaultFps=60`、`MinThresholdDbfs=-120`、`MaxThresholdDbfs=0`、`DefaultThresholdDbfs=-40`、`DefaultMinSilenceSeconds=.35`、`MaxMinSilenceSeconds=600` |
| `Core/Editing/LayerProxyAndDownscaleLibrary.cs` | `DefaultScaleFactor=0.5`、`DefaultMinDimensionPx=64`、`DefaultWidthThresholdPx=1920`、`AuditLayers`/`GenerateProxyForLayer`/`GenerateProxiesForLargeLayers`、`LayerProxyReadiness`（4 个值） |
| `Core/Editing/MaskFeatherAndMorphologyLibrary.cs` | `MinRadius=0`、`MaxRadius=100`、`DefaultRadius=2`、`MinCut=0`、`MaxCut=1`、`DefaultLowCut=0.2`、`DefaultHighCut=0.8`、`AlphaMorphologyOperation`（5 个）、`Name()`/`TryParseName()` 的同义词表、`ApplyAlphaRefineToLayer` |
| `Core/Editing/SubtitleStylePresetLibrary.cs` | `OperationName="SubtitleStyle"`、`MinFontSize=12`、`MaxFontSize=260`、5 个预设（`netflix-crisp`/`anime-gold`/`tiktok-pop`/`documentary-serif`/`cyberpunk-neon`）、短名映射（`netflix`/`anime`/`tiktok`/`documentary`/`cyberpunk`）、效果上限 `MaxStrokeSize=500`/`MaxShadowDistance=5000`/`MaxShadowBlur=500`/`MaxGlowSize=500` |
| `Core/Export/ProjectMetadataAndCreditsAuditLibrary.cs` | `MaximumReadinessScore=100`、`ReadyScore=90`、`NeedsReviewScore=70`、`EmptyProjectDeduction=100`、`NothingVisibleDeduction=50`、`MissingAssetDeduction=20`（cap 40）、`OrphanAssetDeduction=2`（cap 10）、`UnnamedLayerDeduction=2`（cap 10）、`UnresolvedMediaDeduction=15`（cap 30）、`CoverageDeduction=20`、`UntitledProjectName`、清单名截到 200 字符 |
| `Core/Editing/ColorBlindnessSimulationLibrary.cs` | `ColorVisionMode.All`（`protanopia`/`deuteranopia`/`tritanopia`/`achromatopsia`）、`MinimumSeverity=0`、`MaximumSeverity=1`、`DefaultSeverity=1`、`WcagAaNormalTextMinimum=4.5`、`WcagAaaNormalTextMinimum=7`、`WcagAaLargeTextMinimum=3`、`WcagAaaLargeTextMinimum=4.5`、`WcagLargeTextPoints=18`、`WcagLargeTextBoldPoints=14`、`PreviewLayerNamePrefix="ColorVision"` |
| `Core/Editing/ImageSharpenAndDenoiseLibrary.cs` | `UnsharpMode="unsharp"`、`DenoiseMode="denoise"`、`ClarityMode="clarity"`、`MinAmount=0`/`MaxAmount=5`/`DefaultAmount=1`、`MinStrength=0`/`MaxStrength=3`/`DefaultStrength=.35`、`MinRadiusPx=1`/`MaxRadiusPx=64`/`DefaultUnsharpRadiusPx=1`/`DefaultClarityRadiusPx=3`、`MinThreshold=0`/`MaxThreshold=255`/`DefaultThreshold=4` |
| `Core/Editing/TimelineMarkerAndNoteLibrary.cs` | `Categories`（`Review`/`Vfx`/`Audio`/`Todo`）、`MaxNotes=256`、`MaxTitleLength=500`、`MaxBodyLength=8000`、`MaxOwnerLength=200`、`MarkerLayerName="Review Notes"`、`StorageKey="compositorReviewNotes"`、`StorageVersion=1` |
| `Core/Editing/SmartCropAndRuleOfThirdsLibrary.cs` | `CompositionModes`（5 个）、`DefaultCompositionMode="rule-of-thirds-right"`、`DefaultTargetHeightFraction=.72`、`DefaultAlphaThreshold=16`、`LuminanceSalienceThreshold=24`、`GoldenSection`/`GoldenInset`、`MaximumPlacementOffset=1000000` |
| `Core/Audio/AudioEqAndLimiterLibrary.cs` | `PresetNames`（5 个）、`MinSampleRate=8000`/`MaxSampleRate=192000`、`MinChannels=1`/`MaxChannels=2`、`MinQ=.1`/`MaxQ=16`/`ButterworthQ=.7071067811865476`、`MinGainDb=-24`/`MaxGainDb=24`、`KneeRangeDb=6`、`MinCeilingDbfs=-24`/`MaxCeilingDbfs=0`/`DefaultCeilingDbfs=-.5`、`MinDriveGain=.0625`/`MaxDriveGain=64`/`DefaultDriveGain=1`、`NyquistLimit(rate)=rate*.49` |
| `Core/Export/ProjectBackupAndVersionLibrary.cs` | `DefaultMaxRetainedBackups=10`、`MinimumRetainedBackups=1`、`MaximumRetainedBackups=1000`、`MaxLabelLength=120`、`MetadataFileName=".backup.json"`、`TimestampFormat="yyyyMMdd-HHmmss-fff"`、`CreateBackupAsync`/`ListBackupsAsync`/`RestoreBackupAsync`/`ProjectBackupEntry` |
| `Core/Audio/AudioPitchAndSpeedLibrary.cs` | `MinSpeedRatio=.25`/`MaxSpeedRatio=4`、`MinRepeatCount=1`/`MaxRepeatCount=1000`、`MinCrossfadeSeconds=0`/`MaxCrossfadeSeconds=10`/`DefaultCrossfadeSeconds=.02`、`DefaultSilenceThresholdLinear=.005`、`ResampleSpeedWav`/`ReverseWav`/`LoopSeamlessWav`/`TrimSilenceEdgesWav`、`AudioResampleInterpolation` |
| `Core/Editing/VignetteAndFilmFrameLibrary.cs` | `MinimumClipFrames=2`、`DefaultTargetAspect=2.39`、`MinTargetAspect=1`/`MaxTargetAspect=4`、`DefaultOpenFrames=18`、`MinOpenFrames=1`/`MaxOpenFrames=240`、`DefaultSprocketCount=8`、`MinSprocketCount=2`/`MaxSprocketCount=24`、`DefaultBorderFraction=.06`、`MinBorderFraction=.01`/`MaxBorderFraction=.25`、`MaxCaptionLength=200`、`MaxLabelLength=24`、`MinimumCanvasSide=16`、`MinimumBorderWidth=3`、角色名 `barTop`/`barBottom`/`filmFrame`/`paperFrame`/`caption`/`hud`/`label` |

---

## §2 注册状态与验证方法 / Registration status

**这一节必须先读。** 截至本手册写入时，`Program.cs` 的 `ToolsList()` 只注册了两个工具族：

```csharp
foreach (var tool in EditorTools())    ((JsonArray)result["tools"]!).Add(tool);  // 39 live tools
foreach (var tool in VideoExportTools())((JsonArray)result["tools"]!).Add(tool); // editor_export_video_hq
```

`CallToolAsync` 里也只有一行专门的离线分发：

```csharp
if (name == VideoExportToolName) return await CallVideoExportAsync(arguments);
if (name.StartsWith("editor_", StringComparison.Ordinal)) return await CallEditorAsync(name, arguments);
```

因此：

| 状态 | 工具 | 调用结果 |
| --- | --- | --- |
| ✅ 已注册、可直接调用 | 6 个基础包工具、39 个 live 工具（含 `editor_cinema_flow`）、`editor_export_video_hq` | 正常执行 |
| ⚠️ 源码已实现、尚未注册（68 个） | `editor_assemble_storyboard`、`editor_import_lyrics`、`editor_time_remap`、`editor_camera_shake`、`editor_glitch_transition`、`editor_manga_overlay`、`editor_optical_flare`、`editor_motion_graphics`、`editor_apply_film_lut`、`editor_synth_sfx`、`editor_motion_shape`、`editor_audit_project_health`、`editor_export_contact_sheet`、`editor_credits_endcard`、`editor_audio_visualizer`、`editor_atmosphere_backdrop`、`editor_mask_reveal`、`editor_mix_audio_tracks`、`editor_apply_style_bundle`、`editor_perspective_showcase`、`editor_apply_expression`、`editor_apply_bezier_curve`、`editor_vector_badge`、`editor_retime_timeline`、**`editor_analog_damage`**、**`editor_reframe_aspect_ratio`**、**`editor_weather_particles`**、**`editor_choreograph_layers`**、**`editor_extract_palette`**、**`editor_lens_optics`**、**`editor_export_edl`**、**`editor_neon_stroke`**、`editor_split_screen`、`editor_motion_path`、`editor_kinetic_title_v2`、`editor_smart_caption`、`editor_procedural_texture`、`editor_project_template`、`editor_color_histogram`、`editor_snapshot_diff`、`editor_batch_render`、`editor_audio_ducking`、`editor_watermark_branding`、`editor_asset_cleanup`、`editor_thumbnail_poster`、`editor_srt_subtitle`、`editor_motion_curve`、`editor_chapter_markers`、`editor_chroma_key`、`editor_scene_transition`、`editor_color_match`、`editor_social_export_preset`、`editor_keyframe_tools`、`editor_layer_align`、`editor_audio_waveform`、`editor_layer_proxy`、`editor_mask_morphology`、`editor_subtitle_style`、`editor_project_manifest_sheet`、`editor_color_accessibility`、`editor_image_enhance`、`editor_timeline_notes`、`editor_smart_crop`、`editor_audio_eq`、`editor_project_backup`、`editor_audio_speed`、`editor_film_frame`、`editor_motion_echo` | `tools/list` 里不出现；直接 `tools/call` 会落到 `CallEditorAsync`，抛 `Unknown editor tool '…'`（JSON-RPC `-32602`） |

数量账（可用来判断构建是否已接入）：

```text
当前构建： 6 基础 + 39 live + 1 导出            = 46 个 tools/list 条目
全部接入： 6 基础 + 39 live + 69 package        = 114 个 tools/list 条目
```

每个新工具文件的类注释都写了接入方式。**其中 57 个工具在独立的 `public static partial class EditorTools`
里**（`editor_apply_film_lut`、`editor_motion_shape`，第 8–11 波的 `editor_export_contact_sheet`、
`editor_credits_endcard`、`editor_audio_visualizer`、`editor_atmosphere_backdrop`、`editor_mask_reveal`、
`editor_mix_audio_tracks`、`editor_apply_style_bundle`、`editor_perspective_showcase`、
`editor_apply_expression`，随之落地的 `editor_apply_bezier_curve`、`editor_vector_badge`、
`editor_retime_timeline`，以及第 12–14 波的 `editor_reframe_aspect_ratio`、`editor_weather_particles`、
`editor_choreograph_layers`、`editor_extract_palette`、`editor_lens_optics`、`editor_export_edl`、
`editor_neon_stroke`，以及第 16–18 波的全部九个 `editor_split_screen`、`editor_motion_path`、`editor_kinetic_title_v2`、`editor_smart_caption`、`editor_procedural_texture`、`editor_project_template`、`editor_color_histogram`、`editor_snapshot_diff`、`editor_batch_render`、`editor_audio_ducking`、`editor_watermark_branding`、`editor_asset_cleanup`、`editor_thumbnail_poster`、`editor_srt_subtitle`、`editor_motion_curve`，第 19–21 波的 `editor_chapter_markers`、`editor_chroma_key`，以及第 22–24 波的 `editor_scene_transition`、`editor_color_match`、`editor_social_export_preset`、`editor_keyframe_tools`、`editor_layer_align`、`editor_audio_waveform`、`editor_layer_proxy`、`editor_mask_morphology`，以及第 25–27 波的
`editor_subtitle_style`、`editor_project_manifest_sheet`、`editor_color_accessibility`、
`editor_image_enhance`、`editor_timeline_notes`、`editor_smart_crop`、`editor_audio_eq`、
`editor_project_backup`、`editor_audio_speed`、`editor_film_frame`，以及第 28–29 波的 `editor_motion_echo`），注册行
**必须带类名限定**；其余 12 个是 `Program` 的部分类（含
`EditorTools.AnalogDamage.cs` 的 `editor_analog_damage`——它的**类是 `Program`**，容易和文件名搞反）。

> **扫描时刻的实际状态.** 69 个 package 工具里只有 `editor_export_video_hq` 进了 `Program.cs`，其余 68 个
> （含第 12–14 波的五个，随后落地的 `editor_lens_optics`、`editor_export_edl`、`editor_neon_stroke`，
> 第 22–24 波的八个，第 25–27 波的十个，以及第 28–29 波的 `editor_motion_echo`）都还是 ⚠️ 未注册、已在本文收录。
> 判断当前真实数量的唯一办法是
> `tools/list`（§81.1）。

```csharp
// EditorTools.FilmLut.cs（类名 EditorTools，非 Program；自己读包、自己写盘）
foreach (var tool in EditorTools.FilmLutTools()) ((JsonArray)result["tools"]!).Add(tool);
if (name == EditorTools.ApplyFilmLutToolName) return await EditorTools.CallApplyFilmLutAsync(arguments);
```

```csharp
// EditorTools.MotionShape.cs（类名 EditorTools；只改内存文档）
foreach (var tool in EditorTools.MotionShapeTools()) ((JsonArray)result["tools"]!).Add(tool);
if (EditorTools.IsMotionShapeTool(name)) return await EditorTools.CallMotionShapeAsync(document, arguments);
```

```csharp
// EditorTools.ContactSheet.cs（类名 EditorTools；自己读包、自己渲染、只写 PNG）
foreach (var tool in EditorTools.ContactSheetTools()) ((JsonArray)result["tools"]!).Add(tool);
if (name == EditorTools.ContactSheetToolName) return await EditorTools.CallExportContactSheetAsync(arguments);
```

> `CallMotionShapeAsync(EditorDocument document, JsonObject arguments)` 接收**已加载的文档**，自身不做
> 读盘/写盘；宿主必须沿用同一套 load → `ProjectValidator.Validate` → 摘要守卫原子保存的流程，
> 否则调用成功但改动丢失（它的回执里也刻意没有 `saved`/`projectPath`）。
> `editor_credits_endcard`、`editor_vector_badge`、`editor_extract_palette` 是同一模式
> （`CallCreditsEndCardAsync(document, arguments)`、`CallVectorBadgeAsync(document, arguments)`、
> `CallPaletteHarmonyAsync(document, arguments)`、`CallChromaKeyAsync(document, arguments)`、
> `CallColorMatchAsync(document, arguments, rewritten)`、`CallLayerAlignAsync(document, arguments)`、
> `CallLayerProxyAsync(document, arguments)`、`CallMaskMorphologyAsync(document, arguments, rewritten)`、
> `EditorTools.CallImageEnhanceAsync(document, arguments, rewritten)`、
> `EditorTools.CallTimelineNotesAsync(document, arguments)`、`EditorTools.CallSmartCropAsync(document, arguments)`），
> 回执同样没有 `saved`/`projectPath`（`editor_chroma_key`、`editor_color_match`、`editor_mask_morphology`、
> `editor_image_enhance` 是例外：它们自己带 `save` 参数并回显 `saved`）。剩下 49 个走包或 WAV：
> 其中 `editor_synth_sfx`、`editor_mix_audio_tracks`、`editor_audio_ducking`、`editor_audio_eq`、
> `editor_audio_speed` 只处理 WAV、连包都不读，`editor_audio_waveform` 只读一个本地 WAV、什么都不写；
> `editor_export_contact_sheet`、`editor_export_edl`、`editor_export_video_hq`、`editor_chapter_markers`、
> `editor_social_export_preset`、`editor_project_manifest_sheet` 只读包、不写包；`editor_project_backup`
> 整包复制/回滚、走的是自己的文件夹而不是 `ProjectStore` 的原子保存；其余 36 个自己读包并自己
> 原子写回（含 `editor_subtitle_style`、`editor_color_accessibility`、`editor_scene_transition`、
> `editor_keyframe_tools` 与 `editor_motion_echo`）。

其余 12 个是 `Program` 的部分类，注册行不带类名：

```csharp
// in ToolsList(), after the VideoExportTools loop:
foreach (var tool in StoryboardTools()) ((JsonArray)result["tools"]!).Add(tool);

// in CallToolAsync(), before the editor_ fallback:
if (name == StoryboardToolName) return await CallStoryboardAsync(arguments);
```

按文件对应的方法名：

| 工具常量 | 枚举方法 | 分发方法 |
| --- | --- | --- |
| `StoryboardToolName` | `StoryboardTools()` | `CallStoryboardAsync` |
| `ImportLyricsToolName` | `LyricsImportTools()` | `CallImportLyricsAsync` |
| `TimeRemapToolName` | `TimeRemapTools()` | `CallTimeRemapAsync` |
| `CameraShakeToolName` | `CameraShakeTools()` | `CallCameraShakeAsync` |
| `GlitchTransitionToolName` | `GlitchTransitionTools()` | `CallGlitchTransitionAsync` |
| `MangaOverlayToolName` | `MangaOverlayTools()` | `CallMangaOverlayAsync` |
| `OpticalFlareToolName` | `OpticalFlareTools()` | `CallOpticalFlareAsync` |
| `MotionGraphicsToolName` | `MotionGraphicsTools()` | `CallMotionGraphicsAsync` |
| `EditorTools.ApplyFilmLutToolName` | `EditorTools.FilmLutTools()` | `EditorTools.CallApplyFilmLutAsync` |
| `SfxSynthToolName` | `SfxSynthTools()` | `CallSfxSynthAsync` |
| `EditorTools.MotionShapeToolName` | `EditorTools.MotionShapeTools()` | `EditorTools.CallMotionShapeAsync(document, arguments)` |
| `EditorTools.ContactSheetToolName` | `EditorTools.ContactSheetTools()` | `EditorTools.CallExportContactSheetAsync(arguments)` |
| `EditorTools.CreditsEndCardToolName` | `EditorTools.CreditsEndCardTools()` | `EditorTools.CallCreditsEndCardAsync(document, arguments)` |
| `EditorTools.AudioVisualizerToolName` | `EditorTools.AudioVisualizerTools()` | `EditorTools.CallAudioVisualizerAsync(arguments)` |
| `EditorTools.AtmosphereBackdropToolName` | `EditorTools.AtmosphereBackdropTools()` | `EditorTools.CallAtmosphereBackdropAsync(arguments)` |
| `EditorTools.MaskRevealToolName` | `EditorTools.MaskRevealTools()` | `EditorTools.CallMaskRevealAsync(arguments)` |
| `EditorTools.MixAudioTracksToolName` | `EditorTools.AudioMixTools()` | `EditorTools.CallAudioMixAsync(arguments)` |
| `EditorTools.ApplyStyleBundleToolName` | `EditorTools.StyleBundleTools()` | `EditorTools.CallApplyStyleBundleAsync(arguments)` |
| `EditorTools.PerspectiveShowcaseToolName` | `EditorTools.PerspectiveShowcaseTools()` | `EditorTools.CallPerspectiveShowcaseAsync(arguments)` |
| `EditorTools.ExpressionToolName` | `EditorTools.ExpressionTools()` | `EditorTools.CallApplyExpressionAsync(arguments)` |
| `EditorTools.ApplyBezierCurveToolName` | `EditorTools.BezierEasingTools()` | `EditorTools.CallApplyBezierCurveAsync(arguments)` |
| `EditorTools.VectorBadgeToolName` | `EditorTools.VectorBadgeTools()` | `EditorTools.CallVectorBadgeAsync(document, arguments)` |
| `EditorTools.TimelineRetimeToolName` | `EditorTools.TimelineRetimeTools()` | `EditorTools.CallTimelineRetimeAsync(arguments)` |
| `DiagnosticsToolName` | `DiagnosticsTools()` | `CallAuditProjectHealthAsync` |
| `AnalogDamageToolName` | `AnalogDamageTools()` | `CallAnalogDamageAsync` |
| `EditorTools.AspectReframeToolName` | `EditorTools.AspectReframeTools()` | `EditorTools.CallReframeAspectRatioAsync(arguments)` |
| `EditorTools.WeatherParticlesToolName` | `EditorTools.WeatherParticlesTools()` | `EditorTools.CallWeatherParticlesAsync(arguments)` |
| `EditorTools.ChoreographLayersToolName` | `EditorTools.ChoreographyTools()` | `EditorTools.CallChoreographLayersAsync(arguments)` |
| `EditorTools.PaletteHarmonyToolName` | `EditorTools.PaletteHarmonyTools()` | `EditorTools.CallPaletteHarmonyAsync(document, arguments)` |
| `EditorTools.LensOpticsToolName` | `EditorTools.LensOpticsTools()` | `EditorTools.CallLensOpticsAsync(arguments)` |
| `EditorTools.EdlToolName` | `EditorTools.EdlTools()` | `EditorTools.CallExportEdlAsync(arguments)` |
| `EditorTools.NeonStrokeToolName` | `EditorTools.NeonStrokeTools()` | `EditorTools.CallNeonStrokeAsync(arguments)` |
| `EditorTools.SplitScreenToolName` | `EditorTools.SplitScreenTools()` | `EditorTools.CallSplitScreenAsync(arguments)` |
| `EditorTools.MotionPathToolName` | `EditorTools.MotionPathTools()` | `EditorTools.CallMotionPathAsync(arguments)` |
| `EditorTools.KineticTitleV2ToolName` | `EditorTools.KineticTitleV2Tools()` | `EditorTools.CallKineticTitleV2Async(document, arguments)` |
| `EditorTools.SmartCaptionToolName` | `EditorTools.SmartCaptionTools()` | `EditorTools.CallSmartCaptionAsync(document, arguments)` |
| `EditorTools.ProceduralTextureToolName` | `EditorTools.ProceduralTextureTools()` | `EditorTools.CallProceduralTextureAsync(arguments)` |
| `EditorTools.ProjectTemplateToolName` | `EditorTools.ProjectTemplateTools()` | `EditorTools.CallProjectTemplateAsync(arguments)` |
| `EditorTools.ColorHistogramToolName` | `EditorTools.ColorHistogramTools()` | `EditorTools.CallColorHistogramAsync(document, arguments)` |
| `EditorTools.SnapshotDiffToolName` | `EditorTools.SnapshotDiffTools()` | `EditorTools.CallSnapshotDiffAsync(arguments)` |
| `EditorTools.BatchRenderToolName` | `EditorTools.BatchRenderTools()` | `EditorTools.CallBatchRenderAsync(arguments)` |
| `EditorTools.AudioDuckingToolName` | `EditorTools.AudioDuckingTools()` | `EditorTools.CallAudioDuckingAsync(arguments)` |
| `EditorTools.WatermarkBrandingToolName` | `EditorTools.WatermarkBrandingTools()` | `EditorTools.CallWatermarkBrandingAsync(document, arguments)` |
| `EditorTools.AssetCleanupToolName` | `EditorTools.AssetCleanupTools()` | `EditorTools.CallAssetCleanupAsync(document, arguments)` |
| `EditorTools.ThumbnailPosterToolName` | `EditorTools.ThumbnailPosterTools()` | `EditorTools.CallThumbnailPosterAsync(document, arguments)` |
| `EditorTools.SrtSubtitleToolName` | `EditorTools.SrtSubtitleTools()` | `EditorTools.CallSrtSubtitleAsync(document, arguments)` |
| `EditorTools.MotionCurveToolName` | `EditorTools.MotionCurveTools()` | `EditorTools.CallMotionCurveAsync(arguments)` |
| `EditorTools.ChapterMarkersToolName` | `EditorTools.ChapterMarkerTools()` | `EditorTools.CallChapterMarkersAsync(arguments)` |
| `EditorTools.ChromaKeyToolName` | `EditorTools.ChromaKeyTools()` | `EditorTools.CallChromaKeyAsync(document, arguments)` |
| `EditorTools.SceneTransitionToolName` | `EditorTools.SceneTransitionTools()` | `EditorTools.CallSceneTransitionAsync(arguments)` |
| `EditorTools.ColorMatchToolName` | `EditorTools.ColorMatchTools()` | `EditorTools.CallColorMatchAsync(document, arguments, rewritten)` |
| `EditorTools.SocialExportPresetToolName` | `EditorTools.SocialExportPresetTools()` | `EditorTools.CallSocialExportPresetAsync(arguments)` |
| `EditorTools.KeyframeToolsName`（**没有 `ToolName` 后缀**） | `EditorTools.KeyframeTools()` | `EditorTools.CallKeyframeToolsAsync(arguments)` |
| `EditorTools.LayerAlignToolName` | `EditorTools.LayerAlignTools()` | `EditorTools.CallLayerAlignAsync(document, arguments)` |
| `EditorTools.AudioWaveformToolName` | `EditorTools.AudioWaveformTools()` | `EditorTools.CallAudioWaveformAsync(arguments)` |
| `EditorTools.LayerProxyToolName` | `EditorTools.LayerProxyTools()` | `EditorTools.CallLayerProxyAsync(document, arguments)` |
| `EditorTools.MaskMorphologyToolName` | `EditorTools.MaskMorphologyTools()` | `EditorTools.CallMaskMorphologyAsync(document, arguments, rewritten)` |
| `EditorTools.SubtitleStyleToolName` | `EditorTools.SubtitleStyleTools()` | `EditorTools.CallSubtitleStyleAsync(arguments)` |
| `EditorTools.ProjectManifestSheetToolName` | `EditorTools.ProjectManifestSheetTools()` | `EditorTools.CallProjectManifestSheetAsync(arguments)` |
| `EditorTools.ColorAccessibilityToolName` | `EditorTools.ColorAccessibilityTools()` | `EditorTools.CallColorAccessibilityAsync(arguments)` |
| `EditorTools.ImageEnhanceToolName` | `EditorTools.ImageEnhanceTools()` | `EditorTools.CallImageEnhanceAsync(document, arguments, rewritten)` |
| `EditorTools.TimelineNotesToolName` | `EditorTools.TimelineNoteTools()` | `EditorTools.CallTimelineNotesAsync(document, arguments)` |
| `EditorTools.SmartCropToolName` | `EditorTools.SmartCropTools()` | `EditorTools.CallSmartCropAsync(document, arguments)` |
| `EditorTools.AudioEqToolName` | `EditorTools.AudioEqTools()` | `EditorTools.CallAudioEqAsync(arguments)` |
| `EditorTools.ProjectBackupToolName` | `EditorTools.ProjectBackupTools()` | `EditorTools.CallProjectBackupAsync(arguments)` |
| `EditorTools.AudioSpeedToolName` | `EditorTools.AudioSpeedTools()` | `EditorTools.CallAudioSpeedAsync(arguments)` |
| `EditorTools.MotionEchoToolName` | `EditorTools.MotionEchoTools()` | `EditorTools.CallMotionEchoAsync(arguments)` |

**验证方法（30 秒）/ How to verify:**

```text
1. dotnet build Windows\tools\Compositor.Mcp\Compositor.Mcp.csproj
2. 连上 MCP，发 {"jsonrpc":"2.0","id":1,"method":"tools/list"}
3. 数工具：当前构建 46，全部接入后 114
4. 任一未注册工具调用返回 -32602 Unknown editor tool = 状态与上表一致
```

> 中文提示：本文档只描述源码中的工具契约（schema），并**明确区分**"已注册"与"已实现待接入"。不要根据
> 本文假设某个未注册工具已经能跑通；先看 `tools/list` 的返回。
>
> English: this manual documents the contract that exists in source and marks the registration gap
> explicitly. Never assume a ⚠️ tool answers until `tools/list` shows it.

---

## §3 通用调用约定 / Call conventions

### 3.1 外层信封 / Envelope

所有调用都是 MCP `tools/call` 的 `arguments` 对象，本文示例统一写作：

```json
{ "tool": "editor_example", "arguments": { } }
```

它对应 JSON-RPC：

```json
{ "jsonrpc": "2.0", "id": 7, "method": "tools/call",
  "params": { "name": "editor_example", "arguments": { } } }
```

### 3.2 Live 工具自动追加的三个参数 / Implicit live parameters

`EditorTools.cs` 里的 `Tool()` 辅助函数给**每个** live 工具追加了 `appPid`，给**每个 mutating** 工具再追加
`documentToken` 和 `revision`（这两个同时被加进 `required`）：

| 参数 / Field | 类型 | 必填 | 说明 |
| --- | --- | --- | --- |
| `appPid` | integer | 否 | `editor_list` 得到的编辑器进程号。只有一个编辑器在跑时可省略；多于一个时不省略。 |
| `documentToken` | string | 改动型必填 | 最近一次 `editor_state` 返回的精确 token，保护"当前屏幕上那份文档"。 |
| `revision` | integer | 改动型必填 | 最近一次 `editor_state` 的精确 revision；任何一次改动后必须重新读 state，旧 revision 会被拒绝。 |

`editor_batch` 算**一次**改动：一个 batch 只消耗一个 revision，并贡献一个 Undo 步骤。

> Package 工具（§6–§74）**不**接受上面三个参数，它们不连编辑器。

### 3.3 只读 vs 改动 / Read-only versus mutating

| 类别 | 例子 | 是否需要 token/revision |
| --- | --- | --- |
| live 只读 | `editor_list`、`editor_state`、`editor_preview` | 否 |
| live 改动 | `editor_layer_*`、`editor_text`、`editor_timeline`、`editor_batch`、`editor_cinema_flow` | 是 |
| package 工具 | §6–§74 的 69 个 + 六个基础包工具 | 不适用 |

### 3.4 摘要守卫 / Digest guard

Package 工具写盘前比对"客户端上次确认过的磁盘摘要"。若期间有别人（编辑器窗口、另一个会话）改过包：

```json
{ "error": { "code": -32000,
  "message": "… Something else wrote the project; call get_project_state to see it and repeat the change against what you now have." } }
```

中文：这不是你参数写错，是包在磁盘上变了。正确恢复动作 = 重新 `open_project`（或 `get_project_state`）读回
现状，然后基于新状态重发；**不要**盲目重试同一条调用。写盘是原子的：失败不会留半个包。

### 3.5 错误码 / Error codes

| 码 | 含义 | 你该做什么 |
| --- | --- | --- |
| `-32700` | 该行不是合法 JSON（`id` 为 null） | 修客户端编码 |
| `-32601` | 方法不存在（只支持 `initialize`、`ping`、`tools/list`、`tools/call`） | 改方法名 |
| `-32602` | 参数/工具名问题（缺参数、类型错、未知工具、范围越界） | 按 message 改参数后重发 |
| `-32000` | 文件或工程状态问题（`IOException`、`ProjectFormatException`、`ProjectConflictException`） | 修路径/工程，或重读状态 |
| `-32603` | 未预期故障 | 看服务 stderr |

### 3.6 两种会话形态 / Two session shapes

```text
离线（本手册主体）:  open_project  →  package 工具（可反复）           →  editor_export_video_hq
live（真实编辑器）:  editor_list   →  editor_state（拿 token+rev）     →  editor_* 改动 → editor_state
```

`open_project` 只影响服务进程里的包路径；live 工具完全不同路，不需要它。几个已知例外：
`editor_apply_film_lut` 的 `projectPath` 是**必填参数**（不回落到已打开的包），`editor_synth_sfx` /
`editor_mix_audio_tracks` / `editor_audio_ducking` / `editor_audio_eq` / `editor_audio_speed` 干脆不读包
（只处理 WAV），`editor_audio_waveform` 只读一个本地 `.wav`，`editor_social_export_preset` 的 `list` 与
`ffmpeg_args` 连包都不碰（只有 `audit` 要 `projectPath`），`editor_project_manifest_sheet` 与
`editor_project_backup` 也**只**认显式路径（不回落）。其余 package 工具——包括 `editor_motion_shape`、
`editor_color_match`、`editor_layer_align`、`editor_layer_proxy`、`editor_mask_morphology`、
`editor_image_enhance`、`editor_timeline_notes` 与 `editor_smart_crop`——都需要先 `open_project`。

---

## §4 全局上限 / Global limits

| 常量 | 值 | 作用 |
| --- | --- | --- |
| `ProjectTimeline.MaxFrames` | 216000 | 时间线总帧数上限（约 60 分钟 @60fps） |
| `ProjectTimeline.MaxKeyframes` | 40000 | 每轨关键帧上限；变速/抖动/歌词都受此约束 |
| `Limits.MaxSide` | 30000 | 画布单边像素上限 |
| `Limits.MaxSurfacePixels` | 200000000 | 单图层表面像素上限 |
| `Limits.MaxLayers` | 10000 | 工程图层总数上限 |
| `Limits.ManifestMaxBytes` | 4 MiB | manifest.json 上限 |
| `ContactSheetExporter.MaxCellsPerAxis` | 32 | 接触表每个方向的格数上限（`sampleCount` ≤ 32×32 = 1024） |
| `ContactSheetExporter.MinCellSide` | 8 | 单格最小边长（像素） |
| `CreditsAndEndCardLibrary.MinimumClipFrames` | 2 | 片尾/水印/片尾卡的最短窗口 |
| `CreditsAndEndCardLibrary.MaxCreditsEntries` | 40 | 演职员表条数上限 |
| `CreditsAndEndCardLibrary.MaxTextLength` | 200 | 片尾标题 / 水印 / 片尾卡文案的字符上限 |
| `AudioVisualizerLibrary.MaxVisualizerFrames` | 600 | 单次可视化最多帧数 |
| `AtmosphereBackdropLibrary.MinimumClipFrames` | 2 | 氛围板最短窗口（`startFrame` ≤ 216000−2） |
| `MaskRevealLibrary.MaxDurationFrames` | 240 | 单次揭示最长帧数（每帧一块画布大小的板子） |
| `AudioMixLibrary.MaxTracks` | 64 | 单次混音轨道数上限 |
| `AudioMixLibrary.MaxMixSeconds` | 600 | 混音成品最长秒数（也是 `overlapSec` 上限） |
| `AudioMixLibrary.MaxSourceSampleRate` | 384000 | 源 WAV 采样率上限（成品最高 192 kHz） |
| `AudioMixLibrary.MaxWavBytes` | 512 MiB | 单个源 WAV 字节上限 |
| `PerspectiveShowcaseLibrary.MaxCarouselLayers` | 16 | 环形轮播卡片数上限（下限 2） |
| `AnimationExpressionLibrary.MaxExpressionFrames` | 2000 | 单次表达式烘焙的帧数上限（`bounce` 掉落段 ≤ 480） |
| `CubicBezierEasingLibrary.MaxCurveFrames` | 2000 | 单次贝塞尔曲线段的帧数上限 |
| `VectorBadgeLibrary.MinimumClipFrames` | 2 | 矢量徽章的最短窗口 |
| `VectorBadgeLibrary.MinimumSizeFraction` / `MaximumSizeFraction` | 0.05 / 0.95 | 徽章直径占短边比例的上下限 |
| `TimelineRetimeLibrary.MinFramesPerSecond` / `MaxFramesPerSecond` | 1 / 120 | 重定时可换的帧率区间 |
| `TimelineRetimeLibrary.MinSpeedMultiplier` / `MaxSpeedMultiplier` | 0.125 / 8 | 重定时可换的整片速度区间 |
| `TransitionPackLibrary.MinDurationFrames` / `MaxDurationFrames` | 3 / 240 | 双镜转场窗口长度区间（`dip_to_color` 默认 16、`whip_push` 14、`zoom_punch` 14、`cross_dissolve` 18） |
| `TransitionPackLibrary.MinPeakScale` / `MaxPeakScale` | 1.05 / 4.0 | `zoom_punch` 的交接放大倍数区间（默认 1.45） |
| `LayerAlignmentAndDistributeLibrary.MaxLayers` / `MaxColumns` | 256 / 256 | 一次对齐/分布/网格可处理的图层与列数上限 |
| `LayerAlignmentAndDistributeLibrary.MinCellPx` | 1 | 网格单格最小边长；`paddingPx`/`gutterPx` 再大也不能把格子压到 0 |
| `KeyframeCleanupAndQuantizeLibrary.MinGridStepFrames` | 1 | `quantize` 的网格宽度下限（上限是 `ProjectTimeline.MaxFrames`） |
| `KeyframeCleanupAndQuantizeLibrary.MinTimeScale` / `MaxTimeScale` | 0.125 / 8 | `stretch` 的倍率区间 |
| `AudioWaveformEnvelopeLibrary.MaxBucketCount` | 20000 | 波形列数上限（默认 400；帧数少于列数时改为每帧一列） |
| `AudioWaveformEnvelopeLibrary.MaxFps` | 240 | `detect_silence` 可投射的帧率上限（下限 1，默认 60） |
| `AudioWaveformEnvelopeLibrary.MaxMinSilenceSeconds` | 600 | 最短停顿参数的上限（默认 0.35 s） |
| `LayerProxyAndDownscaleLibrary.DefaultWidthThresholdPx` | 1920 | 代理阈值默认值；`scaleFactor` 必须是 0 到 1 之间 |
| `SubtitleStylePresetLibrary.MinFontSize` / `MaxFontSize` | 12 / 260 | 字幕皮肤写出的字号区间（皮肤比例 × 画布高度后再夹取） |
| `ProjectMetadataAndCreditsAuditLibrary.MaximumReadinessScore` | 100 | 交付就绪分上限；`ReadyScore=90`、`NeedsReviewScore=70` 是分档线 |
| `ProjectMetadataAndCreditsAuditLibrary.MissingAssetDeduction` / `OrphanAssetDeduction` / `UnnamedLayerDeduction` / `UnresolvedMediaDeduction` / `CoverageDeduction` | 20 / 2 / 2 / 15 / 20 | 交付清单的扣分项（各有上限 40 / 10 / 10 / 30 / 20） |
| `ColorBlindnessSimulationLibrary.MinimumSeverity` / `MaximumSeverity` | 0 / 1 | 色觉模拟强度区间；`DefaultSeverity=1` |
| `ColorBlindnessSimulationLibrary.WcagAaNormalTextMinimum` / `WcagAaaNormalTextMinimum` / `WcagAaLargeTextMinimum` | 4.5 / 7 / 3 | WCAG 2.1 对比度门槛（大字 AAA 是 4.5，大字判定 ≥18 pt 或 ≥14 pt 粗体） |
| `ImageSharpenAndDenoiseLibrary.MinAmount` / `MaxAmount` / `MinStrength` / `MaxStrength` | 0 / 5 / 0 / 3 | 锐化量与清晰度强度的拒绝边界（默认 1 与 0.35） |
| `ImageSharpenAndDenoiseLibrary.MinRadiusPx` / `MaxRadiusPx` / `MinThreshold` / `MaxThreshold` | 1 / 64 / 0 / 255 | 锐化半径（默认 unsharp 1、clarity 3）与阈值（默认 4） |
| `TimelineMarkerAndNoteLibrary.MaxNotes` / `MaxTitleLength` / `MaxBodyLength` / `MaxOwnerLength` | 256 / 500 / 8000 / 200 | 审片批注的条数与字段上限 |
| `SmartCropAndRuleOfThirdsLibrary.DefaultTargetHeightFraction` | 0.72 | 主体占画布高度的默认比例；`targetHeightFraction` 必须落在 (0, 1] |
| `AudioEqAndLimiterLibrary.MinSampleRate` / `MaxSampleRate` | 8000 / 192000 | EQ/限幅的采样率区间（`response` 也按它校验） |
| `AudioEqAndLimiterLibrary.MinQ` / `MaxQ` / `MinGainDb` / `MaxGainDb` | 0.1 / 16 / −24 / 24 | 手工 biquad 的共振与增益区间 |
| `AudioEqAndLimiterLibrary.MinCeilingDbfs` / `MaxCeilingDbfs` / `MinDriveGain` / `MaxDriveGain` | −24 / 0 / 0.0625 / 64 | 限幅器的 ceiling（默认 −0.5）与驱动增益（默认 1）；膝在 ceiling 下方 6 dB |
| `ProjectBackupAndVersionLibrary.MaximumRetainedBackups` / `MaxLabelLength` | 1000 / 120 | 里程碑保留数上限（默认 10、下限 1）与标签字符上限（超长拒绝，不截断） |
| `AudioPitchAndSpeedLibrary.MinSpeedRatio` / `MaxSpeedRatio` | 0.25 / 4 | `editor_audio_speed` 的变速区间（默认 1） |
| `AudioPitchAndSpeedLibrary.MaxRepeatCount` / `MaxCrossfadeSeconds` | 1000 / 10 | 循环份数上限（默认 2、下限 1）与接缝淡化上限（默认 0.02 s） |
| `MotionEchoTrailLibrary.MinEchoCount` / `MaxEchoCount` / `MinCopyCount` / `MaxCopyCount` | 1 / 24 / 1 / 24 | 残影副本数（`echoCount`）与冲击环数（`copyCount`）的区间（默认都是 4） |
| `MotionEchoTrailLibrary.MinFrameDelay` / `MaxFrameDelay` | 1 / 60 | 相邻残影的间隔帧数（默认 2）；一份都不许落在镜头之外 |
| `MotionEchoTrailLibrary.MinDecayFactor` / `MaxDecayFactor` | .05 / 1 | 逐份不透明度的衰减比例（默认 .65；1 = 一样亮的一摞） |
| `MotionEchoTrailLibrary.MinOpacity` / `MaxOpacity` | .01 / 1 | `chromaticGhost` 的 `opacity`（默认 .45）与 `zoomBurst` 的 `startOpacity`（默认 .5）共用的区间 |
| `MotionEchoTrailLibrary.MinScaleStep` / `MaxScaleStep` / `ZoomBurstDecay` | .01 / 2 / .82 | 每环放大量（默认 .08）与每向外一圈保留的不透明度 `.82` |

帧率约定：`editor_timeline` 设置 1–120 fps（默认 24）；`editor_assemble_storyboard` 默认 60 fps；
`editor_export_video_hq` 默认 30 fps 输出但可 1–120；`editor_synth_sfx` 的采样率默认 48000 Hz，可选 8000–
192000 中的若干档。

---

## §5 全工具清单 / Full tool index

**本版收录 114 条**（最后一次复核 2026-12-05 23:35）：6 个基础包工具 + 39 个 live 工具 + **69 个 package 工具**。
目录里**每一个** `EditorTools*.cs` 都已收录，§5.3 的 69 行与 §6–§74 的 69 节一一对应。工具面仍可能
继续增长，所以**以 `tools/list` 的实际条目为准**（重扫命令见 §81.1）。

"路由"列：`--` = 服务进程离线（package），`live` = 命名管道连窗口。`✅` = 当前构建已注册，`⚠️` = 已实现待接入（见 §2）。

### 5.1 基础包工具（6，`--`，✅）

| 工具 | 用途（中） | What it does (en) |
| --- | --- | --- |
| `open_project` | 打开 `.comp` 包，唯一必填参数 `path` | Open a package folder containing `manifest.json` |
| `get_project_state` | 读画布尺寸与全部图层（UUID、名称、变换、显隐、不透明度、混合、父级） | Describe the open project with layer UUIDs |
| `add_layer` | 新增图层（可给 `pngPath`），保存 | Add a layer above the active one, save |
| `replace_layer_image` | 替换图层像素，保留 UUID 与变换 | Replace a layer's pixels, keep identity |
| `update_manifest` | 改图层属性（名称/显隐/不透明度/混合/原点/尺寸/旋转/父级） | Edit layer records, save |
| `export_image` | 导出 PNG/JPEG | Flatten and export a still |

### 5.2 Live 工具（39，`live`，✅）

| 工具 | 用途（中） | What it does (en) |
| --- | --- | --- |
| `editor_list` | 列出运行中的编辑器 PID | List editor processes |
| `editor_state` | 读 token/revision/图层/选区/撤销/AI 状态 | Read live document state |
| `editor_puppet` | 自由图钉 + v20 双骨 IK（bind/skeleton/bones/keyframe/…） | Free pins, v20 IK chains, gesture presets |
| `editor_shot` | 把独立保存的镜头 `.comp` 插入时间线或替换同长分组 | Insert or replace a saved shot |
| `editor_library` | 本地原生素材库：list/publish/newSequence/insert/openOriginal | Shared native design library |
| `editor_web_scene` | 可编辑 HTML/CSS/SVG/Canvas 图层 | Editable web scene layer |
| `editor_media` | 视频/音频导入、剪辑、拆分、音频增益、MP4 导出 | Local video/audio editing |
| `editor_timeline` | 关键帧、片段、seek、preview、attachPin | Animation and clip authoring |
| `editor_motion_effects` | 元素级 shake/trail/morph 与 MV 预设 | Per-element motion effects and presets |
| `editor_preview` | 返回 PNG 预览（canvas/result/original/layer/mask） | Bounded PNG preview |
| `editor_mask` | 蒙版绘制/羽化/扩展/收缩/反相/导入 | Raster mask refinement |
| `editor_mask_color` | 按颜色范围生成蒙版 | Color-range mask |
| `editor_trim_layer` | 裁掉透明边距 | Trim transparent margins |
| `editor_layer_select` | 选中图层 | Select a layer |
| `editor_layer_import` | 导入本地 PNG（含 agent 自产图） | Import a PNG as a layer |
| `editor_layer_import_svg` | 用 SVG 代码/文件生成透明栅格 | Model-authored SVG import |
| `editor_layer_transform` | 移动/缩放/旋转图层 | Transform a layer |
| `editor_layer_reorder` | 层级上移/下移/置顶/置底 | Reorder layers |
| `editor_layer_duplicate` | 复制图层 | Duplicate a layer |
| `editor_layer_delete` | 删除图层 | Delete a layer |
| `editor_layer_rename` | 重命名 | Rename a layer |
| `editor_layer_visibility` | 显隐 | Show or hide |
| `editor_layer_opacity` | 不透明度 0–1 | Set opacity |
| `editor_layer_blend` | 混合模式 | Set blend mode |
| `editor_select` | 矩形/椭圆/多边形/PNG/对象选择 | Selection authoring |
| `editor_text` | 可编辑文本 | Editable text |
| `editor_adjustment` | 调整层/创意特效层（Bloom…FilmBurn 等） | Adjustment and creative effect layers |
| `editor_layout` | 分组/取消分组/对齐/分布/裁剪 | Group, align, distribute, crop |
| `editor_batch` | 1–32 条本地命令原子执行 = 一次 Undo | Atomic batch of local commands |
| `editor_ai_prepare` | 准备外部 AI 编辑（导出输入 PNG + 蒙版） | Prepare an external-agent edit |
| `editor_ai_import` | 导回外部 AI 结果 | Import the external result |
| `editor_ai_start` | 用编辑器自身 API/账号发起 AI 请求（会上传、可能计费） | Start an in-editor AI request |
| `editor_ai_accept` | 接受候选为普通图层 | Accept a candidate |
| `editor_ai_cancel` | 取消/丢弃候选 | Cancel or discard |
| **`editor_cinema_flow`** | **AE 变速曲线 / 匹配剪辑 / 视差窗 / 宽银幕 / 18 个导演动作** | **CinemaFlow director actions (§75)** |
| `editor_history` | 撤销/重做一步 | Undo or redo |
| `editor_save` | 保存当前文档 | Save the document |
| `editor_open` | 打开另一个 `.comp` | Open another package |
| `editor_export` | 导出 PNG（可 `sourcePixels`） | Export a still |

### 5.3 本手册新增工具（69）

下表 69 个工具里有 20 个作用于**已加载的内存文档**而不是包本身（参数里没有 `projectPath`）：`editor_motion_shape`、
`editor_credits_endcard`、`editor_vector_badge`、`editor_extract_palette`、`editor_kinetic_title_v2`、
`editor_smart_caption`、`editor_color_histogram`、`editor_watermark_branding`、`editor_asset_cleanup`、
`editor_thumbnail_poster`、`editor_srt_subtitle`、`editor_chroma_key`、`editor_color_match`、
`editor_layer_align`、`editor_layer_proxy`、`editor_mask_morphology`、`editor_image_enhance`、
`editor_timeline_notes`、`editor_smart_crop`、`editor_film_frame`。
其中 4 个自带 `save` 与 `saved` 回显（`editor_chroma_key`、`editor_color_match`、`editor_mask_morphology`、
`editor_image_enhance`）；`editor_layer_proxy` 用 `applied` 表达"改了没有"，`editor_layer_align` 用
`movedLayerCount`，`editor_timeline_notes` 与 `editor_smart_crop` 的回执**没有** `saved`。
剩下 49 个走包或 WAV：`editor_synth_sfx`、`editor_mix_audio_tracks`、`editor_audio_ducking`、
`editor_audio_eq`、`editor_audio_speed` 只处理 WAV、连包都不读；`editor_audio_waveform` 只读一个本地
WAV、什么都不写；`editor_export_contact_sheet`、`editor_export_edl`、`editor_export_video_hq`、
`editor_chapter_markers`、`editor_social_export_preset`、`editor_project_manifest_sheet` 只读包、不写包；
`editor_project_backup` 整包复制/回滚（不走 `ProjectStore` 的原子保存）；其余 36 个自己读包并自己原子写回
（`editor_motion_echo` 是其中之一：读包、在内存里加残影、带摘要守卫原子写回）。

| 工具 | 状态 | 用途（中） | What it does (en) |
| --- | --- | --- | --- |
| `editor_export_video_hq` | ✅ | 整条时间线 → H.264/AAC MP4，硬件编码 + 60fps 子帧插值 + 快门运动模糊 | Whole-timeline MP4 export |
| `editor_assemble_storyboard` | ⚠️ | 结构化分镜 → 多镜头可导出时间线 | Structured shot list to a finished timeline |
| `editor_import_lyrics` | ⚠️ | SRT/LRC → 可编辑 MV 歌词层 | Subtitle/lyric timeline to editable text |
| `editor_time_remap` | ⚠️ | AE 速度图重定时某图层关键帧 | AE-style speed graph remap |
| `editor_camera_shake` | ⚠️ | 手持/冲击/呼吸三种抖动预设 | Seeded camera shake presets |
| `editor_glitch_transition` | ⚠️ | 5 种 AMV/MV 打击转场 | Five AMV/MV glitch transitions |
| `editor_manga_overlay` | ⚠️ | 集中线/动作线/半调网屏/漫画分格 | Comic-book overlays |
| `editor_optical_flare` | ⚠️ | 变形宽银幕光条/六边形散景/棱镜漏光/追光 | Optical flare artifacts |
| `editor_motion_graphics` | ⚠️ | 下三分之一/取景器 HUD/标注箭头/分裂标题 | Broadcast motion graphics |
| `editor_apply_film_lut` | ⚠️ | 6 个内置电影色调或任意 `.cube` LUT 烘到图层副本 | Film LUT grade onto a layer copy |
| `editor_synth_sfx` | ⚠️ | 程序化音效（轰鸣/甩镜/激光/故障/金属）→ WAV | Procedural cinematic SFX to WAV |
| `editor_motion_shape` | ⚠️ | 冲击波环/锁定准星/进度胶囊/星爆四种形状动效 | Shape-layer motion graphics |
| `editor_audit_project_health` | ⚠️ | 0–100 健康分 + 一键安全修复 | Project health audit and repair |
| `editor_export_contact_sheet` | ⚠️ | 时间线 → 审片接触表 PNG（可加逐帧序列），像素字模盖帧号/时码 | Review contact sheet and frame sequence |
| `editor_credits_endcard` | ⚠️ | 滚动片尾字幕 / 四角水印 / 平台片尾卡（只改内存文档） | Credit roll, watermark and end card |
| `editor_audio_visualizer` | ⚠️ | WAV → 逐帧频谱柱 / 环形放射 / 发光波形 | Audio visualizer from a local WAV |
| `editor_atmosphere_backdrop` | ⚠️ | 赛博网格 / 星野 / 体积烟 / 电影渐变天空四种氛围板 | Procedural atmosphere plates |
| `editor_mask_reveal` | ⚠️ | 圆形 / 斜切 / 百叶 / 双帘 / 星芒五种遮罩揭示 | Five matte reveals |
| `editor_mix_audio_tracks` | ⚠️ | 多轨闪避混音或双文件交叉淡化 → 16-bit 立体声 WAV | Multi-track mix and crossfade |
| `editor_apply_style_bundle` | ⚠️ | 五套一键电影外观（可撤销文件夹，仍可逐层编辑） | One-click cinema style suites |
| `editor_perspective_showcase` | ⚠️ | 3D 漂浮卡 / 环形轮播 / 漫画翻页 | Native 3D perspective showcases |
| `editor_apply_expression` | ⚠️ | wiggle / loopOut / bounce / pendulum / pulseToBpm 烘成关键帧 | AE classic expressions baked to keys |
| `editor_apply_bezier_curve` | ⚠️ | 12 个预设或 4 个控制点的三次贝塞尔速度曲线逐帧烘焙 | Cubic-bezier velocity curve |
| `editor_vector_badge` | ⚠️ | 对话框 / 闪电 / 霓虹胶囊 / 箭头 / 爆炸印章五种 SDF 矢量徽章（只改内存文档） | Anti-aliased vector badges |
| `editor_retime_timeline` | ⚠️ | 整片换帧率（1–120）或在 0.125×–8× 之间变速，秒数守恒 | Whole-project frame-rate and speed retime |
| `editor_analog_damage` | ⚠️ | 16mm 划痕尘点 / CRT 扫描线 / VHS 跟踪失效 / 35mm 片窗晃动四种模拟胶片损伤（作用于已打开的包） | Analog film damage presets |
| `editor_reframe_aspect_ratio` | ⚠️ | 一键换画幅：9:16 / 1:1 / 16:9 / 2.39:1 或任意尺寸，统一缩放不拉伸（可选虚化底图） | One-click aspect-ratio reframe |
| `editor_weather_particles` | ⚠️ | 雨暴 / 飘雪 / 余烬 / 樱花 / 电火花五种原生粒子天气层 | Native particle weather and embers |
| `editor_choreograph_layers` | ⚠️ | 整排图层编排：错峰入场 / 动画网格 / 水平镜像 / 首尾相接镜头 | Layer-stack choreography |
| `editor_extract_palette` | ⚠️ | 提主色 + 互补/三角强调色 + 推荐文字色，可选发布色卡（只改内存文档） | Palette extraction and color harmony |
| `editor_lens_optics` | ⚠️ | 鱼眼 / 边缘色散 / 宽银幕压暗 / 移轴清晰带四种真实镜头光学 | Camera lens optics |
| `editor_export_edl` | ⚠️ | 时间线 → CMX 3600 `.edl` 或 CSV 场记表（只读包，可选落盘） | Edit list (EDL / CSV) export |
| `editor_neon_stroke` | ⚠️ | 贴纸描边 / 霓虹外光 / 漫画投影三种不裁切外沿（生成兄弟层并继承片段） | Non-clipping outer stroke and glow |
| `editor_split_screen` | ⚠️ | 两路对切 / 2×2 反应墙 / 圆角投影画中画 / 中间强调条四种多画面版式 | Multi-picture split layouts |
| `editor_motion_path` | ⚠️ | 二次贝塞尔弧 / 椭圆轨道 / 8 字路径逐帧烘成关键帧（可沿切线转向） | Layer motion paths |
| `editor_kinetic_title_v2` | ⚠️ | 打字机 / 乱码解码 / RGB 抖动 / 逐词弹入四种高燃标题（只改内存文档） | Kinetic titles v2 |
| `editor_smart_caption` | ⚠️ | 电影下三分之一 / 主体标注 / 顶部新闻条 / 逐词点亮四种安全区字幕（只改内存文档） | Safe-area captions |
| `editor_procedural_texture` | ⚠️ | 拉丝金属 / 旧纸 / 漫画网点 / 蓝图四种确定性程序化材质板 | Procedural texture plates |
| `editor_project_template` | ⚠️ | 四套一键工程模板：画布、帧率、安全区参考线与分段标记 | One-click project templates |
| `editor_color_histogram` | ⚠️ | 单帧直方图与曝光判读，可把建议发布成一次 Undo 的调整层（只改内存文档） | Histogram measurement and exposure fix |
| `editor_snapshot_diff` | ⚠️ | 两个状态的结构差分（按 UUID 认图层，只读 `manifest.json`） | Structural snapshot diff |
| `editor_batch_render` | ⚠️ | 有序批量队列：PNG 序列 / 接触表 / MP4，失败不中断整批 | Batch render queue |
| `editor_audio_ducking` | ⚠️ | 人声自动闪避 / 头尾淡化 / 交叉淡化 / 峰值归一，只写 16-bit WAV | Audio ducking and finishing |
| `editor_watermark_branding` | ⚠️ | 角落台标 / 平铺审片水印 / 社媒条 / 审片板四种标记（只改内存文档） | Watermarks and branding |
| `editor_asset_cleanup` | ⚠️ | 素材表测量 / 回收无人引用的素材 / 折叠内容重复的副本（只改内存文档） | Asset table audit and cleanup |
| `editor_thumbnail_poster` | ⚠️ | 冲击式 / 对决 / 杂志 / 霓虹画框四种封面海报版式（只改内存文档） | Thumbnail and poster covers |
| `editor_srt_subtitle` | ⚠️ | SRT / WebVTT 字幕导入成文本层，或把文本层导出成字幕稿 | SRT and WebVTT subtitles |
| `editor_motion_curve` | ⚠️ | 弹簧入场 / 弹性弹入 / 预备甩出 / 平顺转角四条物理曲线逐帧烘焙 | Physical motion curves |
| `editor_chapter_markers` | ⚠️ | 从时间线检测章节，导出 YouTube/Bilibili 时间戳或 FFmpeg 章节文档，或读回粘贴的时间戳 | Chapter markers and table of contents |
| `editor_chroma_key` | ⚠️ | 绿幕/蓝幕/自定义色抠像 + 去溢色，一次 Undo 换掉图层像素（只改内存文档） | Chroma key and despill |
| `editor_scene_transition` | ⚠️ | 黑场过色 / 甩镜推移 / 变焦接力 / 叠化四种双镜转场，整窗逐帧打键 | Four shot-to-shot transitions |
| `editor_color_match` | ⚠️ | Reinhard YCbCr 统计迁移：把一个图层调向另一个图层的颜色分布（只改内存文档） | Statistics color transfer |
| `editor_social_export_preset` | ⚠️ | 7 个平台交付规格：列规格 / 审计工程 / 生成 FFmpeg 参数表（只读，不写文件） | Social delivery presets and FFmpeg args |
| `editor_keyframe_tools` | ⚠️ | 关键帧批处理：simplify / quantize / reverse / stretch，只改帧号 | Keyframe simplify, quantize, reverse, stretch |
| `editor_layer_align` | ⚠️ | 对齐画布或选择框、等距中心分布、N 列网格（只改内存文档） | Align, distribute, and grid arrangement |
| `editor_audio_waveform` | ⚠️ | WAV 峰值/RMS 包络、静音区间（含首尾）、峰值与峰均比（只读） | Peak/RMS envelope, silence spans, loudness |
| `editor_layer_proxy` | ⚠️ | 大图层代理：测量可省字节、单层或整批生成代理，摆放不动（只改内存文档） | Large-layer editing proxies |
| `editor_mask_morphology` | ⚠️ | alpha 形态学：erode / dilate / feather / choke / invert，只改覆盖率（只改内存文档） | Alpha feather and morphology |
| `editor_subtitle_style` | ⚠️ | 五套字幕皮肤一键套到全部文本层（只改样式，一次 Undo） | Built-in subtitle skins |
| `editor_project_manifest_sheet` | ⚠️ | 交付清单：图层/字体/资产台账/媒体/覆盖率 + 0–100 就绪分，可同时出 Markdown（只读） | Production delivery sheet |
| `editor_color_accessibility` | ⚠️ | WCAG 对比度审计（只读）+ 四种色觉缺陷模拟成新层 | Color blindness and WCAG contrast |
| `editor_image_enhance` | ⚠️ | unsharp / 3×3 中值降噪 / clarity 局部对比（只改内存文档） | Sharpening, denoise, local contrast |
| `editor_timeline_notes` | ⚠️ | 时间线审片批注：add / resolve / list / 导出 CSV 与 Markdown | Review notes and cut sheets |
| `editor_smart_crop` | ⚠️ | 主体检测 + 三分线/黄金分割构图（只改内存文档） | Subject detection and framing |
| `editor_audio_eq` | ⚠️ | 五个具名 EQ 预设 + 软膝限幅 + 单 biquad + 响应曲线（只处理 WAV） | Mastering EQ and limiting |
| `editor_project_backup` | ⚠️ | 里程碑备份：整包快照 / 校验过的清单 / staging 回滚（不碰编辑器） | Milestone backups and restore |
| `editor_audio_speed` | ⚠️ | WAV 变速 / 逐帧倒放 / 交叉淡化循环 / 去首尾静音（只处理 WAV） | Cue speed, reverse, loop, trim |
| `editor_film_frame` | ⚠️ | 宽银幕开窗 / 35mm 片孔边 / 拍立得相纸（可带字幕）/ REC 取景器 HUD | Cinema frames and viewfinder HUD |
| `editor_motion_echo` | ⚠️ | AE 式残影：延迟变淡的 Echo 摞 / 红青分离残影 / 冲击波环（自己读包写包） | Echo and afterimage trails |

---

## §6 `editor_assemble_storyboard` — 分镜装配 / Storyboard assembly

**中文速查.** 一次调用把结构化分镜（每个镜头：图片或纯色板 + 时长 + 运镜 + 入场转场 + 叠加特效 + 卡点）
铺成一条从第 0 帧开始、首尾相接、无缝隙无重叠的可导出时间线。整件事是**一个** Undo；每个生成的图层都被
严格裁切在它自己的镜头窗口内。它是**增量**的：已有图层不动，新板子从第 0 帧压上去。

**English.** One call turns a structured shot list into an export-ready multi-shot timeline laid end to
end from frame zero. Additive, atomic, and every generated layer is closed inside its own shot.

| 项 | 值 |
| --- | --- |
| 路由 Route | `--` package（需 `open_project`） |
| 注册 Registered | ⚠️ 否（见 §2） |
| 注解 Annotations | `readOnlyHint=false`、`destructiveHint=true`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 Required | `width`、`height`、`shots` |
| 保存 Semantics | `save=true` 时原子写包；`save=false` 只装配+校验 |

### 6.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `width` | integer | 是 | — | 1–30000 | 画布宽。与已打开工程不同则**调整画布**（以锚点移动现有作品）。Canvas width; resizes when different. |
| `height` | integer | 是 | — | 1–30000 | 画布高。`width*height` ≤ 200000000。Canvas height. |
| `fps` | integer | 否 | `60` | 1–120 | 时间线帧率；镜头时长按它计时。Timeline frame rate. |
| `addFilmGrain` | boolean | 否 | `false` | — | 整条时间线叠一个确定性胶片颗粒调整层。One grain pass over everything. |
| `beatsPerMinute` | number | 否 | `120` | 40–240 | 卡点网格速度（BPM）。Beat grid tempo. |
| `beatOffsetFrames` | integer | 否 | `0` | 0–215999 | 第一个重拍落在哪一帧。First beat frame. |
| `shots` | array | 是 | — | 1–128 项 | 按播放顺序排列的镜头。Shots in playback order. |
| `save` | boolean | 否 | `true` | — | 写盘或仅校验。Write or dry-run. |

**`shots[]` 每项的字段：**

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `name` | string | 否 | `"Shot N"` | ≤64 字符（超出截断） | 镜头名；做板层名，也是该镜头所有效果层的前缀。Plate name and effect prefix. |
| `imagePath` | string | 二选一 | — | 存在的本地 8-bit PNG | 镜头画面；装配时 cover-fit 到画布。必须存在且可解码。 |
| `fallbackColor` | string | 二选一 | — | `#RGB` 或 `#RRGGBB` | 纯色板；也可以作为图片透明像素下方的底色。Solid plate / backing fill. |
| `durationFrames` | integer | 是 | — | 1–216000，累计 ≤216000 | 该镜头占的帧数；片段为 `[inFrame, inFrame+durationFrames)`。 |
| `motionStyle` | enum | 否 | `"static"` | `static` \| `zoom_in` \| `zoom_out` \| `whip_left` \| `whip_right` \| `dolly_rise` | 镜头内部运镜。严格区分大小写。Camera move inside the shot. |
| `motionIntensity` | number | 否 | `1` | 0.2–2.0 | 位移/放大强度；不改变帧数。Travel and magnification scale. |
| `transitionIn` | enum | 否 | `"none"` | `none` \| `flash` \| `sweep_wipe` \| `chromatic_split` | 入场效果落在镜头**头部**帧；不跨切点。Head-frames entrance. |
| `overlayVfx` | enum | 否 | `"none"` | `none` \| `slanted_bars` \| `sunburst` \| `dual_laser` | 覆盖整个镜头片段的图形叠加。Overlay across the clip. |
| `beatSync` | boolean | 否 | `false` | — | 在该镜头上按 BPM 网格加节拍强调（落在镜头内部）。Accent on the beat grid. |

### 6.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_assemble_storyboard",
  "arguments": {
    "width": 1920,
    "height": 1080,
    "shots": [
      { "name": "OPEN", "fallbackColor": "#0A0A0C", "durationFrames": 60 }
    ]
  }
}
```

### 6.3 满配调用 / Full director call

```json
{
  "tool": "editor_assemble_storyboard",
  "arguments": {
    "width": 1920,
    "height": 1080,
    "fps": 60,
    "addFilmGrain": true,
    "beatsPerMinute": 128,
    "beatOffsetFrames": 0,
    "shots": [
      { "name": "OPEN",  "imagePath": "C:\\work\\plates\\open.png",  "durationFrames": 48,
        "motionStyle": "dolly_rise", "motionIntensity": 1.15,
        "transitionIn": "flash",     "overlayVfx": "sunburst",  "beatSync": true },
      { "name": "HERO",  "imagePath": "C:\\work\\plates\\hero.png",  "fallbackColor": "#120A10",
        "durationFrames": 60, "motionStyle": "zoom_in", "motionIntensity": 1.4,
        "transitionIn": "chromatic_split", "overlayVfx": "dual_laser", "beatSync": true },
      { "name": "WIDE",  "imagePath": "C:\\work\\plates\\wide.png",  "durationFrames": 72,
        "motionStyle": "whip_left", "motionIntensity": 0.9,
        "transitionIn": "sweep_wipe", "overlayVfx": "slanted_bars", "beatSync": false }
    ],
    "save": true
  }
}
```

### 6.4 返回字段 / Reply

| 字段 | 含义（中 / en） |
| --- | --- |
| `tool` | 恒为 `"editor_assemble_storyboard"` |
| `width`、`height`、`fps` | 实际生效的画布与帧率 |
| `totalFrames` | 所有镜头时长之和；时间线会被设成这个长度 |
| `layerCount` | 本次新增图层数（含转场/叠加/卡点/颗粒层） |
| `projectLayerCount` | 装配后工程总图层数 |
| `shots[]` | 每项 `index`、`name`、`inFrame`、`outFrame`、`frames`、`plateLayerId`、`motionStyle`、`transitionIn`、`overlayVfx` |
| `saved`、`projectPath` | 是否写盘、包路径 |

### 6.5 内部规则（写死，不用猜）/ Fixed behavior

- 镜头窗口从 0 开始首尾相接：`shots[i].inFrame = Σ durationFrames[0..i-1]`，`outFrame = inFrame + durationFrames`。
- 画布与帧率会被**改写**为本调用的值：`SetCanvasSize(width, height, anchor: 4)` + `SetAnimationSettings(totalFrames, fps, loop: false)`。
- 镜头帧时长会被夹到片段长度：flash ≤5 帧、sweep_wipe ≤9 帧、chromatic_split ≤7 帧；若夹完不足 2 帧，
  该转场降级为 `none`。
- 卡点帧公式（`TimelineStoryboardAssembler.BeatFrames`）：
  `frame(b) = round(beatOffsetFrames + b * (fps * 60 / beatsPerMinute))`，只保留落在 `[0, totalFrames)` 且递增的帧。
- 板子 cover-fit 且有 overscan，所以 `zoom_in`/`whip_*` 不会露出画布边缘。
- 图层命名受 64 字符上限约束；子效果名形如 `"<镜头名> Flash"`、`"<镜头名> Sweep Wipe"`、`"<镜头名> Beat Pulse"`、
  `"Storyboard Film Grain"`。
- 拒绝条件：`shots` 为空或 >128、画布越界、`fps` 越界、`beatsPerMinute` 越界、`beatOffsetFrames` 越界、
  某镜头无图无色、`imagePath` 不存在、`motionIntensity` 越界、枚举拼错、时长超 216000、图层或像素预算不足。
  任一拒绝都不写盘（先规划后提交）。

### 6.6 典型组合 / Typical combinations

- **卡点 MV 骨架**：`editor_assemble_storyboard` → `editor_camera_shake`（`impactTrauma` 打切点）
  → `editor_glitch_transition`（同一 `cutFrame`）→ `editor_export_video_hq`（`fps:60`）。
- **先有字幕再配画面**：`editor_assemble_storyboard` 建结构 → `editor_import_lyrics` 铺字幕（时间线只会变长）。
- **live 徽标**：`editor_assemble_storyboard` 后接 `editor_motion_graphics`（`camera_rec_hud`）盖整段。

---

## §7 `editor_import_lyrics` — 歌词排版 / Lyric typesetting

**中文速查.** 吃标准 `.srt` 字幕或 `.lrc` 歌词时间轴，排成 MV 字幕栈：每行一个可编辑文本层 + 一条裁切的
InkOutline 深色描边影，片段严格贴合该句的帧窗，淡入/上升/淡出关键帧只在窗口内部。双语规则：SubRip 多行
保留第一行作主行、其余并成副行；LRC 同一时间戳的两行成为原文+译文；一句在下句开始时结束。

**English.** Parse SRT/LRC and typeset one MV lyric stack of editable text layers with clipped InkOutline
shadows, per-cue clips and in-window fade/rise keys.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package |
| 注册 | ⚠️ 否 |
| 注解 | `false` / `false` / `false` / `false` |
| 必填 | 无（但 `srtText` 与 `filePath` **必须且只能给一个**，schema 用 `oneOf` 强制） |
| 上限 | `srtText` 与文件均 ≤2 MiB；一次最多 `MaxCues=90` 条 |

### 7.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `srtText` | string | 二选一 | — | ≤2097152 字节 | 直接给内容（agent 手上已有文本时最方便）。Raw lyric content. |
| `filePath` | string | 二选一 | — | 绝对路径，存在，≤2 MiB | 本地 `.srt`/`.lrc`。`.lrc` 后缀走 LRC 解析；其他后缀按内容里有没有 `-->` 判断。 |
| `style` | string enum | 否 | `"CinemaBilingual"` | `CinemaBilingual` \| `ImpactKaraoke` \| `MinimalFade` | 三种版式。大小写不敏感。 |
| `offsetSeconds` | number | 否 | `0` | 任意有限数 | 整体平移所有时间码（正负皆可），用于对齐画面第一帧；负向平移在 0 帧处裁切而不是丢句。 |
| `save` | boolean | 否 | `true` | — | `false` 只排版校验、不写盘。 |

### 7.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_import_lyrics",
  "arguments": {
    "srtText": "1\n00:00:00,500 --> 00:00:02,000\nWe are the fire\n"
  }
}
```

### 7.3 三种风格 / Three styles

| `style` | 中文 | English | 每句图层数 |
| --- | --- | --- | --- |
| `CinemaBilingual` | 画面底部细白字 + 低一级的译文行 + 柔和深影，广播 MV 感 | Bottom bilingual subtitles with a shadow | 4 |
| `ImpactKaraoke` | 居中 Impact 粗体，超大弹出后回落 | Centered Impact captions that pop in oversized | 4 |
| `MinimalFade` | 居中安静字，只淡入淡出 | Quiet centered type that only fades | 2 |

### 7.4 返回字段 / Reply

| 字段 | 含义 |
| --- | --- |
| `tool` | `"editor_import_lyrics"` |
| `format` | `"srt"` 或 `"lrc"`（实际用到的解析器） |
| `style` | 生效的风格名（规范拼写） |
| `cueCount` | 读到的有效句数 |
| `layerCount` | 新增图层数 |
| `keyframeCount` | 写入的关键帧数 |
| `firstFrame`、`lastFrame` | 整叠字幕的时间范围（帧） |
| `offsetSeconds` | 回显的偏移 |
| `timeline.durationFrames`、`timeline.framesPerSecond` | 写回后的时间线设置 |
| `layerIds[]` | 新增图层 UUID（按生成顺序，主文字层在影层之前） |
| `saved`、`projectPath`、`note` | 写盘状态与提示 |

### 7.5 行为与拒绝 / Behavior and refusals

- 时间线**只增不减**：`duration = min(216000, max(现有 durationFrames, 最后一句结束帧))`；帧率保持文档原值（缺省 30）。
- 负数偏移把整句推到 0 之前时，句子被夹到 0 帧并保留长度，不丢句。
- 单行长度上限 `MaxLineLength=1000` 字符；超长行会被清理/截断。
- 拒绝（不写盘）：两个参数都没给或都给了、`srtText` 超 2 MiB、风格名不认识、一句都读不出来（LRC 需要
  `[mm:ss.xx]` 标记，SRT 需要 `00:00:01,000 --> 00:00:04,000` 时钟）、句数 >90、某句长度非正或空白、
  图层预算不足。

### 7.6 典型组合 / Typical combinations

- **MV 成品**：`editor_assemble_storyboard`（画面+卡点）→ `editor_import_lyrics`（`filePath` 指向 SRT）
  → `editor_export_video_hq`（`audioPath` 指向同一首 BGM）。
- **先对轴再微调**：`editor_import_lyrics` + `save:false` 看回显的 `firstFrame/lastFrame`，再定 `offsetSeconds`。

---

## §8 `editor_time_remap` — AE 变速 / Speed-graph remap

**中文速查.** 用 AE 式速度图重定时某个图层的**已有关键帧**。窗口 = 该轨道第一条到最后一帧关键帧；每一帧
采样"被弯折的时钟"，所以画面变速而像素/蒙版/片段完全不动，且两端保持原值。曲线：`easeInOutExpo`、
`speedRampDip`、`speedRampPeak`、`reverse`、`stutterHold`、`overshootElastic`。

**English.** Re-time one layer's authored keyframes through a warped clock; no pixel, transform, mask or
clip is touched and both endpoints keep their exact value.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package |
| 注册 | ⚠️ 否 |
| 注解 | `false` / `false` / `false` / `false` |
| 必填 | `layerId`、`curve` |

### 8.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `layerId` | string | 是 | — | 存在的图层 UUID | 该图层的某条属性至少有 2 个关键帧。 |
| `curve` | string enum | 是 | — | `easeInOutExpo` \| `speedRampDip` \| `speedRampPeak` \| `reverse` \| `stutterHold` \| `overshootElastic` | 速度曲线。等价大小写写法也可（PascalCase 枚举名、忽略大小写）。 |
| `intensity` | number | 否 | `0.8` | 0–1 | 弯曲程度；0 = 直线，1 = 满形状。`stutterHold` 忽略它；`reverse` 只用它缓动反向时钟。 |
| `holdStep` | integer | 否 | `2` | 1–12 | 仅 `stutterHold`：每张画停留帧数（2 = on twos，3 = on threes）。 |
| `save` | boolean | 否 | `true` | — | `false` 只计算+校验，不写盘（客户端可先看回执）。 |

### 8.2 六条曲线 / The six curves

| `curve` | 中文 | English | 备注 |
| --- | --- | --- | --- |
| `easeInOutExpo` | 慢头、中段猛、慢尾 | slow head, fast middle, slow tail | 指数缓动 |
| `speedRampDip` | 快-慢-快 | fast, slow, fast | `t + w·sin(2πt)/2π` |
| `speedRampPeak` | 慢-中间抽鞭-慢 | slow, whip, slow | 帧率对比 = `(1+intensity)/(1−intensity)`；默认 0.8 时 9 倍 |
| `reverse` | 倒放 | plays the keys backwards | 只缓动反向后的时钟 |
| `stutterHold` | 一拍二/一拍三 | anime on-twos/on-threes cadence | 一定落在最后一个原姿态上 |
| `overshootElastic` | 冲到尾部外再回弹 | springs past the tail, settles on it | 尾部之后的帧保持末姿态 |

### 8.3 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_time_remap",
  "arguments": { "layerId": "6f1c2d34-8a90-4b1e-9c77-2c5b1e9a0f11", "curve": "speedRampPeak" }
}
```

### 8.4 返回字段 / Reply

| 字段 | 含义 |
| --- | --- |
| `tool` | `"editor_time_remap"` |
| `layerId`、`layerName` | 目标图层 |
| `curve`、`intensity` | 生效值 |
| `holdStep` | 仅 `stutterHold` 时有值，否则 `null` |
| `window` | `firstFrame`、`lastFrame`、`frames`（= last−first+1） |
| `properties[]` | 被重写的属性名，拼写与 `editor_timeline.values` 一致：`positionX`、`positionY`、`scaleX`、`scaleY`、`rotation`、`rotateX`、`rotateY`、`perspective`、`opacity`、`effectAmount` |
| `keyframeCount` | 重写后这些属性的关键帧总数 |
| `saved`、`projectPath`、`note` | 写盘状态 |

### 8.5 拒绝条件 / Refusals

- 图层不存在、没有时间线轨道（先 `editor_timeline` 加关键帧）、没有任何属性有 ≥2 个关键帧。
- 窗口长度 > `MaxRemapFrames=2000` 帧、图层被位置锁定、会突破 `MaxKeyframes=40000`、`intensity` 不在 0–1、
  `holdStep` 不在 1–12。
- 单关键帧属性是常量，**不会**被碰。

### 8.6 典型组合 / Typical combinations

- **AMV 打击**：`editor_time_remap`（`speedRampPeak`）→ `editor_glitch_transition`（同一帧 `cutFrame`）
  → `editor_export_video_hq`。
- **动画一拍三**：`editor_time_remap`（`stutterHold`, `holdStep:3`）→ 再 `editor_time_remap`
  （`overshootElastic`, `intensity:0.5`）给尾部加弹性。

---

## §9 `editor_camera_shake` — 镜头抖动 / Camera shake

**中文速查.** 对某个图层变换轨加确定性、带种子的抖动，一次原子写。三个预设共用一个可复现噪声场：
`handheld`（手持微抖）、`impactTrauma`（冲击帧满幅后指数衰减到**精确零**）、`breathingDrift`（呼吸式漂移+
镜头脉动，首尾静止）。已有运动会被采样、抖动叠在上面；片段出入点、像素、蒙版、其他属性不动。

**English.** Seeded, deterministic shake written on one layer's transform track; existing keys are sampled
and the offset is added on top, so authored motion keeps its shape.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package |
| 注册 | ⚠️ 否 |
| 注解 | `false` / `false` / `false` / `false` |
| 必填 | `layerId`、`preset` |

### 9.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 Preset | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `layerId` | string | 是 | — | 存在的图层 | all | 文件夹、调整层、位置锁定层会被拒绝。 |
| `preset` | string enum | 是 | — | `handheld` \| `impactTrauma` \| `breathingDrift` | all | 别名可用：`impact`、`trauma`、`breathing`、`drift`、`handheldshake` 等（忽略大小写）。 |
| `startFrame` | integer | 否 | `0` | ≥0 | handheld / breathingDrift | 第一个被抖的帧（含）。 |
| `endFrame` | integer | 否 | 时间线末帧（无时间线时 `119`） | ≥1 | handheld / breathingDrift | 最后一个被抖的帧（含）；超出当前时长会**加长时间线**而不是裁掉。 |
| `impactFrame` | integer | 否 | `0` | ≥0 | impactTrauma | 冲击落到的那一帧，也是峰值帧。 |
| `durationFrames` | integer | 否 | `14` | 2–480 | impactTrauma | 冲击后的衰减帧数；窗口止于 `impactFrame + durationFrames`，偏移精确归零。 |
| `amplitudePx` | number | 否 | `10`（handheld）/ `6`（breathingDrift） | 0–2000 | handheld / breathingDrift | 峰值位移（文档像素）。 |
| `rotationDeg` | number | 否 | `0.8` | 0–90 | handheld | 峰值横滚（度）。 |
| `frequencyHz` | number | 否 | `3.5` | 0.01–60 | handheld | 抖动频率（Hz）；3.5 放松，12+ 紧张。 |
| `peakAmplitudePx` | number | 否 | `32` | 0–2000 | impactTrauma | 冲击帧达到的位移幅值。 |
| `peakRotationDeg` | number | 否 | `2.8` | 0–90 | impactTrauma | 冲击帧达到的横滚幅值。 |
| `decayRate` | number | 否 | `4.5` | 0.01–20 | impactTrauma | 指数衰减速度；越大越短促。 |
| `scalePulse` | number | 否 | `0.015` | 0–0.5 | breathingDrift | 呼吸顶点的镜头缩放脉动（0.015 = 1.5%）。 |
| `seed` | integer | 否 | `42` | 任意 int | handheld / impactTrauma | 同 seed + 同窗口 = 同一批帧。 |
| `save` | boolean | 否 | `true` | — | all | `false` 只计算校验。 |

### 9.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_camera_shake",
  "arguments": { "layerId": "6f1c2d34-8a90-4b1e-9c77-2c5b1e9a0f11", "preset": "handheld" }
}
```

### 9.3 冲击镜头调用 / Impact call

```json
{
  "tool": "editor_camera_shake",
  "arguments": {
    "layerId": "6f1c2d34-8a90-4b1e-9c77-2c5b1e9a0f11",
    "preset": "impactTrauma",
    "impactFrame": 48,
    "durationFrames": 16,
    "peakAmplitudePx": 42,
    "peakRotationDeg": 3.4,
    "decayRate": 5.2,
    "seed": 7,
    "save": true
  }
}
```

### 9.4 返回字段 / Reply

| 字段 | 含义 |
| --- | --- |
| `tool` | `"editor_camera_shake"` |
| `preset`、`layerId`、`layerName` | 目标 |
| `window` | `firstFrame`、`lastFrame`、`frames`（impactTrauma 时为 `[impactFrame, impactFrame+durationFrames]`） |
| 预设回显 | handheld：`amplitudePx`、`rotationDeg`、`frequencyHz`、`seed`；impactTrauma：`durationFrames`、`peakAmplitudePx`、`peakRotationDeg`、`decayRate`、`seed`；breathingDrift：`amplitudePx`、`scalePulse` |
| `properties[]` | handheld/impactTrauma：`positionX`、`positionY`、`rotation`；breathingDrift：`positionX`、`positionY`、`scaleX`、`scaleY` |
| `keyframeCount` | 窗口内这些属性的关键帧数 |
| `saved`、`projectPath`、`note` | 写盘状态 |

### 9.5 拒绝条件 / Refusals

- 图层是文件夹或调整层（没有变换轨）。
- 图层位置锁定。
- 窗口不足 2 帧、或超过 `MaxShakeFrames=2000` 帧、或会突破时间线关键帧上限。
- impact：`durationFrames` 不在 2–480、`impactFrame` 为负。
- 任一参数越界、`preset` 不认识。

### 9.6 典型组合 / Typical combinations

- **打击切**：`editor_glitch_transition`（`cutFrame:48`）+ `editor_camera_shake`（`impactTrauma`,
  `impactFrame:48`）→ 两件事都锚在同一个切点，观感统一。
- **呼吸长镜**：`editor_camera_shake`（`breathingDrift`, `startFrame:0`, `endFrame:239`,
  `scalePulse:0.01`）→ `editor_optical_flare`（`spotlight_sweep`）补光。

---

## §10 `editor_glitch_transition` — 故障转场 / Glitch transitions

**中文速查.** 五种确定性 AE 级 AMV/MV 打击转场，锚在一个 `cutFrame` 上并**骑跨**切点（一半领入、一半余震），
加入的每个图层都闭合在窗口内，两端关键帧归零，所以不会漏到相邻帧。同样参数永远渲染同样字节。

**English.** Five deterministic transitions anchored on a cut; the clip straddles the cut, every added
layer is closed inside that window, and the effect is keyed to zero on both ends.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package |
| 注册 | ⚠️ 否 |
| 注解 | `false` / `true` / `false` / `false` |
| 必填 | `action`、`cutFrame` |

### 10.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `action` | string enum | 是 | — | `rgb_chromatic_split` \| `whip_zoom_flash` \| `ink_splatter_wipe` \| `film_burn_leak` \| `halftone_dissolve` | 转场种类。严格小写。 |
| `cutFrame` | integer | 是 | — | 0–215999 | 剪辑点帧；窗口以它为中心骑跨。 |
| `durationFrames` | integer | 否 | 按 action：`8`/`10`/`12`/`14`/`10` | 3–240 | 转场总可见帧数。 |
| `maxShiftPx` | number | 否 | `28` | 0–100 | 仅 `rgb_chromatic_split`：红/青通道峰值位移（文档像素）。 |
| `accentColor` | array\[3\] | 否 | 热琥珀（省略时库自带） | 每个通道 0–1 | 仅 `whip_zoom_flash`：闪光与速度线的 sRGB 强调色。 |
| `isCrimson` | boolean | 否 | `true` | — | 仅 `ink_splatter_wipe`：`true` 猩红颜料幕，`false` 近黑漫画墨。 |
| `save` | boolean | 否 | `true` | — | `false` 只构建校验。 |

### 10.2 五个 action / The five actions

| `action` | 中文 | English | 默认时长 | 生成的图层名 |
| --- | --- | --- | --- | --- |
| `rgb_chromatic_split` | 红青通道对撕后在反方向回弹，彩色碎片骑在断口上 | RGB channel tear with a rebound | 8 | `AMV_RgbSplitTear`、`AMV_RgbSplitRebound`、彩色碎片层 |
| `whip_zoom_flash` | 径向甩镜推 + 一帧强调闪光（刻意不到全屏白） | Radial whip push plus one short flash | 10 | `AMV_WhipZoomBlur`、`AMV_WhipZoomFlash` |
| `ink_splatter_wipe` | 猩红/黑墨幕带毛边溅射前沿扫过切点 | Ink curtain with a ragged splatter front | 12 | `AMV_InkSplatterBurst`、墨幕层 |
| `film_burn_leak` | 暖橙与猩红 35mm 胶片烧灼 + 斜向漏光 + 乳剂划痕 | 35mm film burn with a light leak | 14 | `AMV_FilmBurn` |
| `halftone_dissolve` | 漫画半调网点上扫溶解旧镜头 | Comic halftone dot dissolve | 10 | `AMV_HalftoneDissolve` |

### 10.3 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_glitch_transition",
  "arguments": { "action": "whip_zoom_flash", "cutFrame": 48 }
}
```

### 10.4 带强调色 / With an accent color

```json
{
  "tool": "editor_glitch_transition",
  "arguments": {
    "action": "whip_zoom_flash",
    "cutFrame": 48,
    "durationFrames": 12,
    "accentColor": [1.0, 0.18, 0.12],
    "save": true
  }
}
```

### 10.5 返回字段 / Reply

| 字段 | 含义 |
| --- | --- |
| `tool`、`action`、`cutFrame`、`durationFrames` | 回显 |
| `window` | `firstFrame`、`lastFrame`（= max outFrame−1）、`frames` |
| `layers[]` | 新增图层：`id`、`name`、`kind`（`raster` 或调整类型名，如 `ChromaticAberration`） |
| `saved`、`projectPath` | 写盘状态 |

### 10.6 拒绝与叠加 / Refusals and stacking

- 拒绝（不写盘）：`action` 不认识、`cutFrame` 不在 0–215999、`durationFrames` 不在 3–240、
  `maxShiftPx` 不在 0–100、`accentColor` 不是三个 0–1 有限通道、图层或像素预算不足。
- 同一区间**再调一次 = 叠第二套**独立命名的图层（不是替换）。要"改"就 `editor_history` 撤销或先删层。

---

## §11 `editor_manga_overlay` — 漫画叠加 / Manga overlay

**中文速查.** 每次调用生成一张确定性漫画叠加层：日式集中线、美式动作线、半调印网、漫画分格。库画的是预乘
像素，结果就是普通图层——可以再排序、缩放、K 帧、删除，整张叠加是一个 Undo。片段严格 `[startFrame, endFrame)`。

**English.** One deterministic comic overlay per call — Japanese concentration burst, American action
streaks, a halftone print screen, or a comic panel grid — clipped to `[startFrame, endFrame)`.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package |
| 注册 | ⚠️ 否 |
| 注解 | `false` / `false` / `false` / `false` |
| 必填 | `effect`、`startFrame`、`endFrame` |

### 11.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 Effect | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `effect` | string enum | 是 | — | `radialSpeedLines` \| `directionalActionLines` \| `halftoneDotScreen` \| `comicPanelGrid` | — | 叠加种类。别名可用：`radial`、`speed-lines`、`action-lines`、`halftone`、`dots`、`panels`… |
| `startFrame` | integer | 是 | — | 0–215998 | all | 可见起始帧（含）。 |
| `endFrame` | integer | 是 | — | 2–216000 | all | 结束帧（**不含**）；窗口至少 2 帧。 |
| `centerX` | number | 否 | `0.5` | 0–1 | radialSpeedLines | 消失点横向位置（画布宽的比例）。 |
| `centerY` | number | 否 | `0.5` | 0–1 | radialSpeedLines | 消失点纵向位置。 |
| `lineCount` | integer | 否 | `72` | 8–240 | radialSpeedLines | 放射线条数。 |
| `innerClearRadius` | number | 否 | `0.28` | 0.05–0.6 | radialSpeedLines | 中心清空区半径（短边比例）。 |
| `angleDeg` | number | 否 | `0` | 任意有限数（规范建议 0–360） | directionalActionLines | 行进方向（度，顺时针，0 向右，45 为右下鞭）。 |
| `density` | integer | 否 | `48` | 4–200 | directionalActionLines | 条纹数量。 |
| `dotSpacing` | integer | 否 | `10` | 2–96 | halftoneDotScreen | 网屏间距（文档像素，越小越细）。 |
| `opacity` | number | 否 | `0.35` | 大于 0 至 1 | halftoneDotScreen | 图层不透明度；0.35 是"上纹理但不遮画面"。 |
| `layout` | string enum | 否 | `"2x2"` | `2x2` \| `3-strip` \| `diagonal-split` | comicPanelGrid | 分格版式。 |
| `gutter` | integer | 否 | `14` | 1–400，且 ≤短边的 1/3 | comicPanelGrid | 格缝与外框宽度（文档像素）。 |
| `slantDeg` | number | 否 | `-3` | −45 至 45 | comicPanelGrid | 内部分隔线的手绘斜度（外框不斜）。 |
| `color` | object | 否 | `{red:0.97, green:0.97, blue:1.0}` | 三个通道均 0–1，**必须给全三通道** | radial / directional | sRGB 墨色；默认"纸白"以在暗部/猩红画面里可读。 |
| `save` | boolean | 否 | `true` | — | all | `false` 只生成校验。 |

### 11.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_manga_overlay",
  "arguments": { "effect": "radialSpeedLines", "startFrame": 0, "endFrame": 48 }
}
```

### 11.3 四种效果 / The four effects

| `effect` | 中文 | English | 图层名 |
| --- | --- | --- | --- |
| `radialSpeedLines` | 日式集中线：清空中心 + 墨线放射 + 片内快速旋转/亮度闪 | Concentration burst | `Manga_RadialSpeedLines` |
| `directionalActionLines` | 美式动作速度线：平行于某一角度的条纹沿轴滑过 | American action streaks | `Manga_DirectionalActionLines` |
| `halftoneDotScreen` | 15° 印网墨点，向画面边缘变粗 | Halftone print screen | `Manga_HalftoneDotScreen` |
| `comicPanelGrid` | 黑色漫画格缝（2×2 / 3-strip / diagonal-split），只有内部分隔线带手绘斜度 | Comic gutters | `Manga_ComicPanel_2x2` 等 |

### 11.4 返回字段 / Reply

| 字段 | 含义 |
| --- | --- |
| `tool`、`effect` | 回显 |
| `layerId`、`layerName` | 新图层 |
| `inFrame`、`outFrame`、`frames` | 实际片段（`outFrame − inFrame`） |
| `layerCount` | 工程图层总数 |
| `canvas` | `{width, height}` |
| `saved`、`projectPath`、`note` | 写盘状态 |

### 11.5 拒绝与默认色 / Refusals and default ink

- 拒绝（不写盘）：跨度不足 2 帧、参数越界、版式不认识、画布像素预算不足。
- 只有 `radialSpeedLines` 与 `directionalActionLines` 读 `color`；印网与分格用漫画墨色（`color` 被忽略）。
- 每个 effect 只读自己的字段，其余字段"给了也不看"。

---

## §12 `editor_optical_flare` — 镜头光晕 / Optical flare

**中文速查.** 四种确定性 AE Optical Flares 风格光晕：变形宽银幕光条、六边形散景鬼影、棱镜漏光、追光锥。
每层都用 Screen 或 Linear Dodge 合成，所以**只加光、不变暗**；片段严格闭合在 `[startFrame, endFrame)`。

**English.** Four deterministic lens artifacts; every layer composites with Screen or Linear Dodge, so a
flare only ever adds light, and every clip is closed inside `[startFrame, endFrame)`.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package |
| 注册 | ⚠️ 否 |
| 注解 | `false` / `true` / `false` / `false` |
| 必填 | `action`、`startFrame`、`endFrame` |

### 12.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 Action | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `action` | string enum | 是 | — | `anamorphic_streak` \| `hex_bokeh_flare` \| `prism_light_leak` \| `spotlight_sweep` | — | 光晕种类。严格小写。 |
| `startFrame` | integer | 是 | — | 0–215998 | all | 起始帧（含）。 |
| `endFrame` | integer | 是 | — | 2–216000，且 ≥ `startFrame+2` | all | 结束帧（不含）；窗口至少 2 帧。 |
| `xFrac` | number | 否 | `0.5` | 0–1 | anamorphic_streak | 光条中心横向位置。 |
| `yFrac` | number | 否 | `0.45` | 0–1 | anamorphic_streak | 光条中心纵向位置。 |
| `sourceXFrac` | number | 否 | `0.72` | 0–1 | hex_bokeh_flare | 光源横向位置（鬼影沿光轴反向排开）。 |
| `sourceYFrac` | number | 否 | `0.28` | 0–1 | hex_bokeh_flare | 光源纵向位置。 |
| `ghostCount` | integer | 否 | `6` | 1–24 | hex_bokeh_flare | 鬼影数量。 |
| `fromLeft` | boolean | 否 | `true` | — | prism_light_leak | `true` 从左边缘漏入，`false` 从右。 |
| `intensity` | number | 否 | `0.85`（streak）/ `0.75`（leak） | 0.05–1.0 | anamorphic_streak / prism_light_leak | 亮度强度。 |
| `streakWidthFrac` | number | 否 | `0.85` | 0.10–1.60 | anamorphic_streak | 光条横向伸展（画布宽比例）。 |
| `startXFrac` | number | 否 | `0.15` | 0–1 | spotlight_sweep | 追光起点横向位置。 |
| `endXFrac` | number | 否 | `0.85` | 0–1 | spotlight_sweep | 追光终点横向位置。 |
| `coneWidthFrac` | number | 否 | `0.25` | 0.04–0.90 | spotlight_sweep | 锥体在底边的宽度（画布宽比例）。 |
| `color` | array\[3\] | 否 | 省略 = 各 action 自带色 | 每通道 0–1 | all | sRGB 强调色，替换自身 accent；光学签名（猩红内带、白核、冷鬼影、灯芯）不变。 |
| `save` | boolean | 否 | `true` | — | all | `false` 只构建校验。 |

### 12.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_optical_flare",
  "arguments": { "action": "anamorphic_streak", "startFrame": 0, "endFrame": 48 }
}
```

### 12.3 四种 action / The four actions

| `action` | 中文 | English | 合成模式 | 图层名 |
| --- | --- | --- | --- | --- |
| `anamorphic_streak` | 宽银幕横向光条：白色锐核 + 猩红内带 + 青色光晕 + 高光核 | Cinema Scope streak | Screen | `OF_AnamorphicStreak` |
| `hex_bokeh_flare` | 六边形光圈鬼影沿光轴穿过画布中心排开，冷暖交替 | Hexagonal aperture ghosts | Screen | `OF_HexBokehFlare` |
| `prism_light_leak` | 暖橙胶片漏光从一侧涌入，散成紫青彩虹 | Prism light leak | Linear Dodge | `OF_PrismLightLeak` |
| `spotlight_sweep` | 体积光锥横扫，光源于近白灯芯 | Volumetric spotlight sweep | Linear Dodge | `OF_SpotlightSweep` |

### 12.4 返回字段 / Reply

| 字段 | 含义 |
| --- | --- |
| `tool`、`action` | 回显 |
| `window` | `firstFrame`、`lastFrame`、`frames`、`closed`（片段是否恰好等于请求窗口） |
| `layer` | `id`、`name`、`blendMode`（`Screen` / `LinearDodge`） |
| `keyframeCount` | 该层全部关键帧数 |
| `saved`、`projectPath`、`note` | 写盘状态 |

### 12.5 拒绝条件 / Refusals

- `startFrame` < 0 或 ≥ 215998、`endFrame` > 216000、窗口不足 2 帧。
- 坐标越界、`intensity` 不在 0.05–1.0、`ghostCount` 不在 1–24、`streakWidthFrac`/`coneWidthFrac` 越界、
  `color` 通道越界。
- 图层或像素预算不足。
- 同一窗口再调一次 = **叠第二层**独立命名的光晕。

---

## §13 `editor_motion_graphics` — 广播动效模板 / Broadcast motion graphics

**中文速查.** 四个程序化广播模板，一次调用覆盖片段 `[startFrame, endFrame)`：下三分之一、取景器 HUD、
标注箭头、分裂标题。模板加入的每个图层都在窗口内，逐帧 K，首末可见帧不透明度精确为 0，所以邻居帧干净。
字幕保持**可编辑文本层**（样式存在 manifest 里）。

**English.** Four programmatic broadcast templates, each one atomic edit with per-frame keys and exact
zero opacity on the first and last visible frame.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package |
| 注册 | ⚠️ 否 |
| 注解 | `false` / `true` / `false` / `false` |
| 必填 | `action`、`startFrame`、`endFrame` |

### 13.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 Action | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `action` | string enum | 是 | — | `lower_third` \| `camera_rec_hud` \| `callout_pointer` \| `split_reveal_title` | — | 模板。严格小写。 |
| `startFrame` | integer | 是 | — | 0–215999 | all | 模板第一可见帧。 |
| `endFrame` | integer | 是 | — | 1–216000；跨度 3–600 | all | 第一不可见帧（不含）；跨度必须在 3–600 帧。 |
| `title` | string | 条件必填 | — | 1–160 字符 | lower_third | 主标题。 |
| `subtitle` | string | 条件必填 | — | 1–160 字符 | lower_third | 副标题。 |
| `alignRight` | boolean | 否 | `false` | — | lower_third | 靠右停靠（强调条在外侧），从右侧滑入。 |
| `label` | string | 否 | `"REC 60FPS"` | 1–160 字符，不可全空白 | camera_rec_hud | HUD 芯片文字。 |
| `text` | string | 条件必填 | — | 1–160 字符 | callout_pointer | 标注框文字。 |
| `targetX` | number | 条件必填 | — | 0–1 | callout_pointer | 目标环横向位置（0 左边缘，1 右边缘）。 |
| `targetY` | number | 条件必填 | — | 0–1 | callout_pointer | 目标环纵向位置。 |
| `topLine` | string | 条件必填 | — | 1–160 字符 | split_reveal_title | 上方标题行。 |
| `bottomLine` | string | 条件必填 | — | 1–160 字符 | split_reveal_title | 下方标题行。 |
| `accentColor` | array\[3\] | 否 | 省略 = 库自带猩红 | 每通道 0–1 | lower_third / callout_pointer / split_reveal_title | 强调色；`camera_rec_hud` 不用它（录制灯永远红）。 |
| `save` | boolean | 否 | `true` | — | all | `false` 只构建校验。 |

> "条件必填"= 该 action 必须给；schema 层面不是全局 `required`，缺了会在调用时抛
> `'<field>' is required for this action.`（`-32602`）。

### 13.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_motion_graphics",
  "arguments": { "action": "camera_rec_hud", "startFrame": 0, "endFrame": 90 }
}
```

### 13.3 四个模板 / The four templates

| `action` | 中文 | English | 必给字段 |
| --- | --- | --- | --- |
| `lower_third` | 深色底板 + 前缘强调条的下三分之一，缓入缓出 | Two-line lower third | `title`、`subtitle` |
| `camera_rec_hud` | 四角取景框 + 每秒脉动的红点 + HUD 芯片 | Camera viewfinder HUD | 无（`label` 有默认） |
| `callout_pointer` | 目标环 + 两折引线 + 深色标注框 | Documentary callout | `text`、`targetX`、`targetY` |
| `split_reveal_title` | 强调色缝沿中线撕开，两行标题向外滑出 | Split-reveal main title | `topLine`、`bottomLine` |

### 13.4 返回字段 / Reply

| 字段 | 含义 |
| --- | --- |
| `tool`、`action` | 回显 |
| `requestedWindow` | `firstFrame`、`lastFrame`（= endFrame−1）、`frames` |
| `window` | 实际图层轨道并集：`firstFrame`、`lastFrame`、`frames` |
| `layers[]` | 新增图层：`id`、`name`、`kind`（`text` 或 `raster`） |
| `captionCount` | 其中可编辑文本层数量 |
| `saved`、`projectPath` | 写盘状态 |

### 13.5 拒绝条件 / Refusals

- `action` 不认识、`startFrame` 不在 0–215999、`endFrame` 不大于 `startFrame` 或 >216000、跨度不在 3–600。
- 某 caption 空/超 160 字符、`accentColor` 通道越界、`targetX/targetY` 非有限数。
- 图层、画布或像素预算不足。
- 同一区间再调一次 = 叠第二套独立命名的图层。

---

## §14 `editor_apply_film_lut` — 电影 LUT 调色 / Film LUT grade

**中文速查.** 把一个内置电影色调或任意标准 `.cube` 3D LUT **烘**到某个栅格图层的副本上：原层像素不动，
调色副本落在它正上方，继承放置、父级、显隐、不透明度、混合、效果、形状与蒙版，命名 `"<图层> - <色调>"`，
一次性原子写。`strength` 是烘进副本的混合量（0 = 原样，1 = 全量）。

**English.** Bake one of six built-in looks, or any standard `.cube` 3D LUT, onto a graded **copy** of one
raster layer; the source keeps its pixels and the whole edit is one atomic write.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（**独立类 `EditorTools`**；不需要 `open_project`） |
| 注册 | ⚠️ 否 |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `projectPath`、`layerId` + `preset` 或 `cubePath` **恰好一个**（`oneOf`） |
| 摘要守卫 | 读包前先 `ComputeDigest`，写回时传 `expectedDiskDigest` |

### 14.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `projectPath` | string | 是 | — | 绝对 `.comp` 目录（含 `manifest.json`） | 与同族 package 工具不同：**不会**回落到 `open_project` 的路径，必须显式给。 |
| `layerId` | string | 是 | — | 存在的栅格图层 UUID | 组、调整层、可编辑文本、Web 场景会被拒绝；像素被锁定也会被拒绝。 |
| `preset` | string enum | 二选一 | — | `Kodak2383` \| `TealOrangeBlockbuster` \| `BleachedNoir` \| `BloodCrimsonComic` \| `CyberpunkNeon` \| `WarmGoldenHour` | 内置色调。显示拼写（`Kodak 2383`、`Bleached Noir`）与 snake/kebab 写法也能识别（只比较字母数字）。 |
| `cubePath` | string | 二选一 | — | 绝对路径，`LUT_3D_SIZE`，≤64 MiB，节点 2–65 | 标准 3D `.cube`。与 `preset` 互斥。 |
| `strength` | number | 否 | `0.85` | 0–1 | 烘进副本的混合量；0 = 与源完全一致，1 = 全量。 |
| `save` | boolean | 否 | `true` | — | `false` 只计算+校验不写盘。 |

### 14.2 六个内置色调 / The six built-in looks

| `preset` | 显示名 | 中文意图 |
| --- | --- | --- |
| `Kodak2383` | `Kodak 2383` | Kodak Vision3 2383 印片：奶油高光肩、抬起的黑、青阴影、暖高光 |
| `TealOrangeBlockbuster` | `Teal & Orange Blockbuster` | 大片分色：青阴影 + 橙肤色 + 暖高光 |
| `BleachedNoir` | `Bleached Noir` | 漂白旁路：粉笔高光、铁灰阴影、几乎无彩度 |
| `BloodCrimsonComic` | `Blood Crimson Comic` | 深红双色漫画：墨黑、血色中间调、骨白高光 |
| `CyberpunkNeon` | `Cyberpunk Neon` | 青/品红霓虹夜景 |
| `WarmGoldenHour` | `Warm Golden Hour` | 琥珀黄昏晚照 |

### 14.3 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_apply_film_lut",
  "arguments": {
    "projectPath": "C:\\work\\mv\\mv.comp",
    "layerId": "6f1c2d34-8a90-4b1e-9c77-2c5b1e9a0f11",
    "preset": "Kodak2383"
  }
}
```

### 14.4 外部 .cube / External LUT

```json
{
  "tool": "editor_apply_film_lut",
  "arguments": {
    "projectPath": "C:\\work\\mv\\mv.comp",
    "layerId": "6f1c2d34-8a90-4b1e-9c77-2c5b1e9a0f11",
    "cubePath": "C:\\work\\luts\\Kodak_2383_Rec709.cube",
    "strength": 0.7,
    "save": true
  }
}
```

### 14.5 返回字段 / Reply

| 字段 | 含义 |
| --- | --- |
| `tool` | `"editor_apply_film_lut"` |
| `projectPath` | 被调色的包 |
| `targetLayerId`、`targetLayerName` | 源图层（像素不变） |
| `newLayerId`、`newLayerName` | 调色副本 |
| `layerCount` | 写回后工程图层数 |
| `lut` | `{kind:"preset"\|"cube", preset, displayName, cubePath, samePixelsAsSource}` |
| `strength` | 回显 |
| `saved`、`note` | 是否写盘 |

### 14.6 拒绝条件 / Refusals

- `projectPath` 缺、不是绝对目录、或目录里没有 `manifest.json`。
- `layerId` 不是 UUID 或不存在。
- `preset` 与 `cubePath` 同时给或都没给（`Supply exactly one of preset or cubePath.`）。
- `preset` 不认识；`.cube` 不是合法 3D LUT（`CubeLutFormatException` 被转成参数错误）。
- 目标图层不可调色：组、调整层、可编辑文本、Web 场景、像素被锁定、或超出像素预算。
- `strength` 不在 0–1。

### 14.7 典型组合 / Typical combinations

- **交片前的统一色调**：`editor_assemble_storyboard` → 对每个镜头板层各调一次 `editor_apply_film_lut`
  （或只对整段应用一次，让调色副本压在最上面）→ `editor_export_video_hq`。
- **LUT + 漫画叠加**：先 `editor_apply_film_lut` 定色调，再 `editor_manga_overlay` 上墨线，顺序反了会把
  漫画层也一起染色。

---

## §15 `editor_synth_sfx` — 程序化音效 / Procedural sound design

**中文速查.** 不用素材库、不用工程、不用编辑器，直接合成 16-bit 立体声 WAV（默认 48 kHz）。`clip` 出一个
音效，`timeline` 把一串带时间的音效混成一整条音轨（重叠处相加并用 `tanh` 软限幅），`list` 只报告可选种类
与默认时长。同一个 seed 与长度永远渲染同样的采样，所以重渲染是逐字节可复现的。

**English.** Synthesize cinematic SFX into a 16-bit stereo WAV with no project, no editor and no sample
library; `timeline` mixes a cue sheet with tanh soft limiting, and the same seed always renders the same
bytes.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内；不读工程、不需要 `open_project`） |
| 注册 | ⚠️ 否 |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、**`idempotentHint=true`**、`openWorldHint=false` |
| 必填 | `operation`（schema 只标这一个；`clip`/`timeline` 还各自需要更多参数，见 §15.5） |

### 15.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 Operation | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `operation` | string enum | 是 | — | `clip` \| `timeline` \| `list` | — | 操作类型（大小写不敏感）。 |
| `outputPath` | string | 条件必填 | — | `.wav` 路径 | clip / timeline | 目标 WAV；文件夹自动创建，已存在文件被一次移动替换。 |
| `kind` | string enum | 条件必填 | — | `subBassDrop` \| `whipWhoosh` \| `laserBlast` \| `glitchBurst` \| `metallicImpact` | clip | 音效种类。枚举名写法也可（忽略大小写）。 |
| `durationSec` | number | 否 | 按 kind（见 §15.2） | 0.01–30 | clip | 时长（秒）。 |
| `gain` | number | 否 | `0.85` | 0–1 | clip | 归一化到的峰值；0.85 留调音余量，1 是满刻度。 |
| `seed` | integer | 否 | `42` | 任意 int | clip | 噪声种子。 |
| `sampleRate` | integer | 否 | `48000` | 枚举：8000、22050、32000、44100、48000、96000、192000 | clip / timeline | 每声道每秒采样数。 |
| `totalDurationSec` | number | 否 | 由 events 推得 | 0.01–300 | timeline | 音轨总长；超界事件在轨尾被切掉。 |
| `events` | array | 条件必填 | — | schema 0–512 项；运行期要求 ≥1 | timeline | 事件表。 |
| `events[].kind` | string enum | 是 | — | 同上五种 | timeline | 该事件音效。 |
| `events[].atSeconds` | number | 二选一 | — | ≥0 | timeline | 起始秒。 |
| `events[].atMilliseconds` | number | 二选一 | — | ≥0 | timeline | 起始毫秒（48 kHz 下 1 ms = 48 samples）。 |
| `events[].durationSec` | number | 否 | 0 → 用 kind 默认 | 0–30 | timeline | 事件长度。 |
| `events[].gain` | number | 否 | `1` | 0–1 | timeline | 该事件自身增益（限幅前）。 |
| `events[].seed` | integer | 否 | `42` | 任意 int | timeline | 该事件噪声种子。 |

### 15.2 五种音效与默认时长 / The five kinds

| `kind` | 中文 | English | 默认时长 |
| --- | --- | --- | --- |
| `subBassDrop` | 预告片低频轰鸣：64 Hz 塌到 27 Hz + 饱和体 + 拟音咔哒 | Trailer sub-bass boom | 1.4 s |
| `whipWhoosh` | 甩镜风：带通噪声扫到约 2.7 kHz，左右声像横移 + 湍流颤 | Whip-pan whoosh | 0.75 s |
| `laserBlast` | 蓄能→放电：上升啸叫接下行啁啾 + 低频后坐 | Charge-and-fire laser | 1.0 s |
| `glitchBurst` | 数字损坏：12–50 ms 方波嗡、采样保持噪声、环调制与断口 | Digital corruption | 0.65 s |
| `metallicImpact` | 金属板受击：七个非谐分音 + 明亮击打瞬态 | Struck metal bar | 1.1 s |

### 15.3 最小可运行调用 / Minimal call（`list`）

```json
{ "tool": "editor_synth_sfx", "arguments": { "operation": "list" } }
```

### 15.4 单个音效 / One clip

```json
{
  "tool": "editor_synth_sfx",
  "arguments": {
    "operation": "clip",
    "outputPath": "C:\\work\\audio\\impact.wav",
    "kind": "metallicImpact",
    "durationSec": 0.8,
    "gain": 0.85,
    "sampleRate": 48000,
    "seed": 7
  }
}
```

### 15.5 整条音轨 / A whole cue track

```json
{
  "tool": "editor_synth_sfx",
  "arguments": {
    "operation": "timeline",
    "outputPath": "C:\\work\\audio\\sfx_track.wav",
    "totalDurationSec": 3.0,
    "sampleRate": 48000,
    "events": [
      { "kind": "subBassDrop",   "atMilliseconds": 0,    "gain": 1.0,  "seed": 11 },
      { "kind": "whipWhoosh",    "atSeconds": 0.75,      "gain": 0.8,  "seed": 12 },
      { "kind": "metallicImpact","atMilliseconds": 1750, "gain": 0.9,  "seed": 13 },
      { "kind": "glitchBurst",   "atMilliseconds": 2625, "gain": 0.7,  "seed": 14 }
    ]
  }
}
```

### 15.6 返回字段 / Reply

`list` 回执：

| 字段 | 含义 |
| --- | --- |
| `tool`、`operation` | `"editor_synth_sfx"`、`"list"` |
| `kinds[]` | 每项 `kind` 与 `defaultDurationSeconds` |
| `sampleRate`、`defaultGain`、`defaultSeed` | 默认值 |
| `channels`、`bitsPerSample` | 恒为 2、16 |
| `maxClipSeconds`、`maxTrackSeconds`、`maxEvents` | 30、300、512 |
| `note` | 可复现性与限幅说明 |

`clip` 回执：

| 字段 | 含义 |
| --- | --- |
| `operation`、`kind`、`outputPath` | 回显与最终绝对路径 |
| `sampleRate`、`channels`、`bitsPerSample` | 实际写入格式 |
| `frames` | 每声道帧数 |
| `durationSeconds` | 实际时长（4 位小数） |
| `gain`、`seed` | 回显 |
| `peak`、`peakDbfs`、`rmsDbfs` | 实测峰值/响度（不是请求值） |
| `fileSizeBytes`、`note` | 文件大小与格式说明 |

`timeline` 回执：`operation`、`outputPath`、`sampleRate`、`channels`、`bitsPerSample`、`frames`、
`durationSeconds`、`events`（事件数）、`firstEventSeconds`、`lastEventEndSeconds`、`peak`、`peakDbfs`、
`rmsDbfs`、`fileSizeBytes`、`limiter`（恒为 `"tanh"`）、`note`。

### 15.7 行为与拒绝 / Behavior and refusals

- 事件落在"最接近其时间的采样点"上：48 kHz 下 1 ms = 48 采样，所以按毫秒写节拍表可以精确对齐拍点。
- 重叠事件相加后 `tanh` 软限幅，堆叠只会更重不会削波。
- 回执报告**真实落到文件里**的 `frames` / `peak` / `rms` / `fileSizeBytes`，不是请求值。
- 拒绝（写盘前失败，不留半个文件）：`operation` 不认识；`clip` 缺 `outputPath`/`kind` 或 kind 不认识；
  `timeline` 缺 `outputPath` 或 `events` 为空/超 512；某事件既没 `atSeconds` 也没 `atMilliseconds`、
  或两者同时给；`durationSec`/`totalDurationSec`/`sampleRate` 越界。
- 采样本文件是 16-bit PCM RIFF/WAVE、交错立体声。

### 15.8 典型组合 / Typical combinations

- **打击切音效**：`editor_synth_sfx`（`timeline`，在切点毫秒上放 `subBassDrop` + `metallicImpact`）
  → `editor_export_video_hq`（`audioPath` 指向这条 WAV）。
- **甩镜音画同步**：`editor_glitch_transition`（`whip_zoom_flash`，`cutFrame` 换算成毫秒：`ms = 帧/fps*1000`）
  + `editor_synth_sfx`（`whipWhoosh` 落在同一毫秒）。
- **BGM 之上的点缀**：把 `editor_synth_sfx` 输出的 WAV 与 BGM 在外部混音，再作为 `audioPath` 交给导出。

---

## §16 `editor_motion_shape` — 形状动效 / Shape-layer motion graphics

**中文速查.** 四个 AE Shape Layer 级程序化图形，一次调用一个（一个 Undo）：`shockwave_ring` 冲击波环、
`target_reticle` 锁定准星、`progress_bar` 底部电影进度胶囊、`star_burst` 星爆。片段严格落在
`[startFrame, endFrame)`（省略 `endFrame` 时是 `startFrame + durationFrames`），中心与半径都是画布比例 0–1。

**English.** Four procedural AE shape-layer graphics behind one tool; each call is one undoable step and
the clip is closed strictly inside `[startFrame, endFrame)`.

| 项 | 值 |
| --- | --- |
| 路由 Route | `--` package（**类 `EditorTools`**；需先 `open_project`） |
| 注册 Registered | ⚠️ 否 |
| 注解 Annotations | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 Required | `shape` |
| 保存 Semantics | 工具只改内存文档；**回复里没有 `saved`/`projectPath`**，宿主需自行 `ProjectValidator.Validate` + 原子保存 |

### 16.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 Shape | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `shape` | string enum | 是 | — | `shockwave_ring` \| `target_reticle` \| `progress_bar` \| `star_burst` | — | 要生成哪种图形。严格小写。 |
| `startFrame` | integer | 否 | `0` | ≥0 | all | 第一可见帧（含）。 |
| `endFrame` | integer | 否 | — | ≥2、> `startFrame`、≤216000 | all | 结束帧（**不含**）。省略则用 `startFrame + durationFrames`。 |
| `durationFrames` | integer | 否 | 按 shape：`14`/`30`/`60`/`12` | 2–600 | all | 只在 `endFrame` 省略时生效。 |
| `centerX` | number | 否 | `0.5` | 0–1 | shockwave_ring / target_reticle / star_burst | 爆点、锁定点或星爆中心的横向比例；`progress_bar` 忽略。 |
| `centerY` | number | 否 | `0.5` | 0–1 | 同上 | 同上，纵向比例；`progress_bar` 忽略。 |
| `maxRadiusFrac` | number | 否 | `0.65` | 0.05–1.20 | shockwave_ring | 满尺寸外半径（短边比例）。0.65 基本铺满 16:9。 |
| `strokePx` | integer | 否 | `12` | 1–200 | shockwave_ring | 满尺寸时的线宽（像素）。 |
| `radiusFrac` | number | 否 | `0.16` | 0.02–0.48 | target_reticle | 锁定后的外半径（短边比例）。 |
| `yFrac` | number | 否 | `0.94` | 0.02–0.98 | progress_bar | 胶囊纵向中心（画布高比例）。 |
| `heightPx` | integer | 否 | `8` | 2–120 | progress_bar | 胶囊高度（像素）。 |
| `points` | integer | 否 | `8` | 3–32 | star_burst | 星角数量；8 像闪光，16 像锯齿爆破。 |
| `color` | array\[3\] | 否 | 各 shape 自带（电蓝 / 信号绿 / 猩红 / 琥珀） | 每通道 0–1 | all | sRGB 强调色。 |

### 16.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_motion_shape",
  "arguments": {
    "shape": "shockwave_ring",
    "startFrame": 48,
    "endFrame": 76,
    "centerX": 0.52,
    "centerY": 0.38
  }
}
```

### 16.3 锁定准星 / Tactical reticle

```json
{
  "tool": "editor_motion_shape",
  "arguments": {
    "shape": "target_reticle",
    "startFrame": 0,
    "endFrame": 30,
    "centerX": 0.46,
    "centerY": 0.36,
    "radiusFrac": 0.14,
    "color": [0.35, 1.0, 0.42]
  }
}
```

### 16.4 四种 shape 与动画属性 / The four shapes

| `shape` | 中文 | English | 默认时长 | 写出的属性 |
| --- | --- | --- | --- | --- |
| `shockwave_ring` | 从一点爆开的炽热环，EaseOutExpo 外扩后消散 | Expanding shockwave ring | 14 | `scaleX`、`scaleY`、`opacity` |
| `target_reticle` | 战术锁定准星（外环 / 内环 / 十字 / 粗刻度），边收紧边转入 | Lock-on crosshair | 30 | `rotation`、`scaleX`、`scaleY`、`opacity` |
| `progress_bar` | 底部电影胶囊，左缘钉住、尖端随时间线性推进 | Cinema progress capsule | 60 | `positionX`、`scaleX` |
| `star_burst` | 多点星，过冲弹开后回落，末帧淡出 | Multi-point star pop | 12 | `scaleX`、`scaleY`、`rotation`、`opacity` |

### 16.5 返回字段 / Reply

| 字段 | 含义 |
| --- | --- |
| `tool` | `"editor_motion_shape"` |
| `shape` | 回显 |
| `layerId`、`layerName` | 新图层 |
| `window` | `startFrame`、`endFrame`、`frames` |
| `properties[]` | 动画属性名（拼写与 `editor_timeline.values` 一致） |
| `keyframeCount` | 这些属性的关键帧总数 |
| `note` | `Clipped strictly inside the window and published as one Undo. Save the project to keep it.` |

### 16.6 拒绝条件 / Refusals

- `shape` 不认识（`'…' is not a motion shape; use …`）。
- 窗口非法：`startFrame` < 0、窗口不足 2 帧、或结束超过 216000。
- `centerX`/`centerY` 非有限数——MCP 读取层直接 `-32602`（描述里"非有限值回落默认"是**库层**行为）。
- 库拒绝：画布装不下生成的表面、或触及图层/像素预算。
- 尺寸越界**不报错**：`strokePx`、`heightPx`、`points`、中心坐标与颜色在库里被 `Clamp` 到各自范围。

### 16.7 典型组合 / Typical combinations

- **打击切三重奏**：`editor_glitch_transition`（`cutFrame:X`）+ `editor_camera_shake`（`impactFrame:X`）
  + `editor_motion_shape`（`shockwave_ring`, `startFrame:X-6`, `endFrame:X+20`, 中心对准人物头部）。
- **战术 UI**：`editor_motion_shape`（`target_reticle`）与 `editor_motion_graphics`（`camera_rec_hud`）同窗口叠一层。
- **长镜头进度**：`editor_motion_shape`（`progress_bar`, `startFrame:0`, `endFrame` = 总帧数）当章节进度条。


## §17 `editor_export_contact_sheet` — 审片接触表 / Contact sheet

**中文速查.** 一次调用把保存好的 `.comp` 时间线渲染成一张审片用接触表 PNG，可选再逐帧导出一整串 PNG。帧由
文档真实渲染器在动画时间线上求值，等比塞进格子后垫黑边（只缩放不变形），每格左上角用内置 3×5 像素字模盖上
`f000` 帧号与 `mm:ss.mmm` 时码——**不加载任何字体文件**，因此不需要 ffmpeg、字体或网络。`sampleMode=even`
在全时长内均匀取样（首尾帧都算），`sampleMode=cuts` 取每个镜头的首帧（镜头数多于格子时按格数抽稀，空出的格子
保持黑底）。包只读，只写你点名的输出路径。

**English.** One call renders a saved `.comp` timeline into a review contact sheet, and optionally a
per-frame PNG sequence, through the document's real renderer: frames are fitted without distortion and
matted on black, and each cell is stamped with a built-in pixel font. The package is read, never written.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内读包并自行渲染，不需要运行中的编辑器） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `projectPath`（schema 只标这一个；`outputPath` 与 `sequenceDir` 至少要给一个，运行期校验） |

### 17.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `projectPath` | string | 是 | — | `.comp` 文件夹 | 绝对路径，即 `open_project` 收到的那个目录；只读。 |
| `outputPath` | string | 条件 | — | `.png` | 接触表输出文件；文件夹自动创建，已存在文件被替换。 |
| `sequenceDir` | string | 条件 | — | 文件夹 | 每帧一张 `frame_000123.png`（文件名用时间线帧号）；缺则创建。 |
| `startFrame` | integer | 否 | `0` | ≥0 | 序列起始帧（含）。 |
| `endFrame` | integer | 否 | 时间线时长 | 1–216000 | 序列结束帧（**不含**）。 |
| `columns` | integer | 否 | `4` | 1–32 | 横向格数。 |
| `rows` | integer | 否 | `3` | 1–32 | 纵向格数。 |
| `cellWidth` | integer | 否 | `320` | 8–30000 | 每格宽；整表宽 = `columns × cellWidth`。 |
| `cellHeight` | integer | 否 | `180` | 8–30000 | 每格高；整表高 = `rows × cellHeight`。 |
| `sampleCount` | integer | 否 | `columns × rows` | 1–1024（运行期还要求 ≤ `columns × rows`） | 上表取样帧数。 |
| `stampFrameBadge` | boolean | 否 | `true` | — | 是否盖帧号 + 时码角标。 |
| `sampleMode` | string enum | 否 | `even` | `even` \| `cuts` | `even` 全时长均匀；`cuts` 每镜头首帧（无片段时回落 `even`）。 |
| `maxSide` | integer | 否 | `0` | 0–30000 | **仅序列帧**：长边限制像素；`0` = 用文档原尺寸。 |

### 17.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_export_contact_sheet",
  "arguments": {
    "projectPath": "C:\\work\\shot01.comp",
    "outputPath": "C:\\work\\review\\sheet.png"
  }
}
```

### 17.3 只出逐帧序列 / Sequence only

```json
{
  "tool": "editor_export_contact_sheet",
  "arguments": {
    "projectPath": "C:\\work\\shot01.comp",
    "sequenceDir": "C:\\work\\review\\frames",
    "startFrame": 0,
    "endFrame": 240,
    "maxSide": 960
  }
}
```

### 17.4 返回字段 / Reply

| 字段 | 含义 |
| --- | --- |
| `tool`、`projectPath` | `"editor_export_contact_sheet"`、回显的包路径 |
| `canvas` | `width`、`height`、`durationFrames`、`framesPerSecond` |
| `sheet` | 未给 `outputPath` 时为 `null`；否则 `outputPath`、`width`、`height`、`columns`、`rows`、`cellWidth`、`cellHeight`、`sampleCount`、`sampledFrames`、`frames[]`、`sampleMode`、`stampFrameBadge`、`fileSizeBytes` |
| `sequence` | 未给 `sequenceDir` 时为 `null`；否则 `outputDir`、`startFrame`、`endFrame`、`frames`（张数）、`firstFile`、`lastFile`、`maxSide`、`fileSizeBytes` |
| `elapsedSeconds` | 本次渲染耗时（3 位小数） |
| `note` | 说明角标命名的是"该格采样的时间线帧" |

### 17.5 拒绝条件 / Refusals

- `outputPath` 与 `sequenceDir` 都没给；或 `projectPath` 不是含 `manifest.json` 的包目录。
- 序列区间为空、越出时间线；`columns`/`rows` 不在 1–32，`cellWidth`/`cellHeight` 不在 8–30000。
- 几何校验（`ContactSheetExporter.Validate`）在渲染前再跑一遍，失败时**一个字节都不写**。

### 17.6 典型组合 / Typical combinations

- **导出前质检**：`editor_export_contact_sheet`（`sampleMode:"cuts"`）先看每个镜头首帧 → 再
  `editor_export_video_hq`。
- **逐帧比对**：`sequenceDir` 出帧序列，供外部工具做逐帧 diff 或混剪。

---

## §18 `editor_credits_endcard` — 片尾字幕与水印 / Credits, watermark, end card

**中文速查.** 一次调用完成"收尾三件套"之一：滚动的电影片尾字幕（`credits`）、四角半透明水印（`watermark`）、
平台式双框片尾卡（`endcard`）。片尾把演职员表排成**两列齐行**（左列职位右对齐、右列姓名左对齐、共用行高），
压在上下边缘渐隐的黑底上，用**一条线性斜坡**整体从画框下方滚到上方——是真正的匀速滚动而不是抽样出来的。
所有图层都被严格裁切在 `[startFrame, endFrame)` 内，窗口外一帧都不改；文字仍是**可编辑文本**。整件事是一个
Undo。

**English.** One atomic finishing call: a scrolling credit roll, a corner watermark, or a platform end card.
Layers are clipped strictly to `[startFrame, endFrame)`, text stays editable, and the whole thing is one
Undo.

| 项 | 值 |
| --- | --- |
| 路由 | 内存文档（`CallCreditsEndCardAsync(EditorDocument, JsonObject)`）——**不读盘不写盘**，宿主 load → 校验 → 原子保存 |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `operation`、`startFrame`、`endFrame` |

> 回执里**没有** `saved` / `projectPath`：写盘是宿主的责任（与 `editor_motion_shape` 同一模式，见 §81.3 第 7 条）。

### 18.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 Operation | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `operation` | string enum | 是 | — | `credits` \| `watermark` \| `endcard` | — | 收尾类型；**大小写敏感**（`Operations.Contains(..., Ordinal)`）。 |
| `startFrame` | integer | 是 | — | ≥0 | all | 第一可见帧（含）。 |
| `endFrame` | integer | 是 | — | ≥ `startFrame` + 2、≤216000 | all | 第一不可见帧（**不含**）。 |
| `title` | string | 否 | — | ≤200 字符 | credits | 演职员表上方的标题，随表一起滚动。 |
| `entries` | array | 条件 | — | 1–40 项 | credits | 演职员表。每项 `{ role, name }`；role 与 name 都空的项被跳过。 |
| `entries[].role` | string | 否 | — | — | credits | 职位，如 `"Directed by"`；**左列、右对齐**（贴中线）。 |
| `entries[].name` | string | 否 | — | — | credits | 姓名，如 `"Ava Lin"`；**右列、左对齐**（贴中线）。 |
| `text` | string | 条件 | — | 1–200 字符 | watermark | 水印文字（账号名、时间码、项目名）。 |
| `corner` | string enum | 否 | `top-right` | `top-left` \| `top-right` \| `bottom-left` \| `bottom-right` | watermark | 水印角；分隔符无关（`topRight`/`top_right`/`top-right` 等价）。 |
| `opacity` | number | 否 | `0.45` | 0.05–1 | watermark | 文字不透明度；底片始终更淡。 |
| `headline` | string | 条件 | — | 1–200 字符 | endcard | 左框大标题。 |
| `callToAction` | string | 条件 | — | 1–200 字符 | endcard | 右框副标题/行动号召。 |
| `accentColor` | array | 否 | 暖金色（内置） | `[r,g,b]` 或 `[r,g,b,a]`，每通道 0–1 | endcard | 两框描边强调色；非法颜色回落到默认暖金。 |

### 18.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_credits_endcard",
  "arguments": {
    "operation": "credits",
    "startFrame": 720,
    "endFrame": 1020,
    "title": "A COMPOSITOR FILM",
    "entries": [
      { "role": "Directed by", "name": "Ava Lin" },
      { "role": "Edited by", "name": "Noah Reyes" }
    ]
  }
}
```

### 18.3 水印 / Corner watermark

```json
{
  "tool": "editor_credits_endcard",
  "arguments": {
    "operation": "watermark",
    "startFrame": 0,
    "endFrame": 240,
    "text": "@studio · preview",
    "corner": "bottom-right",
    "opacity": 0.4
  }
}
```

### 18.4 片尾卡 / End card

```json
{
  "tool": "editor_credits_endcard",
  "arguments": {
    "operation": "endcard",
    "startFrame": 960,
    "endFrame": 1104,
    "headline": "WATCH NEXT",
    "callToAction": "Episode 02 · Friday",
    "accentColor": [1.0, 0.78, 0.32]
  }
}
```

### 18.5 返回字段 / Reply

`tool`、`operation`、`layerCount`、`keyframeCount`、`firstFrame`、`lastFrame`（= `endFrame - 1`）、
`window{startFrame,endFrame,frames}`、`timeline{durationFrames,framesPerSecond,loop}`、`layerIds[]`、`note`。

### 18.6 拒绝条件 / Refusals

- `operation` 不认识；窗口起点 < 0、长度 < 2 帧或越出 216000 帧。
- `credits` 无有效条目；`watermark` 的 `text` 为空或超 200 字符；`endcard` 的 `headline`/`callToAction`
  为空或超 200 字符；`corner` 不在四个角内。
- 画布放不下这些图层、或层数/像素预算已到顶。被拒时**什么都不写**。

---

## §19 `editor_audio_visualizer` — 音频可视化 / Audio visualizer

**中文速查.** 从本地 `.wav` 生成 AE 风格的音频可视化：原生解码（8/16/24/32-bit PCM 与 32-bit float，单声道
或多声道，RIFF 块顺序任意）后下混单声道；每帧做 Hann 窗 DFT，拆成 `bandCount` 个 40 Hz–16 kHz 对数频段，
dBFS 经 55 dB 窗口映射到 0–1，再按帧率相关的峰值保持释放平滑（打击瞬间进、缓慢退）。结果是**每帧一个普通图像
图层**，各自严格裁切在 `[frame, frame+1)`，所以窗口外的帧与原来逐字节一致。三种风格：`BottomBars` 镜像频谱柱、
`CircularRing` 环形放射（TrapNation 风）、`GlowWaveform` 发光示波器波形。整段是一次可撤销编辑。

**English.** Decode a local WAV, run a per-frame Hann-windowed DFT over 16–64 log-spaced bands, and author
one clipped image layer per frame in one of three styles. Nothing outside the window changes.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内读包 + 解码 WAV + 写回） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `projectPath`、`wavPath` |

### 19.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `projectPath` | string | 是 | — | `.comp` 文件夹 | 含 `manifest.json` 的绝对目录。 |
| `wavPath` | string | 是 | — | `.wav` | 本地 WAV 绝对路径，≤512 MiB；8/16/24/32-bit PCM 与 32-bit float。 |
| `style` | string enum | 否 | `BottomBars` | `BottomBars` \| `CircularRing` \| `GlowWaveform` | 视觉风格；蛇形与显示空格写法也接受。 |
| `startFrame` | integer | 否 | `0` | ≥0 | 第一帧（含）；该帧的音频时间 = `frame / fps`。 |
| `endFrame` | integer | 否 | `startFrame + 90` | ≥1、单次 ≤600 帧 | 结束帧（**不含**）；若超过既有时间线则贴到时间线末尾。 |
| `bandCount` | integer | 否 | `32` | 16–64 | 对数频段数；越界**夹紧**不拒绝。 |
| `color` | object | 否 | 亮青色 | `{red,green,blue}` 必填 + `alpha`（默认 1），各 0–1 | 着色；直通 sRGB。 |
| `save` | boolean | 否 | `true` | — | `false` = 分析、生成、校验但不写盘（干跑）。 |

### 19.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_audio_visualizer",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "wavPath": "C:\\work\\audio\\bgm.wav",
    "style": "CircularRing",
    "startFrame": 0,
    "endFrame": 180,
    "bandCount": 48
  }
}
```

### 19.3 带颜色 / With a tint

```json
{
  "tool": "editor_audio_visualizer",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "wavPath": "C:\\work\\audio\\bgm.wav",
    "style": "BottomBars",
    "color": { "red": 0.2, "green": 1.0, "blue": 0.85 },
    "save": false
  }
}
```

### 19.4 返回字段 / Reply

`tool`、`projectPath`、`wavPath`、`style`、`bandCount`、`startFrame`、`endFrame`、`frameCount`（= 图层数）、
`peakLevel`（4 位小数）、`layerCount`（文档总层数）、`layerIds[]`、
`timeline{durationFrames,framesPerSecond}`、`saved`、`note`。

### 19.5 拒绝条件 / Refusals

- 整段静音（无可画的东西）、区间超过 600 帧、`style` 不认识、颜色通道越界、WAV 缺失或无法解码。
- 文档的层数上限 / 像素预算放不下这些图层。被拒时**什么都不写**；`save:false` 只做分析与校验。

---

## §20 `editor_atmosphere_backdrop` — 程序化氛围片 / Procedural atmosphere plate

**中文速查.** 用算术生成一张"电影级"氛围背景板压到镜头上并保存（不是素材库、不是下载）：`cyberpunkGridHorizon`
（紫夜天空 + 太阳切片 + 朝镜头冲来的网格地面）、`hyperspaceStarfield`（星云虚空 + 两层不同速度的种子星流）、
`volumetricSmoke`（三团视差烟）、`cinemaGradientSky`（抖动电影曲线的渐变天空，`animateShift` 时做暖色偏移）。
每种板子只读自己的字段，其余字段忽略。生成的仍是**普通图层**：之后可以重排、重定时、再调色。片段严格闭合在
`[startFrame, endFrame)`，窗外帧逐字节不变。

**English.** Lay one arithmetic atmosphere plate (four looks) over a shot as ordinary, still-editable layers,
clipped strictly to `[startFrame, endFrame)`, then save atomically.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内读包 + 生成 + 保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `projectPath`、`backdrop`、`startFrame`、`endFrame` |

### 20.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 backdrop | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `projectPath` | string | 是 | — | `.comp` 文件夹 | all | 含 `manifest.json` 的绝对目录。 |
| `backdrop` | string enum | 是 | — | `cyberpunkGridHorizon` \| `hyperspaceStarfield` \| `volumetricSmoke` \| `cinemaGradientSky` | — | 要哪种板子。 |
| `startFrame` | integer | 是 | — | 0–215998 | all | 第一可见帧（含）。 |
| `endFrame` | integer | 是 | — | 2–216000 | all | 结束帧（**不含**）；`endFrame - startFrame ≥ 2`。 |
| `horizonFrac` | number | 否 | `0.55` | 0.18–0.92 | cyberpunkGridHorizon | 地平线高度（画布高比例）。 |
| `accentColor` | object | 否 | 青色 | `{red,green,blue}` 必填，各 0–1（schema 通道默认 0.5） | cyberpunkGridHorizon | 网格、地平线辉光、太阳边缘的霓虹色。 |
| `starCount` | integer | 否 | `160` | 8–4000 | hyperspaceStarfield | 远层星数；近层是它的 1/6 长拖尾。 |
| `seed` | integer | 否 | `42` | 任意 int | hyperspaceStarfield / volumetricSmoke | 确定性种子；同种子同结果。 |
| `color` | object | 否 | 暗绯红 | `{red,green,blue}` 必填，各 0–1 | volumetricSmoke | 烟团 sRGB 着色。 |
| `opacity` | number | 否 | `0.55` | 0–1 | volumetricSmoke | 最浓烟团的不透明度；另两团按比例更淡。 |
| `topColor` | object | 条件 | — | `{red,green,blue}` 必填，各 0–1 | cinemaGradientSky | 天空顶部颜色（该 backdrop 必填）。 |
| `bottomColor` | object | 条件 | — | 同上 | cinemaGradientSky | 天空底部颜色（该 backdrop 必填）。 |
| `animateShift` | boolean | 否 | `true` | — | cinemaGradientSky | `false` 画一张静态渐变，不做暖色交叉。 |
| `save` | boolean | 否 | `true` | — | all | `false` = 生成并校验但不写盘。 |

### 20.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_atmosphere_backdrop",
  "arguments": {
    "projectPath": "C:\\work\\shot03.comp",
    "backdrop": "cyberpunkGridHorizon",
    "startFrame": 0,
    "endFrame": 120
  }
}
```

### 20.3 星空与渐变天空 / Starfield and gradient sky

```json
{
  "tool": "editor_atmosphere_backdrop",
  "arguments": {
    "projectPath": "C:\\work\\shot03.comp",
    "backdrop": "hyperspaceStarfield",
    "startFrame": 24,
    "endFrame": 144,
    "starCount": 420,
    "seed": 7
  }
}
```

```json
{
  "tool": "editor_atmosphere_backdrop",
  "arguments": {
    "projectPath": "C:\\work\\shot03.comp",
    "backdrop": "cinemaGradientSky",
    "startFrame": 0,
    "endFrame": 96,
    "topColor": { "red": 0.06, "green": 0.1, "blue": 0.3 },
    "bottomColor": { "red": 0.95, "green": 0.5, "blue": 0.2 },
    "animateShift": true
  }
}
```

### 20.4 返回字段 / Reply

`tool`、`backdrop`、`projectPath`、`layerIds[]`、`layerNames[]`、`createdLayerId`、`createdLayerName`、
`inFrame`、`outFrame`、`frames`、`layerCount`、`canvas{width,height}`、`saved`、`note`。

### 20.5 拒绝条件 / Refusals

- 窗口短于 2 帧或越出 216000 帧；`starCount` 越界；颜色通道非有限值或不在 0–1。
- 画布 / 层数 / 像素预算放不下这张板子。被拒时什么都没写。
- 单个 `NaN`/`Infinity` 数值会**回落到文档化默认值**，不是拒绝。

---

## §21 `editor_mask_reveal` — 遮罩揭示 / Matte reveal

**中文速查.** 用 AE 级"遮罩揭示"开镜或收镜：`irisCircle` 圆心圆开、`diagonalSlash` 33° 斜缝撕开、
`venetianBlinds` 七条横百叶、`splitCurtain` 双帘分开、`crossStarZoom` 四角星爆开。遮罩（默认不透明黑）盖住
光圈还没到的地方，所以只有开口处透出下面的镜头。每帧按画布尺寸栅格化一张遮罩板，并用编辑器自身的裁切操作
严格钉在 `[frame, frame+1)`——窗口前、窗口后、窗口内未被占用的帧都**逐字节不变**。光圈每帧推进一等份，在窗口
最后一帧完全打开；`reverseClose` 反过来：第一帧就全开，最后一帧全盖上（切点在这里）。整段一个 Undo。

**English.** Five matte reveals authored as one canvas-sized plate per frame, each clipped to `[frame, frame+1)`,
so nothing leaks across a frame boundary. One undoable step.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内读包 + 栅格化 + 写回） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `projectPath`、`kind` |

### 21.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `projectPath` | string | 是 | — | `.comp` 文件夹 | 含 `manifest.json` 的绝对目录。 |
| `kind` | string enum | 是 | — | `irisCircle` \| `diagonalSlash` \| `venetianBlinds` \| `splitCurtain` \| `crossStarZoom` | 揭示形状；短名 `iris`/`slash`/`blinds`/`split`/`star` 也接受。 |
| `startFrame` | integer | 否 | `0` | ≥0 | 第一帧（含）。 |
| `durationFrames` | integer | 否 | `14` | 2–240 | 揭示跨度；窗口 = `[startFrame, startFrame + durationFrames)`。每帧一块画布大小的板子，耗时为与像素预算同向增长。 |
| `reverseClose` | boolean | 否 | `false` | — | `false` 开镜（光圈从无到大）；`true` 收镜（从全开到全盖）。 |
| `matteColor` | object | 否 | 不透明黑 | `{red,green,blue}` 必填 + `alpha`（默认 1），各 0–1 | 遮罩颜色；`alpha < 1` 会让镜头透上来。非有限或越界 → 拒绝。 |
| `save` | boolean | 否 | `true` | — | `false` = 生成并校验但不写盘。 |

### 21.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_mask_reveal",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "kind": "irisCircle",
    "startFrame": 0,
    "durationFrames": 12
  }
}
```

### 21.3 收镜到切点 / Close onto the cut

```json
{
  "tool": "editor_mask_reveal",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "kind": "splitCurtain",
    "startFrame": 228,
    "durationFrames": 12,
    "reverseClose": true,
    "matteColor": { "red": 0.0, "green": 0.0, "blue": 0.0, "alpha": 1.0 }
  }
}
```

### 21.4 返回字段 / Reply

`tool`、`kind`、`reverseClose`、`window{startFrame,endFrame,frames}`、`matteColor{red,green,blue,alpha}`、
`plates`（生成的板子数）、`firstPlateFrame`、`lastPlateFrame`、`layerIds[]`、`projectPath`、`saved`、
`layerCount`、`timeline{durationFrames,framesPerSecond}`、`note`。

### 21.5 拒绝条件 / Refusals

- 窗口起点 < 0、短于 2 帧、长于 240 帧，或结束帧越出 216000。
- `matteColor` 通道非有限或不在 0–1；画布放不下、层数到顶、像素预算不够（每帧一块板子）。
- 同样参数永远栅格化出同样字节；被拒时什么都没写。

---

## §22 `editor_mix_audio_tracks` — 音频混音 / WAV mix and crossfade

**中文速查.** 把多条本地 WAV 混成一条成品 16-bit 立体声 WAV（不上传、不需要编辑器）。`operation:"mix"` 按
**采样精确**偏移叠加任意条轨道：源可以是 8/16/24/32-bit PCM 或 32-bit float、1–8 声道、8–384 kHz，多声道下混，
必要时重采样到最高源采样率（≤192 kHz）；`gain` 是线性增益，`isDuckingTrigger:true` 的轨道（人声、撞击、升调）
会把它以外的轨道压下去（默认 −8 dB、阈值 −30 dBFS、快攻慢放，侧链还前看 60 ms，且触发器自己永不被压）。
收尾是首尾升余弦淡入淡出 + 峰值归一化到 0.98，所以堆多响都不会削波。`operation:"crossfade"` 用 `overlapSec`
把两条文件接起来（`equalPower` 保能量，`linear` 保幅度）。回执报告**真实落盘**的帧数、峰值与 RMS。

**English.** Sum any number of WAV tracks at sample-accurate offsets with sidechain ducking, raised-cosine
fades and peak normalization, or crossfade two files with an equal-power or linear curve — one 16-bit stereo
WAV out, no editor and no upload.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内解码 → 混音 → 写 WAV；不读工程） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、**`idempotentHint=true`**、`openWorldHint=false` |
| 必填 | `outputPath`（schema 只标这一个；`mix` 还需要非空 `tracks`，`crossfade` 还需要两条路径，运行期校验） |

### 22.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 Operation | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `operation` | string enum | 否 | `mix` | `mix` \| `crossfade` | — | 操作类型；忽略大小写。 |
| `outputPath` | string | 是 | — | `.wav` | all | 输出 WAV；文件夹自动创建，已存在文件被一次移动替换（播放器永远看不到半个混音）。 |
| `tracks` | array | 条件 | — | 1–64 项 | mix | 轨道表；偏移可重叠，重叠处相加。 |
| `tracks[].wavPath` | string | 是 | — | `.wav` | mix | 源文件；8/16/24/32-bit PCM 或 32-bit float，1–8 声道，8–384 kHz。 |
| `tracks[].startOffsetSec` | number | 否 | `0` | ≥0 | mix | 起点秒；取到混音采样率下最近的采样点。 |
| `tracks[].gain` | number | 否 | `1` | 0–16 | mix | 该轨线性增益（0.5 = −6 dB，16 = +24 dB），在闪避与归一化之前。 |
| `tracks[].isDuckingTrigger` | boolean | 否 | `false` | — | mix | `true` = 人声/撞击/升调，会把其他轨压下去；触发器之间互不闪避。 |
| `fadeInSec` | number | 否 | `0.05` | 0–60 | mix | 头部升余弦淡入（钳到混音长度），第一帧静音。 |
| `fadeOutSec` | number | 否 | `0.35` | 0–60 | mix | 尾部升余弦淡出，最后一帧静音。 |
| `normalizePeak` | boolean | 否 | `true` | — | mix | 把成品峰值归一到 0.98；`false` 保留原始求和（16-bit 写入时钳位）。 |
| `duckGainDb` | number | 否 | `-8` | −60–0 | mix | 触发期间背景下降多少 dB；`0` 关闭闪避。 |
| `duckThresholdDb` | number | 否 | `-30` | −80–0 | mix | 视为"触发中"的电平阈值（dBFS，按 RMS 窗测）。 |
| `duckAttackSec` | number | 否 | `0.08` | 0–5 | mix | 下压时间常数；侧链前看 60 ms。 |
| `duckReleaseSec` | number | 否 | `0.35` | 0–5 | mix | 回升时间常数；太短会抽气，太长会糊住下一句。 |
| `firstWavPath` | string | 条件 | — | `.wav` | crossfade | 先播的文件。 |
| `secondWavPath` | string | 条件 | — | `.wav` | crossfade | 后播的文件（重采样到第一条的采样率）。 |
| `overlapSec` | number | 否 | `0.25` | 0–600 | crossfade | 重叠长度；`0` = 直接拼接。 |
| `curve` | string enum | 否 | `equalPower` | `equalPower` \| `linear` | crossfade | `equalPower` 保能量（两段不同录音）；`linear` 保幅度（同一段录音切两半）。 |

### 22.2 最小可运行调用 / Minimal call（`mix`）

```json
{
  "tool": "editor_mix_audio_tracks",
  "arguments": {
    "operation": "mix",
    "outputPath": "C:\\work\\audio\\final_mix.wav",
    "tracks": [
      { "wavPath": "C:\\work\\audio\\bgm.wav",      "startOffsetSec": 0.0,   "gain": 0.55 },
      { "wavPath": "C:\\work\\audio\\vo.wav",       "startOffsetSec": 1.25,  "gain": 1.0, "isDuckingTrigger": true },
      { "wavPath": "C:\\work\\audio\\impact.wav",   "startOffsetSec": 3.0,   "gain": 0.9, "isDuckingTrigger": true }
    ],
    "fadeInSec": 0.05,
    "fadeOutSec": 0.6,
    "normalizePeak": true
  }
}
```

### 22.3 交叉淡化 / Crossfade

```json
{
  "tool": "editor_mix_audio_tracks",
  "arguments": {
    "operation": "crossfade",
    "outputPath": "C:\\work\\audio\\joined.wav",
    "firstWavPath": "C:\\work\\audio\\a.wav",
    "secondWavPath": "C:\\work\\audio\\b.wav",
    "overlapSec": 0.5,
    "curve": "equalPower"
  }
}
```

### 22.4 返回字段 / Reply

`mix` 回执：`tool`、`operation`、`outputPath`、`sampleRate`、`channels`（2）、`bitsPerSample`（16）、`frames`、
`durationSeconds`、`fadeInSeconds`、`fadeOutSeconds`、`normalized`、`normalizationGain`、`peak`、`peakDbfs`、
`rmsDbfs`、`ducking{gainDb,thresholdDb,attackSeconds,releaseSeconds,activeSeconds,active}`、
`tracks[{source,startOffsetSeconds,gain,isDuckingTrigger,sourceSampleRate,sourceChannels,frames,peak,peakDbfs,resampled}]`、
`fileSizeBytes`、`note`。

`crossfade` 回执：`tool`、`operation`、`outputPath`、`firstWavPath`、`secondWavPath`、`sampleRate`、`channels`、
`bitsPerSample`、`frames`、`durationSeconds`、`overlapSeconds`、`curve`、`peak`、`peakDbfs`、`rmsDbfs`、
`fileSizeBytes`、`note`。

### 22.5 拒绝条件 / Refusals

- `operation` 不是 `mix`/`crossfade`；`mix` 缺 `tracks` 或超过 64 条；`crossfade` 缺任一条路径。
- 源 WAV 超 512 MiB、声道/采样率越界、无法解码；成品超过 600 秒或 6000 万采样。
- 任何拒绝都发生在写盘之前，不留半个文件。

### 22.6 典型组合 / Typical combinations

- `editor_synth_sfx`（出几条音效）→ `editor_mix_audio_tracks`（按切点偏移混成一条）→
  `editor_export_video_hq`（`audioPath` 指向这条成品）。

---

## §23 `editor_apply_style_bundle` — 一键电影风格套装 / Cinema style bundles

**中文速查.** 用一次调用把整条时间线"穿"上一套电影外观（不烧进源像素）。五套内置套装：`homelander_graphic_novel`
（绯红双墨漫画页）、`cyberpunk_neon`（压黑 + 青影 + 洋红高光 + 宽银幕色散）、`noir_detective`（银色单色 + 硬
暗角）、`anime_opening_pop`（抬黑 + 糖果色 + 柔光）、`retro_vhs_tape`（扫描线 + 跟踪噪声 + 色渗 + 洗过的洋红）。
每套都是**一个可撤销文件夹**，里面是原生可继续编辑的层：LUT 调色行（曲线、色彩平衡、色相/饱和度，必要时再叠
黑白/半调/VHS-CRT）、阈值化泛光、固定种子的 35 mm 颗粒、光学边缘暗角，以及 2.39:1 电影黑边。整栈压在所有
既有图层之上，文件夹与每层都严格裁切在 `[startFrame, endFrame)`。`intensity` 只缩放光学层（调色、泛光、颗粒、
暗角），黑边始终全不透明（半透明的黑边看起来像 bug）。

**English.** Dress a whole saved timeline with one of five one-click suites: a single undoable folder of
native, still-editable grade, glare, grain, vignette and 2.39:1 letterbox layers, clipped to the window.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内读包 + 组装 + 原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `projectPath`、`bundle` |

### 23.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `projectPath` | string | 是 | — | `.comp` 文件夹 | 含 `manifest.json` 的绝对目录。 |
| `bundle` | string enum | 是 | — | `homelander_graphic_novel` \| `cyberpunk_neon` \| `noir_detective` \| `anime_opening_pop` \| `retro_vhs_tape` | 套装；显示写法（`"Cyberpunk Neon"`）、枚举名与短别名（`"neon"`、`"vhs"`）也接受。 |
| `startFrame` | integer | 否 | `0` | ≥0 | 套装第一帧（含）；负值夹到 0。 |
| `endFrame` | integer | 否 | 时间线时长 | ≥0，且 ≥ `startFrame + 2` | 结束帧（**不含**）。 |
| `addCinemaLetterbox` | boolean | 否 | `true` | — | 画布比 2.39:1 更高时加纯黑边；已经 2.39:1 或更宽则不加。 |
| `intensity` | number | 否 | `0.85` | 0–1 | 光学层不透明度（调色行、泛光、颗粒、暗角）；`1` = 配方原样，黑边不缩放。 |
| `save` | boolean | 否 | `true` | — | `false` = 计算并校验但不写盘。 |

### 23.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_apply_style_bundle",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "bundle": "cyberpunk_neon",
    "startFrame": 0,
    "endFrame": 240
  }
}
```

### 23.3 只调一半强度 / Half strength, dry run

```json
{
  "tool": "editor_apply_style_bundle",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "bundle": "noir_detective",
    "intensity": 0.6,
    "addCinemaLetterbox": false,
    "save": false
  }
}
```

### 23.4 返回字段 / Reply

`tool`、`projectPath`、`bundle{id,value,displayName,description}`、`suiteLayerId`、`suiteLayerName`、
`frames{startFrame,endFrame}`、`letterbox{requested,barPixels}`、`intensity`、
`createdLayers[{layerId,name,role,opacity,clip{inFrame,outFrame}}]`、`layerCount`、`saved`、`note`。

### 23.5 拒绝条件 / Refusals

- 窗口无法承载套装（起点 < 0、长度 < 2 帧）；`bundle` 不认识；画布容不下这些图层。
- 保存前会校验拼装出的 manifest，校验不过则不写任何东西。

---

## §24 `editor_perspective_showcase` — 3D 透视展示 / Perspective showcase

**中文速查.** 一个 AE 级 3D 展示动作，全部写在原生透视轨上（`rotateX` 俯仰、`rotateY` 偏航、`perspective`
焦距），所以平面会经渲染器真正的针孔相机产生透视收缩，而不是假斜切。三种效果：`floatingCardTilt` 一张卡在
空间里漂浮一整个倾斜周期（俯仰走 sin、偏航走 cos，相差四分之一周期），同时轻推近、拉短焦距、上抬并横摆几
像素，首尾同姿可无缝循环；`orbitCarousel` 把 2–16 张卡摆上一条椭圆 3D 环并绕一整圈（`positionX` 扫椭圆、
`scaleX`/`scaleY` 承载针孔放大、`rotateY` 同步 ±60°、`opacity` 把远端雾化到 0.35）；`comicPageFlip` 是经典
漫画翻页——正面从正对翻到侧对（`rotateY` 0→85，用轨道上限代替物理 90），中点那一帧背面接手同一侧对姿态再翻正。
整次调用一个 Undo，原子保存。

**English.** Author one AE-grade 3D showcase move entirely on the native perspective tracks — pitch, yaw and
focal distance — so planes foreshorten through the renderer's real pinhole camera. One undoable step.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内读包 + 写关键帧 + 原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `effect`、`projectPath` |

### 24.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 effect | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `effect` | string enum | 是 | — | `floatingCardTilt` \| `orbitCarousel` \| `comicPageFlip` | — | 要哪种动作；每种只读自己的字段。 |
| `projectPath` | string | 是 | — | `.comp` 文件夹 | all | 含 `manifest.json` 的绝对目录。 |
| `layerId` | string | 条件 | — | UUID | floatingCardTilt / comicPageFlip | 卡片 / 正面页的图层 UUID。 |
| `layerIds` | array | 条件 | — | 2–16 个互不相同的 UUID | orbitCarousel | 环上卡片；第一个在近点，其余等角分布。 |
| `backLayerId` | string | 条件 | — | UUID | comicPageFlip | 中点之后翻出来的背面页；原本隐藏会被显示。 |
| `startFrame` | integer | 否 | `0` | ≥0 | floatingCardTilt / orbitCarousel | 第一帧（含）；负值夹到 0。 |
| `endFrame` | integer | 否 | `startFrame + 48` | ≥2 | floatingCardTilt / orbitCarousel | 结束帧（**不含**）；至少 2 帧。 |
| `flipStartFrame` | integer | 否 | `0` | ≥0 | comicPageFlip | 翻页第一帧（含）；中点是精确接缝。 |
| `durationFrames` | integer | 否 | `18` | ≥2 | comicPageFlip | 翻页长度；正反面在 `flipStartFrame + durationFrames / 2`（整除）互换，背面在最后一帧落正。 |
| `maxTiltX` | number | 否 | `14` | 0.5–45 | floatingCardTilt | 俯仰幅度（度）；符号翻转周期相位。 |
| `maxTiltY` | number | 否 | `18` | 0.5–45 | floatingCardTilt | 偏航幅度（度）。 |
| `perspective` | number | 否 | schema 无 `default`；运行期 `900`（`orbitCarousel` 950） | 100–100000 | all | 焦距（像素）；越小透视越强。`comicPageFlip` 忽略它，用渲染器自带的 900。 |
| `radiusPx` | number | 否 | `320` | 8–100000 | orbitCarousel | 水平环半径（文档像素），夹到画布宽的 42% 以免把卡推出舞台。 |
| `save` | boolean | 否 | `true` | — | all | `false` = 写关键帧并校验但不落盘。 |

### 24.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_perspective_showcase",
  "arguments": {
    "effect": "floatingCardTilt",
    "projectPath": "C:\\work\\showcase.comp",
    "layerId": "8f14e45f-ceea-467f-a1b0-9c1f7f3d2b6a",
    "startFrame": 0,
    "endFrame": 72
  }
}
```

### 24.3 环形轮播 / Carousel

```json
{
  "tool": "editor_perspective_showcase",
  "arguments": {
    "effect": "orbitCarousel",
    "projectPath": "C:\\work\\showcase.comp",
    "layerIds": [
      "11111111-1111-4111-8111-111111111111",
      "22222222-2222-4222-8222-222222222222",
      "33333333-3333-4333-8333-333333333333"
    ],
    "startFrame": 0,
    "endFrame": 96,
    "radiusPx": 420,
    "perspective": 950
  }
}
```

### 24.4 翻页 / Page flip

```json
{
  "tool": "editor_perspective_showcase",
  "arguments": {
    "effect": "comicPageFlip",
    "projectPath": "C:\\work\\showcase.comp",
    "layerId": "44444444-4444-4444-8444-444444444444",
    "backLayerId": "55555555-5555-4555-8555-555555555555",
    "flipStartFrame": 24,
    "durationFrames": 18
  }
}
```

### 24.5 返回字段 / Reply

`tool`、`projectPath`、`effect`、`startFrame`、`endFrame`、`frames`、`seamFrame`（非翻页为 `null`）、
`layers[{layerId,name,inFrame,outFrame,keys}]`、`layerCount`、`timeline{durationFrames,framesPerSecond}`、
`saved`、`note`。

### 24.6 拒绝条件 / Refusals

- 图层不存在、是分组或调整层、位置被锁定；`amplitude`/`radiusPx`/`perspective` 非有限或越界。
- 窗口短于 2 帧、翻页在时间线尾部放不下、或正反面翻到自己身上。被拒时什么都没写。

---

## §25 `editor_apply_expression` — AE 经典表达式烘焙 / Classic expressions baked

**中文速查.** 把一条 AE 经典表达式**烘成原生关键帧**（不需要表达式引擎，也不需要运行中的编辑器），一个图层
一次调用。五种：`wiggle`（种子化的平滑抖动，逐帧一键，幅度用属性自身单位——位置/透视是像素、旋转是度、
缩放是 100% 的比例、不透明度是 0–1）；`loopOut`（把属性**已有最后一键之后**重复到 `endFrame`，`pingPong`
镜像往返而不是重头再来，所以永不跳）；`bounce`（`positionY` 上带阻尼回弹的重力掉落，窗口最后一帧正好停在
起始姿态下方 `dropHeightPx`）；`pendulum`（`rotation` 上的阻尼三角摆动，从 `initialAngleDeg` 起、最后一帧回到
原姿态）；`pulseToBpm`（每拍到 `bpm` 就在 `scaleX`/`scaleY` 上打一下，衰减到下一拍）。烘焙**叠加**在既有动画上，
写普通线性键，必要时扩展时间线，片段点、遮罩、像素与其他属性一律不动。

**English.** Bake one AE classic expression into native linear keyframes on one layer: seeded wiggle, ping-pong
loopOut, damped bounce, damped pendulum, or a BPM scale pulse. Ordinary keys, no expression engine.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内读包 + 写关键帧 + 原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `projectPath`、`layerId`、`expression` |

### 25.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 expression | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `projectPath` | string | 是 | — | `.comp` 文件夹 | all | 含 `manifest.json` 的绝对目录。 |
| `layerId` | string | 是 | — | UUID | all | 要烘焙的图层（从 `get_project_state` 取）。 |
| `expression` | string enum | 是 | — | `wiggle` \| `loopOut` \| `bounce` \| `pendulum` \| `pulseToBpm` | — | 表达式种类。 |
| `property` | string enum | 条件 | — | `positionX` \| `positionY` \| `scaleX` \| `scaleY` \| `rotation` \| `rotateX` \| `rotateY` \| `perspective` \| `opacity` \| `effectAmount` | wiggle / loopOut | 要烘焙的属性。可动属性：绘图/文本层的 8 个变换属性、任意层的 `opacity`、创意调整层的 `effectAmount`。 |
| `startFrame` | integer | 否 | `0` | ≥0 | all | 第一烘焙帧（含）；`bounce` 从这里开始掉，`pendulum`/`pulseToBpm` 从这里数第一拍；`loopOut` 忽略它。 |
| `endFrame` | integer | 条件 | 按 expression | ≥1、单次 ≤2000 帧 | all | 最后一烘焙帧（**含**）。`wiggle` **必填**；`loopOut` 默认到既有时间线末帧；`pendulum`/`pulseToBpm` 默认 `startFrame + 47`（共 48 帧）；`bounce` 在省略 `durationFrames` 时把它当落点终点。 |
| `durationFrames` | integer | 否 | `24` | 2–480 | bounce | 掉落 + 回弹的帧数；显式 `endFrame` 优先。 |
| `frequencyHz` | number | 否 | wiggle `2` / pendulum `1.2` | 0.01–60 | wiggle / pendulum | 每秒周期数。 |
| `amplitude` | number | 条件 | — | >0（schema 最小 0） | wiggle | 峰值抖动，用属性自身单位；`0` 会被拒绝。 |
| `seed` | integer | 否 | `42` | 任意 int | wiggle | 确定性种子；同种子同抖动。 |
| `pingPong` | boolean | 否 | `false` | — | loopOut | `true` 镜像往返（pingpong），`false` 重头再来（cycle）。 |
| `dropHeightPx` | number | 否 | `220` | 0–100000 | bounce | 最终静止姿态相对起始的下落距离（文档像素）。 |
| `elasticity` | number | 否 | `0.55` | 0–0.95 | bounce | 每次回弹保留的冲击速度比例；`0` 是直落。 |
| `initialAngleDeg` | number | 否 | `18` | −360–360，且非零 | pendulum | 第一帧的顺时针角度。 |
| `damping` | number | 否 | `1.5` | 0–20 | pendulum | 每秒指数阻尼；`0` 不衰减。 |
| `bpm` | number | 否 | `120` | 1–1000 | pulseToBpm | 每分钟拍数。 |
| `pulseScale` | number | 否 | `0.08` | 0–2 | pulseToBpm | 峰值冲击占原缩放的比例。 |
| `save` | boolean | 否 | `true` | — | all | `false` = 烘焙并校验但不落盘。 |

### 25.2 最小可运行调用 / Minimal call（`wiggle`）

```json
{
  "tool": "editor_apply_expression",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "layerId": "8f14e45f-ceea-467f-a1b0-9c1f7f3d2b6a",
    "expression": "wiggle",
    "property": "positionX",
    "startFrame": 0,
    "endFrame": 120,
    "frequencyHz": 2.0,
    "amplitude": 18,
    "seed": 42
  }
}
```

### 25.3 抖动 / 弹跳 / 摆动 / 卡点

```json
{
  "tool": "editor_apply_expression",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "layerId": "8f14e45f-ceea-467f-a1b0-9c1f7f3d2b6a",
    "expression": "bounce",
    "startFrame": 0,
    "durationFrames": 24,
    "dropHeightPx": 260,
    "elasticity": 0.6
  }
}
```

```json
{
  "tool": "editor_apply_expression",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "layerId": "8f14e45f-ceea-467f-a1b0-9c1f7f3d2b6a",
    "expression": "pulseToBpm",
    "startFrame": 0,
    "endFrame": 96,
    "bpm": 128,
    "pulseScale": 0.12
  }
}
```

### 25.4 返回字段 / Reply

`tool`、`projectPath`、`layerId`、`layerName`、`expression`、`properties[]`（实际烘焙的属性）、
`window{firstFrame,lastFrame,frames}`、`keyframeCount`、`timeline{durationFrames,framesPerSecond}`、`saved`、
`note`。

### 25.5 拒绝条件 / Refusals

- 图层被锁定、属性该层不能动（例如给调整层 `wiggle` `positionX`）。
- 窗口超出 2000 帧或时间线/关键帧上限；`wiggle` 缺 `endFrame` 或 `amplitude ≤ 0`；`loopOut` 的属性
  少于两键；任何参数非有限或越界。被拒时什么都没写。

---

## §26 `editor_apply_bezier_curve` — 贝塞尔速度曲线 / Cubic-bezier easing

**中文速查.** 把一条 AE 风格的**三次贝塞尔速度曲线**烙到一个图层的某一个属性上，然后原子保存；不需要运行中的
编辑器。可以点名**十二个经典预设**之一（`linear`、`easeIn`、`easeOut`、`easeInOut`、`exponentialInOut`、
`slowMoEase`、`snappyWhip`、`heavyLand`、`overshootBack`、`anticipation`、`rubberBand`、`punchIn`），也可以直接给
四个控制点 `x1/y1/x2/y2`。曲线在 `startFrame..endFrame`（含两端）**逐帧采样**成线性关键帧，所以姿态走的是真正的
缓动而不是两根关键帧的近似，两端值与你给的一模一样。`y` 手柄允许离开 0–1——那是刻意的过冲与预备；`x` 手柄是
"时钟"，必须留在 0–1。数值会夹到属性自身能承受的范围（`opacity` 0–1、`scale` 大于 0），窗口外的键一律不动，
整段在编辑器里是一个 Undo。

**English.** Stamp an AE-style cubic-bezier velocity curve onto one property of one layer, sampled on every
frame of the window, from one of twelve presets or four raw control points, and save the package atomically.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内读包 + 写关键帧 + 摘要守卫原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `projectPath`、`layerId`、`property`、`startFrame`、`endFrame`、`startValue`、`endValue`；外加 `oneOf`：`preset` **或** `x1`+`y1`+`x2`+`y2`（二选一，不能都给） |

### 26.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `projectPath` | string | 是 | — | `.comp` 文件夹 | 含 `manifest.json` 的绝对目录；读入后再原子写回。 |
| `layerId` | string | 是 | — | UUID | 接收关键帧的图层。分组/调整层会拒绝它们没有的属性。 |
| `property` | string enum | 是 | — | `positionX` \| `positionY` \| `scaleX` \| `scaleY` \| `rotation` \| `rotateX` \| `rotateY` \| `perspective` \| `opacity` \| `effectAmount` | 要烙的属性。位置=绝对像素、缩放=倍率、旋转=度、透视=焦距像素、不透明度=0–1、`effectAmount`=创意特效量。 |
| `startFrame` | integer | 是 | — | ≥0 | 段首帧（含）。 |
| `endFrame` | integer | 是 | — | ≥1、严格大于 `startFrame`、段长 ≤2000 帧 | 段尾帧（**含**）。 |
| `startValue` | number | 是 | — | 属性自身范围 | `startFrame` 上的值（精确命中）。 |
| `endValue` | number | 是 | — | 属性自身范围 | `endFrame` 上的值（精确命中）。 |
| `preset` | string enum | 二选一 | — | 十二个预设（见 §26.2） | 与四个原始控制点互斥。 |
| `x1` | number | 二选一 | — | 0–1 | 第一手柄 x（时钟）。 |
| `y1` | number | 二选一 | — | 任意有限数 | 第一手柄 y；越出 0–1 = 过冲或预备下沉。 |
| `x2` | number | 二选一 | — | 0–1 | 第二手柄 x。 |
| `y2` | number | 二选一 | — | 任意有限数 | 第二手柄 y；越出 0–1 = 过冲。 |
| `save` | boolean | 否 | `true` | — | `false` = 计算并校验整段但不写盘。 |

### 26.2 十二个预设 / The twelve presets

| `preset` | 手感 | Feel |
| --- | --- | --- |
| `linear` | 匀速，无缓动 | Constant rate |
| `easeIn` | 慢起快收 | Slow in, fast out |
| `easeOut` | 快起慢收 | Fast in, slow out |
| `easeInOut` | 两头慢 | Slow at both ends |
| `exponentialInOut` | 极强的两端停顿 | Aggressive both-end hold |
| `slowMoEase` | 慢动作般的拖尾 | Slow-motion drift |
| `snappyWhip` | 甩镜式急停 | Whip snap |
| `heavyLand` | 重物落地 | Heavy landing |
| `overshootBack` | 冲过再回来（y 越界） | Overshoot then settle |
| `anticipation` | 先反向蓄力（y 越界） | Wind-up before the move |
| `rubberBand` | 橡皮筋回弹 | Elastic rebound |
| `punchIn` | 卡点式突进 | Punchy accent |

### 26.3 最小可运行调用 / Minimal call（预设）

```json
{
  "tool": "editor_apply_bezier_curve",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "layerId": "8f14e45f-ceea-467f-a1b0-9c1f7f3d2b6a",
    "property": "positionX",
    "startFrame": 0,
    "endFrame": 36,
    "startValue": -320,
    "endValue": 960,
    "preset": "snappyWhip"
  }
}
```

### 26.4 自写曲线 / Raw control points

```json
{
  "tool": "editor_apply_bezier_curve",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "layerId": "8f14e45f-ceea-467f-a1b0-9c1f7f3d2b6a",
    "property": "rotation",
    "startFrame": 48,
    "endFrame": 72,
    "startValue": -12,
    "endValue": 0,
    "x1": 0.2,
    "y1": 1.35,
    "x2": 0.7,
    "y2": 1.0
  }
}
```

### 26.5 返回字段 / Reply

`tool`、`projectPath`、`layerId`、`layerName`、`property`、`preset`（原始控制点时为 `null`）、
`controlPoints{x1,y1,x2,y2}`、`easedRange{minimum,maximum,overshoots}`、`window{startFrame,endFrame,frames,startValue,endValue}`、
`keyframeCount`、`timeline{durationFrames,framesPerSecond}`、`saved`、`note`。

### 26.6 拒绝条件 / Refusals

- `preset` 与四个控制点同时给、或都不给（`oneOf` 的两条分支都不满足）。
- `x1`/`x2` 越出 0–1；任一控制点非有限；`endFrame ≤ startFrame`；段长超过 2000 帧。
- 属性不在该图层可动的集合里；窗口越出时间线（会被扩到默认 120 帧 / 24 fps 的时间线）；包在读取后被别人改过
  （摘要守卫 `-32000`）。被拒时什么都没写。

---

## §27 `editor_vector_badge` — 矢量徽章 / Vector badges

**中文速查.** 往**已经 `open_project` 打开的包**里盖一枚抗锯齿矢量徽章，一次原子写 manifest + 一个 Undo。
徽章由**有符号距离场**栅格化，所以任何分辨率都清晰、描边保持线重：`comicSpeechBubble` 圆角漫画对话框（墨线 +
左下尾巴）、`lightningBolt` 锯齿高压闪电（带热辉光）、`neonPillBadge` 霓虹描边的深色胶囊标签、
`directionalArrow` 朝右实心箭头（做标注）、`starburstStamp` 十二角爆炸印章（促销）。中心与尺寸都是画布比例，
所以同一调用在缩略图和 4K 帧上读起来一样；`fillColor`/`strokeColor` 分别改主体与描边色，各自有内置默认。
图层会"弹"进来（从小、过冲一次、稳定），并在最后一帧前彻底缩小淡出，严格裁在 `[startFrame, endFrame)`。

**English.** Stamp one anti-aliased, distance-field vector badge (five kinds) onto the project opened with
`open_project`, as one undoable layer clipped strictly to the window.

| 项 | 值 |
| --- | --- |
| 路由 | 已打开的包（`open_project` + 宿主 `LoadOpenProjectAsync` → 应用 → 校验 → 原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `kind` |

> 与 `editor_motion_shape` / `editor_credits_endcard` 同一模式：`CallVectorBadgeAsync(document, arguments)`
> 只改内存文档，回执里**没有** `saved`/`projectPath`；宿主负责校验与写盘。**没有 `save` 参数。**

### 27.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `kind` | string enum | 是 | — | `comicSpeechBubble` \| `lightningBolt` \| `neonPillBadge` \| `directionalArrow` \| `starburstStamp` | 徽章种类；五种只在轮廓与默认配色上不同。 |
| `centerX` | number | 否 | `0.5` | 0–1 | 中心横向画布比例。 |
| `centerY` | number | 否 | `0.5` | 0–1 | 中心纵向画布比例；`0.85` 贴近画框底部。 |
| `size` | number | 否 | `0.34` | 0.05–0.95 | 直径占**短边**的比例；`0.34` 约等于画框高度的 1/3。 |
| `startFrame` | integer | 否 | `0` | ≥0 | 第一可见帧（含）。 |
| `endFrame` | integer | 否 | `startFrame + 24`（或 `startFrame + durationFrames`） | ≥2、≤216000 | 第一不可见帧（**不含**）；窗口至少 2 帧。 |
| `durationFrames` | integer | 否 | `24` | 2–216000 | 省略 `endFrame` 时用的片段长度。 |
| `fillColor` | array\[3\|4\] | 否 | 按徽章（白 / 黄 / 石板 / 绯红 / 琥珀） | 每通道 0–1 | 主体直通 sRGB；alpha < 1 让主体半透明。 |
| `strokeColor` | array\[3\|4\] | 否 | 按徽章 | 每通道 0–1 | 描边直通 sRGB。 |

### 27.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_vector_badge",
  "arguments": {
    "kind": "neonPillBadge",
    "centerX": 0.5,
    "centerY": 0.82,
    "size": 0.3,
    "startFrame": 24,
    "durationFrames": 30
  }
}
```

### 27.3 改配色 / Recolor

```json
{
  "tool": "editor_vector_badge",
  "arguments": {
    "kind": "directionalArrow",
    "centerX": 0.72,
    "centerY": 0.35,
    "size": 0.18,
    "startFrame": 0,
    "endFrame": 60,
    "fillColor": [1.0, 0.23, 0.19],
    "strokeColor": [0.05, 0.05, 0.07, 1.0]
  }
}
```

### 27.4 返回字段 / Reply

`tool`、`kind`、`layerId`、`layerName`、`window{startFrame,endFrame,frames}`、
`surface{width,height,pixels}`、`properties[]`（实际打了键的属性）、`keyframeCount`、`note`。

### 27.5 拒绝条件 / Refusals

- 没有打开的工程（先 `open_project`）；`kind` 不认识。
- 窗口短于 2 帧或结束帧越出 216000；`centerX`/`centerY` 非有限或越出 0–1；`size` 不在 0.05–0.95。
- 颜色通道非有限或越出 0–1；画布/层数/像素预算放不下这张表面。被拒时什么都没写。

---

## §28 `editor_retime_timeline` — 整片变速/改帧率 / Whole-project retime

**中文速查.** 一次调用改变整个 `.comp` 工程的**时间基**：要么换帧率（`operation:"frameRate"`，24 / 30 / 60 /
120，其实 1–120 任意整数），要么改全局播放速度（`operation:"speed"`：0.5× 慢动作、2× 快放）。**不重渲染、不重编码
任何像素**，只移动时间戳：每条轨道的出入点、每个位置/缩放/旋转/不透明度/特效关键帧、媒体片段的内容偏移与淡入
淡出与播放速度、阴影形变的窗口，全部按同一个比例缩放，所以"秒数"是守恒的——`30 → 60` 之后四秒的镜头仍是四秒
的运动，`0.5×` 之后变成八秒的慢动作。帧网格变粗时两个键落到同一目标帧会合并成一个（保留后者的姿态），保证结果
永远通过校验。

**English.** Change the time base of a whole project — frame rate or playback speed — by rescaling every
clip, key, media offset and morph window; nothing is re-rendered and the duration in seconds is preserved
(rate) or multiplied by 1 / speed (speed).

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内读包 + 重定时 + 摘要守卫原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `projectPath`、`operation` |

### 28.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 Operation | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `projectPath` | string | 是 | — | `.comp` 文件夹 | all | 含 `manifest.json` 的绝对目录；读取后原子写回。 |
| `operation` | string enum | 是 | — | `frameRate` \| `speed` | — | `frameRate` 把工程换算到 `targetFps`；`speed` 保持帧率、按 `1 / speedMultiplier` 缩放帧号。 |
| `targetFps` | integer | 条件 | — | 1–120 | frameRate | 新帧率；`30 → 60` 帧号翻倍、`24 → 120` 乘五，总秒数不变。 |
| `speedMultiplier` | number | 条件 | 运行期 `1.0` | 0.125–8 | speed | 相对实时速度；`0.5` = 慢动作（时间线加倍），`2` = 快放（减半）。 |
| `save` | boolean | 否 | `true` | — | all | `false` = 计算并校验重定时结果但不写盘。 |

### 28.2 最小可运行调用 / Minimal call（改帧率）

```json
{
  "tool": "editor_retime_timeline",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "operation": "frameRate",
    "targetFps": 60
  }
}
```

### 28.3 整片慢动作 / Whole-project slow motion

```json
{
  "tool": "editor_retime_timeline",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "operation": "speed",
    "speedMultiplier": 0.5,
    "save": true
  }
}
```

### 28.4 返回字段 / Reply

`tool`、`operation`、`projectPath`、`sourceFramesPerSecond`、`targetFramesPerSecond`、
`sourceDurationFrames`、`targetDurationFrames`、`sourceSeconds`、`targetSeconds`（6 位小数）、`trackCount`、
`keyframeCount`、`changed`（没有变化时为 `false`）、`saved`、`note`、`timeline{durationFrames,framesPerSecond,tracks}`。

### 28.5 拒绝条件 / Refusals

- `targetFps` 不在 1–120；`speedMultiplier` 不在 0.125–8；`operation` 不是 `frameRate`/`speed`。
- 工程没有时间线；换算后的时长越过格式的 216000 帧上限；某个媒体片段的播放速度会被推出它自己的
  0.125–8 范围。被拒时什么都没写。

### 28.6 典型组合 / Typical combinations

- **交付转 60 fps**：`editor_retime_timeline frameRate:60` → `editor_export_video_hq fps:60`。
- **整片慢放**：`editor_retime_timeline speed:0.5` → `editor_synth_sfx`（重算音效时间点）→ 导出。

---

## §29 `editor_analog_damage` — 模拟胶片损伤 / Analog film damage

**中文速查.** 往**已经 `open_project` 打开的包**上盖一层"老拷贝的磨损"：四种预设各一条时间线编辑，整件事是
**一个** Undo，每个生成的图层都被严格裁在 `[startFrame, endFrame)` 并且只在这段里打键，所以范围之外的前后帧
渲染结果与调用前逐字节一致。`film_scratches_dust` 叠 16mm 纵向乳剂划痕 + 灰尘（`scratchCount` 0–64、
`dustCount` 0–400、`opacity`、`seed`），并让画面在片窗里轻抖、亮度闪烁；`crt_scanlines` 用 `lineSpacingPx`
间距的横向光栅压暗画面并加镜头暗角；`vhs_tracking_glitch` 用一条从上方滚落的带子把画面横向撕开，配 dropout
雪花、色度溢出与扫描线，强度由 `intensity` 缩放（`bandCount` 1–12、`seed`）；`film_gate_weave` 让**已有**图层
在双轴上各晃几个像素、再带一丝旋转，叠加在它原有的位置/缩放/旋转动画之上，并同步补一点 cover 缩放，保证画框边缘
不会露出透明。**这些参数都是"谁用谁有"的**：不适用于当前 action 的字段即使传了也不影响结果。

**English.** Four deterministic analog-damage looks — 16mm scratches and dust, CRT scanlines, VHS
tracking failure and 35mm gate weave — applied in one call to the package opened with `open_project`,
each clipped strictly to `[startFrame, endFrame)` as one undoable step.

| 项 | 值 |
| --- | --- |
| 路由 | 已打开的包（`open_project` + 宿主 `LoadOpenProjectAsync` → 应用 → 校验 → 原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=true`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `action`、`startFrame`、`endFrame` |
| 类位置 | `EditorTools.AnalogDamage.cs` 的 `public static partial class Program`（**不是** `EditorTools`） |

> **没有 `projectPath` 参数**，也**没有** `kind` 参数：它作用于 `open_project` 打开的那份包，并自己写盘
> （这一点与 §27 的 `editor_vector_badge`、§33 的 `editor_extract_palette` 不同——那两个由宿主保存）。
> 回执里的 `projectPath` 是服务端当前打开的包路径，不是你传进来的。

### 29.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 action | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `action` | string enum | 是 | — | `film_scratches_dust` \| `crt_scanlines` \| `vhs_tracking_glitch` \| `film_gate_weave` | — | 预设名。区分大小写。Preset name, case-sensitive. |
| `startFrame` | integer | 是 | — | 0–215999 | all | 第一可见帧（含）。Clip is closed on `[startFrame, endFrame)`. |
| `endFrame` | integer | 是 | — | 2–216000，且 ≥ `startFrame + 2` | all | 第一不可见帧（**不含**）；窗口至少 2 帧。 |
| `targetLayerId` | string | 条件 | — | 工程内已存在的图层 UUID | `film_gate_weave` | **只有 gate weave 需要**：要晃动的那个图层。文件夹与调整层会被拒（它们不移动画面）。 |
| `scratchCount` | integer | 否 | `8` | 0–64 | `film_scratches_dust` | 纵向划痕条数；其中一部分是暗色压痕而非亮乳剂线。 |
| `dustCount` | integer | 否 | `45` | 0–400 | `film_scratches_dust` | 灰尘/污点/毛发颗粒数。`scratchCount + dustCount == 0` 会被拒。 |
| `lineSpacingPx` | integer | 否 | `4` | 1–64 | `crt_scanlines` | 扫描线中心间距（文档像素）；越小光栅越细。 |
| `bandCount` | integer | 否 | `4` | 1–12 | `vhs_tracking_glitch` | 生成表面上跟踪条的条数。 |
| `intensity` | number | 否 | `0.75` | 0.05–1.0 | `vhs_tracking_glitch` | 失效强度：同时缩放打键的撕裂量、溢出与雪花。 |
| `opacity` | number | 否 | `0.55`（film）/ `0.32`（scanlines） | >0 且 ≤1 | `film_scratches_dust`、`crt_scanlines` | 图层不透明度；schema **没有** `default`，默认值在运行期按 action 取。 |
| `maxOffsetPx` | number | 否 | `2.5` | >0 且 ≤50 | `film_gate_weave` | 单轴峰值偏移（文档像素）；`2.5` 像磨损拷贝，不像镜头抖动。 |
| `seed` | integer | 否 | `42` | 任意整数 | 除 `crt_scanlines` 外 | 只由它决定划痕、条带与晃动落点；同参同字节。 |
| `save` | boolean | 否 | `true` | — | all | `false` = 构建并校验预设，但不写盘。 |

### 29.2 最小可运行调用 / Minimal call（胶片划痕）

```json
{
  "tool": "editor_analog_damage",
  "arguments": {
    "action": "film_scratches_dust",
    "startFrame": 0,
    "endFrame": 72
  }
}
```

### 29.3 一条 VHS 失效带 / One VHS tracking failure

```json
{
  "tool": "editor_analog_damage",
  "arguments": {
    "action": "vhs_tracking_glitch",
    "startFrame": 96,
    "endFrame": 132,
    "bandCount": 6,
    "intensity": 0.9,
    "seed": 7
  }
}
```

### 29.4 让已有镜头在片窗里晃 / Weave an existing shot

```json
{
  "tool": "editor_analog_damage",
  "arguments": {
    "action": "film_gate_weave",
    "targetLayerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "startFrame": 0,
    "endFrame": 180,
    "maxOffsetPx": 2.5,
    "seed": 42
  }
}
```

### 29.5 返回字段 / Reply

`tool`、`action`、`window{firstFrame,lastFrame,frames}`（`lastFrame = endFrame - 1`）、`targetLayerId`
（只有 gate weave 有值，其余为 `null`）、`layers[]{id,name,kind}`（本次新增的图层；gate weave 为**空数组**）、
`saved`、`projectPath`。

各 action 新增的图层：

| action | 生成的图层 | `kind` |
| --- | --- | --- |
| `film_scratches_dust` | `Analog_FilmScratchesAndDust`（1 层，栅格 + 闪烁键） | `raster` |
| `crt_scanlines` | `Analog_CrtScanlines`（1 层，栅格） | `raster` |
| `vhs_tracking_glitch` | `Analog_VhsTrackingTear`（调整层）+ `Analog_VhsTrackingBands`（栅格） | `VhsCrt` / `raster` |
| `film_gate_weave` | 不新增；在 `targetLayerId` 上写 PositionX/PositionY/Rotation/ScaleX/ScaleY 键 | — |

### 29.6 拒绝条件 / Refusals

- 没有打开的工程（先 `open_project`）；`action` 缺失或不在这四个名字里。
- `startFrame` 不在 0–215999；`endFrame` > 216000；`endFrame - startFrame < 2`。
- `scratchCount`/`dustCount`/`lineSpacingPx`/`bandCount`/`intensity`/`opacity`/`maxOffsetPx` 越界；
  `film_scratches_dust` 且两个计数都为 0。
- `film_gate_weave` 缺 `targetLayerId`、UUID 解析失败、图层不存在，或目标是文件夹/调整层。
- 生成的表面会越过单图层像素上限或文档像素预算。被拒时**什么都没写**。

### 29.7 典型组合 / Typical combinations

- **回忆闪回**：`editor_analog_damage film_scratches_dust` → `editor_apply_film_lut preset:"kodakPortra400"`
  → `editor_export_video_hq`。
- **伪纪录片故障**：`editor_glitch_transition` 打在切点 → `editor_analog_damage vhs_tracking_glitch`
  覆盖切点前后各 18 帧 → 导出。

---

## §30 `editor_reframe_aspect_ratio` — 画幅重构图 / Aspect-ratio reframe

**中文速查.** 把一份 16:9 的工程一次性搬到竖屏 9:16（1080×1920，抖音/Reels/Shorts）、1:1 方形（1080×1080）、
横屏 16:9（1920×1080）或 2.39:1 宽银幕（2560×1080）：**画布变成目标尺寸**，而"一个统一缩放 + 一个居中偏移"
把每个图层的位置、已放置的蒙版、画布参考线与 PositionX/PositionY 关键帧一起搬过去，所以旋转、翻转、采样方式与
画面相对构图完全保留，**绝不会被拉伸**。`fitMode:"coverCrop"`（默认，社媒首选）按两个画布比例中较大的那个缩放，
铺满并裁掉溢出；`fitMode:"fitWithBlurBackdrop"` 按较小的那个缩放，整幅画面都留在画框里，并把"当前合成的柔和虚化
副本"作为新的最底层垫在空带下面——空带因此读作虚焦画面而不是死黑。**画面本身一个像素都不重采样**：已有图层的
像素文件仍在盘上原样不动，只有生成的虚化底图需要编码；写盘是原子的，并带包摘要守卫。

**English.** Retarget a saved project onto another frame — 9:16, 1:1, 16:9, 2.39:1, or any custom
width × height — with one uniform scale plus a centering offset, so every placement, placed mask,
guide and PositionX/PositionY key moves with the canvas and nothing is stretched.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内读包 + 改画布 + 摘要守卫原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `projectPath`（另需 `preset`，或 `width` + `height` 二选一） |
| 类位置 | `EditorTools.AspectReframe.cs` 的 `public static partial class EditorTools` |

### 30.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `projectPath` | string | 是 | — | 含 `manifest.json` 的目录 | 要重构画幅并保存的 `.comp` 文件夹。 |
| `preset` | string enum | 二选一 | — | `vertical9x16` \| `square1x1` \| `widescreen16x9` \| `cinema239` | 目标画幅。也接受 `9:16`、`1:1`、`16:9`、`2.39:1` 与枚举名（忽略大小写与标点）。与 `width`/`height` **互斥**。 |
| `width` | integer | 二选一 | — | 1–30000 | 自定义画布宽；必须同时给 `height`。 |
| `height` | integer | 二选一 | — | 1–30000 | 自定义画布高；必须同时给 `width`。 |
| `fitMode` | string enum | 否 | `"coverCrop"` | `coverCrop` \| `fitWithBlurBackdrop` | `coverCrop` 铺满并裁切；`fitWithBlurBackdrop` 整幅可见 + 虚化底图填带。也接受 `cover`/`crop`/`fill`/`smartcrop` 与 `fit`/`contain`/`letterbox`/`blur`/`blurbackdrop`。 |
| `save` | boolean | 否 | `true` | — | `false` = 只计算并校验重构后的 manifest，不写盘（干跑）。 |

四个预设的尺寸与宽高比：

| `preset` | 画幅 | 画布 | 典型用途 |
| --- | --- | --- | --- |
| `vertical9x16` | 9:16 | 1080 × 1920 | TikTok / Douyin / Reels / Shorts |
| `square1x1` | 1:1 | 1080 × 1080 | 方形信息流、专辑封面 |
| `widescreen16x9` | 16:9 | 1920 × 1080 | 常规横屏成片 |
| `cinema239` | 2.39:1 | 2560 × 1080 | 宽银幕 |

### 30.2 最小可运行调用 / Minimal call（转竖屏）

```json
{
  "tool": "editor_reframe_aspect_ratio",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "preset": "vertical9x16"
  }
}
```

### 30.3 整幅保留 + 虚化底图 / Fit with a blurred backdrop

```json
{
  "tool": "editor_reframe_aspect_ratio",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "preset": "vertical9x16",
    "fitMode": "fitWithBlurBackdrop",
    "save": true
  }
}
```

### 30.4 自定义画布（干跑先看结果）/ Custom frame, dry run first

```json
{
  "tool": "editor_reframe_aspect_ratio",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "width": 1440,
    "height": 1440,
    "fitMode": "coverCrop",
    "save": false
  }
}
```

### 30.5 返回字段 / Reply

`tool`、`projectPath`、`canvas{from{width,height,aspectRatio},to{width,height,aspectRatio}}`、`preset`
（用自定义尺寸时为 `null`）、`fitMode`、`scale`、`offsetX`、`offsetY`（后三者保留 6 位小数）、
`layersReframed`、`maskPlacementsReframed`、`guidesReframed`、`keyframesReframed`、`layerCount`、
`backdropLayerId`、`backdropLayerName`、`changed`、`saved`、`note`。

虚化底图（只在 `fitWithBlurBackdrop` 且确实留出空带时生成）：图层名 `Blur Backdrop`（重名会加序号），
以合成图 72% 亮度铺底：先在 360 px 长边的副本上做半径 2–24 px（长边的 3.5%）的模糊，再放大到画布，所以
再极端的画幅也不会退化成一块死色。

### 30.6 拒绝条件 / Refusals

- `projectPath` 缺失，或目录里没有 `manifest.json`。
- **同时**给了 `preset` 和 `width`/`height`，或两者都没给；`preset` 不认识；`fitMode` 不认识；`width`/`height` 不是整数。
- 文档拒绝这次重构：有位置锁定的图层、画布越过像素预算、某个 placement 会越出格式的坐标范围（300000）——
  这些在工具层被转成 `-32602`，并**不写盘**。

### 30.7 典型组合 / Typical combinations

- **横屏成片 + 竖屏切片**：`editor_reframe_aspect_ratio vertical9x16` → `editor_export_video_hq` →
  原件另存一份 `widescreen16x9`。
- **先干跑再落盘**：`save:false` 看 `scale`/`offsetX`/`offsetY` 与 `backdropLayerId`，确认后同参 `save:true`。

---

## §31 `editor_weather_particles` — 天气与余烬粒子 / Weather and ember particles

**中文速查.** 一次调用往镜头里铺一整片"大银幕天气"：它由 `WeatherAndEmbersLibrary` 写成**原生 v26 粒子调整层**
（`AdjustmentKind.ParticleSystem`），所以铺完还是一层普通图层——降不透明度、重定时、删掉都行，一个 Undo 撤掉整套。
`rainStorm` 是风力压斜的细密雨幕，从顶边进入、在重力下越落越陡；`snowfallDrift` 是慢速柔雪片，带很宽的风锥与强摇摆，
所以是"飘"不是"直落"；`fireEmbers` 从底边下方往上蹿出细小炽热余烬，在上冲气流里减速、闪烁；`sakuraPetals` 是旋转的
粉色花瓣在微风里长时间翻滚下落；`electricSparks` 从画面中心射出一束高频电火花，划出弧线后回落。**每个预设都走 alpha
混合而不是相加**，所以在过曝天空上也读得出；调色板是预设内置的，不从画面里猜。粒子由片段自己的时间基驱动，所以窗口
第一帧就已有粒子在场。

**English.** Five blockbuster weather and ember looks authored as one native particle-system
adjustment layer, clipped to `[startFrame, endFrame)` and saved with the package digest guard.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内读包 + 生成粒子层 + 摘要守卫原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `projectPath`、`preset`、`startFrame`、`endFrame` |
| 类位置 | `EditorTools.WeatherParticles.cs` 的 `public static partial class EditorTools` |

### 31.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `projectPath` | string | 是 | — | 含 `manifest.json` 的目录 | 要加天气的 `.comp` 文件夹。 |
| `preset` | string enum | 是 | — | `rainStorm` \| `snowfallDrift` \| `fireEmbers` \| `sakuraPetals` \| `electricSparks` | 天气预设。也接受下划线写法（`rain_storm`）与短名（`rain`、`snow`、`embers`、`sakura`、`sparks`）。 |
| `startFrame` | integer | 是 | — | 0–215998 | 第一可见帧（含）。 |
| `endFrame` | integer | 是 | — | 2–216000，且 ≥ `startFrame + 2` | 第一不可见帧（**不含**）。 |
| `intensity` | number | 否 | `0.85` | 0–1 | 发射强度：`0` 保持片段打开但不发射粒子，`1` 是满强度风暴。 |
| `seed` | integer | 否 | 运行期 `42` | 任意整数 | **schema 里没有 `default`**，默认值 42 在读取时生效；同 seed 复现同一片粒子。 |
| `save` | boolean | 否 | `true` | — | `false` = 构建并校验，但不写盘。 |

### 31.2 最小可运行调用 / Minimal call（雨幕）

```json
{
  "tool": "editor_weather_particles",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "preset": "rainStorm",
    "startFrame": 0,
    "endFrame": 96
  }
}
```

### 31.3 余烬升起 / Rising embers

```json
{
  "tool": "editor_weather_particles",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "preset": "fireEmbers",
    "startFrame": 120,
    "endFrame": 240,
    "intensity": 0.7,
    "seed": 7
  }
}
```

### 31.4 返回字段 / Reply

`tool`、`preset`、`projectPath`、`layerId`、`layerName`、`kind`（固定 `"ParticleSystem"`）、
`inFrame`、`outFrame`、`frames`、`intensity`、`addedLayerCount`、`layerCount`、`canvas{width,height}`、
`saved`、`note`，以及 `settings` 回显：

```text
settings: strength, presetIndex, count, emitterX, emitterY, spreadX, spreadY, speed,
          directionDeg, coneDeg, gravity, turbulence, size, lifeSeconds, glow, additive,
          colorStart[3], colorEnd[3], seed
```

`presetIndex` 就是枚举序号（`rainStorm`=0、`snowfallDrift`=1、`fireEmbers`=2、`sakuraPetals`=3、
`electricSparks`=4），`additive` 五个预设都是 `false`（alpha 混合）。

### 31.5 拒绝条件 / Refusals

- `projectPath` 缺失或目录里没有 `manifest.json`；`preset` 缺失或不认识。
- 窗口短于 2 帧、`startFrame` 越出 216000、画布越出文档限制、图层数达到 `Limits.MaxLayers`。
- `intensity` 非有限或不在 0–1。被拒时**什么都没写**（库在动文档之前就返回 `null`）。

### 31.6 典型组合 / Typical combinations

- **雨夜动作镜头**：`editor_weather_particles rainStorm` → `editor_apply_film_lut preset:"tealOrangeBlockbuster"`
  → `editor_camera_shake preset:"handheld"`。
- **MV 花瓣**：`editor_weather_particles sakuraPetals intensity:0.6` → `editor_apply_bezier_curve` 给花瓣层做
  缓入缓出 → 导出。

---

## §32 `editor_choreograph_layers` — 整排图层编排 / Layer-stack choreography

**中文速查.** 一次调用编排**整个图层栈**，而不是一帧一帧地做动画：错峰入场、自动排成动画网格、水平镜像一个人的
运动，或把若干图层切成首尾相接的镜头。四种动作都只写时间线已经在播的**普通变换轨道**，所以结果永远可以逐帧编辑；
每次调用是保存包里的一次原子编辑。`stagger` 让列出的图层从同一侧"下楼梯"：第 i 层在 `startFrame + i * stepFrames`
出现，从静止中心右侧 `slideOffsetPx` 处滑入，用一段平滑缓动落在中心，然后保持到时间线结束。`grid` 量出每个图层的
尺寸，用最大的一层当单元格（所以谁都不会被裁），把 `columns × rows` 网格居中到画布，并让每层从当前位置动画进入
自己的格子（`paddingPx` 是格间距）；静止姿态就是格子位置，所以去掉动画排版依然成立。`mirror` 把**一个**图层的运动
关于画布垂直中线镜像：每条 PositionX 键变成 `2 * canvasCenterX - x`，Rotation 与 RotateY 键取反，静止姿态与图层的
自身翻转一起镜像，**帧时间一点不动**，所以带原生媒体片的图层内容仍然对得上。`sequence` 把列出的图层重新切成每层
`framesPerLayer` 帧的连续镜头，正好铺满 `[startFrame, startFrame + count * framesPerLayer)`，无重叠无空隙，每一帧
只有一层在画面上；每层自己的键跟着它的镜头走，保持距离该片段入点的偏移不变。

**English.** Choreograph a whole layer stack in one atomic package edit — staggered entrances, an
auto-arranged animated grid, a horizontal motion mirror, or a back-to-back shot sequence — writing
ordinary, still-editable transform tracks.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内读包 + 写变换轨道 + 摘要守卫原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `action`、`projectPath`（另按 action 需要 `layerIds`/`layerId`/`columns`/`framesPerLayer`） |
| 类位置 | `EditorTools.Choreography.cs` 的 `public static partial class EditorTools`（`IsChoreographyTool` 可在 live 兜底前分发） |

### 32.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 action | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `action` | string enum | 是 | — | `stagger` \| `grid` \| `mirror` \| `sequence` | — | 编排动作。区分大小写。 |
| `projectPath` | string | 是 | — | 含 `manifest.json` 的目录 | all | 要编排的 `.comp` 文件夹。 |
| `layerIds` | array\[string\] | 条件 | — | 1–64 项，UUID 不重复 | `stagger`/`grid`/`sequence` | 要编排的图层，按楼梯顺序 / 行优先网格顺序 / 播放顺序给出。 |
| `layerId` | string | 条件 | — | 单个图层 UUID | `mirror` | 被镜像运动的那一层；它至少要有 1 个 PositionX、Rotation 或 RotateY 键。`mirror` 也接受用 `layerIds` 给一个。 |
| `startFrame` | integer | 否 | `0` | 0–215999 | `stagger`/`grid`/`sequence` | 动作起始帧；时间线不够长会自动加长以容纳。 |
| `stepFrames` | integer | 否 | `4` | 1–120 | `stagger` | 两次入场之间隔几帧。 |
| `slideDurationFrames` | integer | 否 | `12` | 2–600 | `stagger` | 一次滑动占几帧，落在它自己的最后一帧。 |
| `slideOffsetPx` | number | 否 | `120` | 1–4000 | `stagger` | 横向位移（文档像素）；正数 = 从右侧进入。 |
| `columns` | integer | 条件 | — | 1–64（且 ≤ 图层数） | `grid` | 网格列数；行数由它推出。**`grid` 必填**。 |
| `durationFrames` | integer | 否 | `16` | 2–600 | `grid` | 归位动画占几帧；最后一帧到达格子。 |
| `paddingPx` | number | 否 | `24` | 0–2000 | `grid` | 格间距（文档像素）；`0` 紧贴。 |
| `framesPerLayer` | integer | 条件 | — | 1–6000 | `sequence` | 每个镜头占几帧，所以整段长度正好是 `count * framesPerLayer`。**`sequence` 必填**。 |
| `save` | boolean | 否 | `true` | — | all | `false` = 计算并校验编排，但不写盘。 |

### 32.2 最小可运行调用 / Minimal call（错峰入场）

```json
{
  "tool": "editor_choreograph_layers",
  "arguments": {
    "action": "stagger",
    "projectPath": "C:\\work\\mv.comp",
    "layerIds": [
      "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
      "0A2E7B13-44D9-4E71-8C55-9B3F1D6A2E80"
    ],
    "stepFrames": 6,
    "slideDurationFrames": 14,
    "slideOffsetPx": 160
  }
}
```

### 32.3 动画网格 / Animated grid

```json
{
  "tool": "editor_choreograph_layers",
  "arguments": {
    "action": "grid",
    "projectPath": "C:\\work\\mv.comp",
    "layerIds": [
      "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
      "0A2E7B13-44D9-4E71-8C55-9B3F1D6A2E80",
      "3C7D9F21-5B48-4A0C-9E66-12F4B7C8D930"
    ],
    "columns": 3,
    "startFrame": 24,
    "durationFrames": 20,
    "paddingPx": 32
  }
}
```

### 32.4 首尾相接切成镜头 / Back-to-back sequence

```json
{
  "tool": "editor_choreograph_layers",
  "arguments": {
    "action": "sequence",
    "projectPath": "C:\\work\\mv.comp",
    "layerIds": [
      "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
      "0A2E7B13-44D9-4E71-8C55-9B3F1D6A2E80"
    ],
    "startFrame": 0,
    "framesPerLayer": 45
  }
}
```

### 32.5 返回字段 / Reply

`tool`、`action`、`projectPath`、`layerCount`、`timeline{exists,durationFrames,framesPerSecond,loop,trackCount}`、
`layers[]{layerId,layerName,inFrame,outFrame,positionXKeys,positionYKeys,rotationKeys,rotateYKeys}`、
`saved`、`note`。

### 32.6 拒绝条件 / Refusals

- `action` 缺失或不认识；`projectPath` 缺失或目录里没有 `manifest.json`。
- `layerIds` 少于 1 项、超过 64 项或有重复；`startFrame` < 0；`stepFrames`/`slideDurationFrames`/
  `slideOffsetPx`/`durationFrames`/`paddingPx`/`framesPerLayer` 越界；整段楼梯或序列放不进 216000 帧。
- `grid` 缺 `columns`（或 `columns` 小于 1）；`sequence` 缺 `framesPerLayer`（或小于 1）；
  `mirror` 缺 `layerId`，或该图层没有任何可镜像的键。
- 目标是文件夹、调整层、无像素层、位置锁定层或媒体片段。被拒时**什么都没写**。

### 32.7 典型组合 / Typical combinations

- **片头卡司**：`editor_choreograph_layers stagger` → `editor_motion_graphics action:"lower_third"` 做标题 →
  导出。
- **九宫格展示**：`editor_choreograph_layers grid columns:3` → `editor_perspective_showcase effect:"floatGrid"`
  → 导出。

---

## §33 `editor_extract_palette` — 主色提取与配色和谐 / Palette extraction and harmony

**中文速查.** 分析**已经 `open_project` 打开的那份文档**里某一个栅格图层的主色，并把"下一步要用的配色"一次给全：
按占比排序的色板（第一个就是主色），每个颜色同时以**直通 sRGB 0–1**、**8-bit rgb** 与**大写 `#RRGGBB`** 三种写法返回，
所以下一次调用不需要任何换算；再给互补强调色（色相 180°）、三角强调色（120°/240°）与推荐文字色（在画面平均亮度上
WCAG 对比更高的白或近黑）。**无彩色画面**没有可对立的色相，此时互补色取亮度轴的另一端、`triadicAccents` 为空数组。
`applySwatchBar:true` 时还会把同一套色板发布成画布底部的一条成品牌色卡：半透明石板底 + 每色一枚圆角色块，严格裁在
`[startFrame, endFrame)` 且**不打任何键**，一个 Undo 去掉，窗口外的帧一点不变。

**English.** Extract the dominant colors of one raster layer, receive complementary and triadic accents
plus a recommended text color, and optionally publish the same palette as a clipped swatch bar — all
from the document already opened with `open_project`.

| 项 | 值 |
| --- | --- |
| 路由 | 已打开的包（`open_project` + 宿主 `LoadOpenProjectAsync` → 应用 → 校验 → 原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | **无**（`required` 是空数组） |
| 类位置 | `EditorTools.PaletteHarmony.cs` 的 `public static partial class EditorTools`（`IsPaletteHarmonyTool` 可在 live 兜底前分发） |

> 与 §27 的 `editor_vector_badge` 同一模式：`CallPaletteHarmonyAsync(document, arguments)` 只改内存文档，
> 回执里**没有** `saved`/`projectPath`，宿主负责校验与写盘；**没有 `save` 参数**，也**没有 `projectPath` 参数**。
> 只提取色板时它**完全不改文档**。

### 33.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `layerId` | string | 否 | 文档的 active layer | 现有栅格图层 UUID | 要分析的图层；省略则用当前活动图层。给了但解析失败会报错，不会悄悄回落。 |
| `colorCount` | integer | 否 | `5` | 1–8 | 找几个颜色。纯色画面会返回更少的色块而不是重复色。`applySwatchBar:true` 时**必须**是 5。 |
| `applySwatchBar` | boolean | 否 | `false` | — | 同时把色板发布成画布底部的色卡层（一个 Undo，裁在窗口内，无关键帧）。 |
| `startFrame` | integer | 否 | `0` | ≥0 | 色卡第一可见帧（含）。 |
| `endFrame` | integer | 否 | 运行期 `startFrame + durationFrames`（schema 无 `default`） | 2–216000，且 ≥ `startFrame + 2` | 色卡第一不可见帧（**不含**）。 |
| `durationFrames` | integer | 否 | 运行期 `48`（schema 无 `default`） | 2–216000 | 省略 `endFrame` 时的片段长度（`DefaultPaletteFrames = 48`）。 |

### 33.2 最小可运行调用 / Minimal call（只看配色）

```json
{
  "tool": "editor_extract_palette",
  "arguments": {
    "colorCount": 5
  }
}
```

### 33.3 提取并发布色卡 / Extract and publish a swatch bar

```json
{
  "tool": "editor_extract_palette",
  "arguments": {
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "applySwatchBar": true,
    "startFrame": 0,
    "endFrame": 96
  }
}
```

### 33.4 返回字段 / Reply

`tool`、`layerId`、`layerName`、`colorCount`、`swatchCount`、`swatches[]{index,share,hex,color[3],rgb[3]}`、
`complementaryAccent{hex,color,rgb}`、`triadicAccents[]{hex,color,rgb}`、
`recommendedTextColor{hex,color,rgb}`、`swatchBar`（未发布时为 `null`）、`note`。

`swatchBar` 的结构：`{layerId,layerName,window{startFrame,endFrame,frames},surface{width,height}}`。
色卡图层名前缀是 `Palette_SwatchBar`。

### 33.5 拒绝条件 / Refusals

- `colorCount` 不在 1–8；`applySwatchBar:true` 但 `colorCount` 不是 5（色卡永远是 5 色）。
- 没有 `layerId` 而文档也没有活动图层；图层 UUID 不存在；该图层**没有存储像素**（不是栅格层）。
- 画面没有可见像素所以没有色板；色卡窗口非法（起点 < 0、短于 2 帧、终点越过 216000）；
  `durationFrames` 小于 2；画布或层数/像素预算放不下色卡表面。被拒时什么都没写。

### 33.6 典型组合 / Typical combinations

- **字幕配色跟着画面走**：`editor_extract_palette` 读 `recommendedTextColor` → 用它做 `editor_text` 的填充色；
  用 `complementaryAccent` 做 `editor_vector_badge` 的徽章色。
- **片尾色卡**：`editor_extract_palette applySwatchBar:true endFrame:96` → 同窗口 `editor_credits_endcard`
  压上片尾卡 → 导出。

---

## §34 `editor_lens_optics` — 真实镜头光学 / Lens optics

**中文速查.** 给一份已保存的工程加**真实镜头的物理签名**，四种动作各自一条编辑：`fisheye_impact` 绕图层光心做
径向重采样（`k1` > 0 鱼眼外鼓，< 0 枕形内收，四角始终钉住）；`edge_chromatic_dispersion` 把红通道往里、蓝通道往外
各错开，最多在四角到 `maxShiftPx`，**画面中心一点不动**，所以中部保持锐利；`anamorphic_vignette` 新增一张画布大小
的椭圆宽银幕压暗层，椭圆对垂直方向权重更大，所以**先压上下、再压左右**，片断严格裁在 `[startFrame, endFrame)` 内；
`tilt_shift_focus_band` 保留一条水平清晰带，把带子上下渐进虚化，做出微缩景观。除 `anamorphic_vignette` 之外的三
种动作**改写目标图层自己的像素**，因此会拒绝文件夹、调整层、仍在编辑中的文本/形状记录、web scene 以及禁止像素编辑
的图层；每种动作都是**一次**已验证的文档编辑，参数会导致"什么都没变"时直接拒绝而不写盘。

**English.** Four camera-lens looks — fisheye barrel/pincushion, lateral chromatic dispersion, anamorphic
vignette and tilt-shift focus band — applied to a saved package as one validated document edit each,
saved behind the digest guard.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内读包 + 改像素或加压暗层 + 摘要守卫原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `projectPath`、`action`（另按 action 需要 `layerId` 或 `startFrame` + `endFrame`） |
| 类位置 | `EditorTools.LensOptics.cs` 的 `public static partial class EditorTools` |

### 34.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 action | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `projectPath` | string | 是 | — | 含 `manifest.json` 的目录 | all | 要编辑并保存的 `.comp` 文件夹。 |
| `action` | string enum | 是 | — | `fisheye_impact` \| `edge_chromatic_dispersion` \| `anamorphic_vignette` \| `tilt_shift_focus_band` | — | 镜头光学动作。**忽略大小写**（`OrdinalIgnoreCase`），回执里回显规范小写名。 |
| `layerId` | string | 条件 | — | 现有栅格图层 UUID | 除 `anamorphic_vignette` 外 | 被改写像素的目标图层；`anamorphic_vignette` **忽略**它。 |
| `k1` | number | 否 | `0.28` | −0.75–0.75 | `fisheye_impact` | 镜头强度：正 = 鱼眼外鼓，负 = 枕形内收；四角始终钉住。 |
| `maxShiftPx` | number | 否 | `6` | 0–48 | `edge_chromatic_dispersion` | 四角红/蓝最大错位（图层像素）；中心永不偏移。`0` 不写盘。 |
| `startFrame` | integer | 条件 | — | 运行期 ≥0 | `anamorphic_vignette` | 压暗层的第一可见帧（含）。schema 里**没有** `minimum`/`maximum`，边界只在运行期校验。 |
| `endFrame` | integer | 条件 | — | 运行期 ≤216000，且 ≥ `startFrame + 1` | `anamorphic_vignette` | 第一不可见帧（**不含**）；这里只要求至少 **1** 帧（其他工具的最短窗口是 2 帧）。 |
| `strength` | number | 否 | `0.65` | 0–1 | `anamorphic_vignette` | 四角压暗量；`0` 什么都不暗，也就**不加空层**。 |
| `softness` | number | 否 | `0.45` | 0–1 | `anamorphic_vignette` | 过渡宽度；`0` 是画框边的硬边，`1` 把压暗铺满整幅。 |
| `focusYFrac` | number | 否 | `0.5` | 0–1 | `tilt_shift_focus_band` | 清晰带的位置，占图层高度的比例（顶部 0、底部 1）。 |
| `bandHeightFrac` | number | 否 | `0.28` | 0–1 | `tilt_shift_focus_band` | 清晰带的高度比例；盖满整层等于什么都不变，会被拒。 |
| `blurRadius` | integer | 否 | `6` | 0–96 | `tilt_shift_focus_band` | 虚化半径（图层像素）；`0` 不写盘。 |
| `save` | boolean | 否 | `true` | — | all | `false` = 计算并校验，但不写盘（干跑）。 |

### 34.2 最小可运行调用 / Minimal call（鱼眼）

```json
{
  "tool": "editor_lens_optics",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "action": "fisheye_impact",
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "k1": 0.35
  }
}
```

### 34.3 宽银幕压暗 / Anamorphic shade

```json
{
  "tool": "editor_lens_optics",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "action": "anamorphic_vignette",
    "startFrame": 0,
    "endFrame": 180,
    "strength": 0.65,
    "softness": 0.45
  }
}
```

### 34.4 微缩景观 / Tilt-shift

```json
{
  "tool": "editor_lens_optics",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "action": "tilt_shift_focus_band",
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "focusYFrac": 0.5,
    "bandHeightFrac": 0.28,
    "blurRadius": 6
  }
}
```

### 34.5 返回字段 / Reply

`tool`、`action`、`projectPath`、`canvas{width,height}`、`layerId`、`layerName`、`addedLayer`（压暗层为 `true`）、
`pixelsRewritten`（像素被改写为 `true`）、`changed`、`parameters`（各动作实际使用的参数；`anamorphic_vignette`
额外回显 `frames`）、`saved`、`note`。

### 34.6 拒绝条件 / Refusals

- `projectPath` 缺失或目录里没有 `manifest.json`；`action` 缺失或不认识。
- 需要 `layerId` 的动作缺它、UUID 解析失败、图层不存在，或目标是文件夹/调整层/文本或形状记录/web scene/
  禁止像素编辑的图层。
- `anamorphic_vignette` 缺 `startFrame`/`endFrame`；窗口不满足 `startFrame ≥ 0`、`endFrame ≤ 216000`、
  `endFrame ≥ startFrame + 1`；`strength:0`；画布放不进像素预算。
- 参数会导致"什么都没变"（`maxShiftPx:0`、`blurRadius:0`、`bandHeightFrac` 盖满整层）。被拒时**什么都没写**。

### 34.7 典型组合 / Typical combinations

- **MV 特写**：`editor_lens_optics edge_chromatic_dispersion maxShiftPx:8` → `editor_apply_film_lut`
  → `editor_camera_shake`。
- **城市微缩**：`editor_lens_optics tilt_shift_focus_band` → `editor_analog_damage film_scratches_dust`
  → `editor_export_video_hq`。

---

## §35 `editor_export_edl` — 剪辑表导出 / Edit list export

**中文速查.** 把一份已保存的 `.comp` 时间线导出成剪辑部门互相交换的两种形式：`format:"edl"` 写 **CMX 3600**
`.edl`（Premiere Pro、DaVinci Resolve、After Effects 都能当剪切序列导入），`format:"csv"` 写一份逗号分隔的场记表。
清单**是从时间线推导出来的**，不是存下来的：每一个画面片段边界都是一个切点，相邻切点之间的段落就是镜头，**没有任何
画面片段覆盖的段落就是黑场**（写成显式 `BL BLACK` 事件）。事件按录音顺序从 `001` 起编号，所以前一条的 record out
正好是后一条的 record in，整张表覆盖整条时间线；纯音频层与调整层**不会**产生切点。合成时间线背后没有磁带，所以
source 与 record 时码都指向时间线本身，并声明 `FCM: NON-DROP FRAME`。给出 `outputPath` 就顺带写盘（目录会被创建、
同名文件被替换、UTF-8 无 BOM），无论写不写盘，文档本身都会在回执的 `document` 字段里返回。**这个工具只读包**。

**English.** Turn a saved timeline into an edit list an NLE can ingest — a CMX 3600 `.edl` or a CSV cut
sheet — derived at every picture-clip boundary, numbered from 001 in record order, with explicit black
events; the package is only read.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（只读包；可选写 `.edl`/`.csv` 文本文件） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `projectPath` |
| 类位置 | `EditorTools.Edl.cs` 的 `public static partial class EditorTools` |

### 35.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `projectPath` | string | 是 | — | 含 `manifest.json` 的目录 | 要读的 `.comp` 包；**只读**，不会写回 manifest。 |
| `format` | string enum | 否 | `"edl"` | `edl` \| `csv` | `edl` = CMX 3600；`csv` = 场记表。一次一种格式；读取时统一转小写。 |
| `title` | string | 否 | 运行期 `"COMPOSITOR_TIMELINE"` | — | **只对 `edl` 生效**：写在 `TITLE:` 后面的剪辑名。控制字符会被换成空格。schema 里**没有** `default`。 |
| `outputPath` | string | 否 | — | **绝对**路径，扩展名必须匹配格式 | 顺带写盘；`edl` 必须以 `.edl` 结尾，`csv` 必须以 `.csv` 结尾。省略则只在回执里返回文档。 |

### 35.2 最小可运行调用 / Minimal call（回执里取 EDL）

```json
{
  "tool": "editor_export_edl",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp"
  }
}
```

### 35.3 落盘一份带标题的 EDL / Write a titled EDL

```json
{
  "tool": "editor_export_edl",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "format": "edl",
    "title": "MV_CUT_03",
    "outputPath": "C:\\work\\edl\\mv_cut_03.edl"
  }
}
```

### 35.4 场记表 / CSV cut sheet

```json
{
  "tool": "editor_export_edl",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "format": "csv",
    "outputPath": "C:\\work\\edl\\mv_cut_03.csv"
  }
}
```

### 35.5 返回字段 / Reply

`tool`、`projectPath`、`format`、`title`（`csv` 时为 `null`）、`canvas{width,height}`、
`timeline{durationFrames,framesPerSecond}`、`eventCount`、`firstRecordIn`、`lastRecordOut`、
`document`（完整文本）、`outputPath`（写盘后是绝对路径，否则 `null`）、`fileSizeBytes`（没写盘时 `null`）、`note`。

CSV 的列固定为：

```text
Shot,Reel,Clip,SourceFile,StartFrame,EndFrame,DurationFrames,FramesPerSecond,RecordIn,RecordOut
```

时码格式 `HH:MM:SS:FF`（小时两位）。没有时间线或没有画面片段时，`eventCount` 为 `0`，`document` 只含该格式的表头
（**不报错**）。

### 35.6 拒绝条件 / Refusals

- `projectPath` 缺失，或目录里没有 `manifest.json`。
- `format` 不是 `edl`/`csv`（忽略大小写）。
- `outputPath` 是相对路径；或扩展名与格式不匹配（`edl` 却给了 `.csv`，反之亦然）。
- 写盘时的 IO 故障。被拒时什么都不写。

### 35.7 典型组合 / Typical combinations

- **交给剪辑**：`editor_export_edl format:"edl"` → 在 Resolve 里套回原素材做精剪。
- **场记与制片**：`editor_export_edl format:"csv"` → 与 `editor_export_contact_sheet` 的接触表一起归档。

---

## §36 `editor_neon_stroke` — 外描边与霓虹光 / Neon stroke and outer glow

**中文速查.** 给一个**透明前景抠图**长出一圈"不会被裁掉"的外沿装饰。常见的做法是在图层内部画描边再裁到图层边界，
那条带子的**外半边会被悄悄切掉**；这个工具反过来做：读图层的 alpha 通道，按剪影建一张精确的欧氏距离场，再画一个
**兄弟图层**——它的表面在四边都按该效果的触达距离外扩，所以落在原像素之外的带子有真实的像素可待，而抠图自己的边界
一字节不变。兄弟图层插在目标**正下方**、已经对位好，并**继承目标的片段与关键帧**，所以它活得和目标一样长、动得和目标
一样多；整套装饰是**一个** Undo。三种效果：`stickerOutline` 锐利贴纸描边——剪影外 `strokeWidth` 像素的实心墨色带、
圆角、钴蓝漫画味；`neonOuterGlow` 平滑径向光晕——亮度从抠图边缘的 `intensity` 线性落到 `radius` 像素处的 0，灯管
霓虹边；`comicDropShadow` 硬边漫画投影——把剪影按 `offsetX`/`offsetY` 平移压成一整块纯色，`opacity` 控制浓度，
**没有模糊**（同一个目标调两次、给两种颜色两组偏移，就是色差故障分身）。

**English.** Grow one non-clipping outer finish — a sharp sticker contour, a smooth neon halo or a hard
comic offset shadow — as a sibling layer inserted directly below a transparent cutout, inheriting its
clip and keys, in one undoable package edit.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内读包 + 生成外沿层 + 摘要守卫原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `projectPath`、`effect`、`targetLayerId` |
| 类位置 | `EditorTools.NeonStroke.cs` 的 `public static partial class EditorTools` |

### 36.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 effect | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `projectPath` | string | 是 | — | 含 `manifest.json` 的目录 | all | 要加装饰的 `.comp` 文件夹。 |
| `effect` | string enum | 是 | — | `stickerOutline` \| `neonOuterGlow` \| `comicDropShadow` | — | 三种外沿。也接受同义词（忽略大小写）：`sticker`/`contour`、`glow`/`halo`/`neon`、`shadow`/`drop-shadow`。 |
| `targetLayerId` | string | 是 | — | 现有图层 UUID | all | 要长外沿的**透明抠图**层；不能是文件夹或调整层，且必须已有像素。 |
| `strokeWidth` | integer | 否 | `8` | 1–200 | `stickerOutline` | 墨色带在剪影外的触达距离（图层像素）；原生尺寸的图层正好等于这么多文档像素。 |
| `radius` | integer | 否 | `18` | 3–400 | `neonOuterGlow` | 光晕触达距离（图层像素）；亮度**恰好**在那里归零。 |
| `intensity` | number | 否 | `0.85` | 0.05–1 | `neonOuterGlow` | 抠图边缘处的峰值光晕 alpha。 |
| `offsetX` | integer | 否 | `12` | −1024–1024 | `comicDropShadow` | 沿图层自身 x 轴的位移，正数向右。 |
| `offsetY` | integer | 否 | `12` | −1024–1024 | `comicDropShadow` | 沿图层自身 y 轴的位移，正数向下。 |
| `opacity` | number | 否 | `0.85` | 0.05–1 | `comicDropShadow` | 纯色投影的不透明度。 |
| `color` | object | 否 | 按 effect（钴蓝 / 霓虹青 / 近黑） | 每通道 0–1 | all | 直通 sRGB 墨色；`red`/`green`/`blue` 必填，`alpha` 默认 `1` 且会**乘**到装饰上。 |
| `save` | boolean | 否 | `true` | — | all | `false` = 构建并校验，但不写盘。 |

### 36.2 最小可运行调用 / Minimal call（贴纸描边）

```json
{
  "tool": "editor_neon_stroke",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "effect": "stickerOutline",
    "targetLayerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41"
  }
}
```

### 36.3 霓虹灯管光 / Neon halo

```json
{
  "tool": "editor_neon_stroke",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "effect": "neonOuterGlow",
    "targetLayerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "radius": 24,
    "intensity": 0.9,
    "color": { "red": 0.2, "green": 0.95, "blue": 1.0, "alpha": 1.0 }
  }
}
```

### 36.4 色差故障分身 / Chromatic shadow split

```json
{
  "tool": "editor_neon_stroke",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "effect": "comicDropShadow",
    "targetLayerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "offsetX": 10,
    "offsetY": 0,
    "opacity": 0.75,
    "color": { "red": 1.0, "green": 0.15, "blue": 0.35 }
  }
}
```

### 36.5 返回字段 / Reply

`tool`、`effect`、`projectPath`、`targetLayerId`、`targetLayerName`、`createdLayerId`、`createdLayerName`、
`stackIndex`（新层在栈里的下标）、`targetIndex`、`belowTarget`（新层是否紧贴目标下方）、
`surface{width,height,originX,originY,rotation}`、`settings{strokeWidth,radius,intensity,offsetX,offsetY,opacity,
color{red,green,blue,alpha}}`（不适用当前 effect 的字段回 `0`）、`layerCount`、`canvas{width,height}`、`saved`、`note`。

### 36.6 拒绝条件 / Refusals

- `projectPath` 缺失或目录里没有 `manifest.json`；`effect` 缺失或不认识；`targetLayerId` 缺失、不是 UUID、
  或工程里没有这个图层。
- 目标是文件夹或调整层（两者都不带像素）；目标没有剪影，或对 `stickerOutline`/`neonOuterGlow` 而言
  **没有透明区域**（全不透明图层无处可长）；空白图层。
- `strokeWidth` 不在 1–200、`radius` 不在 3–400、`intensity`/`opacity` 越界、`offsetX`/`offsetY` 超出 ±1024、
  颜色通道越出 0–1。
- 外扩后的表面超出单图层像素上限或文档像素预算。被拒时**什么都没写**。

### 36.7 典型组合 / Typical combinations

- **贴纸风 K-pop 字幕**：`editor_neon_stroke stickerOutline color:白` → `editor_text` 上字幕 →
  `editor_vector_badge` 加爆炸印章。
- **霓虹招牌**：`editor_neon_stroke neonOuterGlow` → `editor_apply_film_lut` → 导出。

---

## §37 `editor_split_screen` — 多画面分屏 / Multi-picture split

**中文速查.** 一次调用把两张以上的画面摆成"成片级"版式，而不是一层一层手写变换：`twoWay` 左右（或
`vertical=false` 时上下）对切并带滑入动效；`quadrant` 2×2 反应墙；`pictureInPicture` 圆角投影画中画；
`divider` 在中间补一条强调色竖条/横条，把透明接缝变成"对决"记号。所有版式写的都是**普通**的
placement、片段和关键帧，所以结果仍然逐帧可编辑；每次调用是**一次原子编辑**，编辑器里一次 Undo 全部撤销。
`twoWay` 的两块从 `startFrame` 起可见、到 `endFrame`（**不含**）为止，`animateSlideIn` 打开时两块各自
从画外滑到位、在窗口中点完成缓动。`quadrant` 按行优先（左上、右上、左下、右下）排四块，格间留 `gutterPx`。

**English.** Build one broadcast-ready multi-picture layout in a single atomic call: a sliding two-way
split, the 2x2 reaction wall, a rounded and shadowed picture-in-picture inset, or the accent bar that turns
a transparent gutter into a versus mark.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（类 `EditorTools`；服务进程内读包 + 版式库 + 摘要守卫原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `action`、`projectPath`、`startFrame`、`endFrame` |
| 类位置 | `EditorTools.SplitScreen.cs` 的 `public static partial class EditorTools` |

### 37.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 action | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `action` | string enum | 是 | — | `twoWay` \| `quadrant` \| `pictureInPicture` \| `divider` | — | 四种版式，严格区分大小写。 |
| `projectPath` | string | 是 | — | 含 `manifest.json` 的目录 | all | 要排版的 `.comp` 文件夹。 |
| `leftOrTopLayerId` | string | 否 | — | 现有图层 UUID | `twoWay` | 左（`vertical=false` 时上）面板图层；与 `rightOrBottomLayerId` 成对给，或在 `layerIds` 里给两个。 |
| `rightOrBottomLayerId` | string | 否 | — | 现有图层 UUID | `twoWay` | 右（或下）面板图层。 |
| `pipLayerId` | string | 否 | — | 现有图层 UUID | `pictureInPicture` | 变成内嵌画面的图层；也接受 `layerId` 或单元素 `layerIds`。 |
| `layerIds` | array\<string\> | 否 | — | 1–4 个互不重复的 UUID | `quadrant` 要 4 个；`twoWay` 2 个；`pictureInPicture` 1 个 | `quadrant` 必需且按行优先；`twoWay` 左/上在前。 |
| `startFrame` | integer | 是 | — | 0 – **215998**（`MaxFrames − 2`） | all | 版式首个可见帧（含）；时间线不够长会自动增长。 |
| `endFrame` | integer | 是 | — | **2 – 216000**，且 ≥ `startFrame + 2` | all | **不含**的结束帧。 |
| `vertical` | boolean | 否 | `true` | — | `twoWay`、`divider` | `true` 竖切（左右两块/竖条）；`false` 横切（上下两块/横条）。 |
| `gutterPx` | number | 否 | `8` | **0 – 512**，且要窄到每块至少留 1 像素 | `twoWay`、`quadrant` | 面板间的文档像素间距；间距本身透明，直到 `divider` 盖住它。 |
| `animateSlideIn` | boolean | 否 | `true` | — | `twoWay` | `true` 每块从各自外侧滑入；`false` 只摆位并写片段，不写关键帧。 |
| `corner` | string enum | 否 | `bottom-right` | `top-left` \| `top-right` \| `bottom-left` \| `bottom-right` | `pictureInPicture` | 内嵌画面落在哪个角；也接受 `BottomRight`/`bottomRight`、`left-top` 以及 `tl`/`tr`/`bl`/`br`。 |
| `widthFrac` | number | 否 | `0.28` | **0.05 – 0.95** | `pictureInPicture` | 内嵌画面宽度占画布宽的比例；高度由画面自身宽高比决定。 |
| `marginPx` | number | 否 | `28` | **0 – 512**，且小于画布的一半 | `pictureInPicture` | 内嵌画面距所贴两条画布边的文档像素距离。 |
| `thicknessPx` | number | 否 | `8` | **1 – 400**，且不超过它横跨的那一维 | `divider` | 强调条的文档像素厚度。 |
| `color` | array\<number\> | 否 | 不透明白 | 3 或 4 个通道，每个 **0–1** | `divider` | `[r, g, b]` 或 `[r, g, b, a]`；alpha 会**烘进**条子像素。 |
| `save` | boolean | 否 | `true` | — | all | `false` = 只在分离草稿里算完并校验，不写盘。 |

### 37.2 两路对切 / Two-way split

```json
{
  "tool": "editor_split_screen",
  "arguments": {
    "action": "twoWay",
    "projectPath": "C:\\work\\reaction.comp",
    "leftOrTopLayerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "rightOrBottomLayerId": "B2D8E901-4A7F-4C33-8E55-71C0A9F3D268",
    "startFrame": 0,
    "endFrame": 240,
    "gutterPx": 12,
    "animateSlideIn": true
  }
}
```

`vertical=false` 时同样的参数把画面横切上/下两块，两块仍各自从外缘滑入。

### 37.3 2×2 反应墙 / Reaction wall

```json
{
  "tool": "editor_split_screen",
  "arguments": {
    "action": "quadrant",
    "projectPath": "C:\\work\\reaction.comp",
    "layerIds": [
      "11111111-1111-4111-8111-111111111111",
      "22222222-2222-4222-8222-222222222222",
      "33333333-3333-4333-8333-333333333333",
      "44444444-4444-4444-8444-444444444444"
    ],
    "startFrame": 0,
    "endFrame": 300,
    "gutterPx": 8
  }
}
```

### 37.4 圆角投影画中画 / Picture-in-picture inset

```json
{
  "tool": "editor_split_screen",
  "arguments": {
    "action": "pictureInPicture",
    "projectPath": "C:\\work\\reaction.comp",
    "pipLayerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "startFrame": 24,
    "endFrame": 240,
    "corner": "bottom-right",
    "widthFrac": 0.32,
    "marginPx": 36
  }
}
```

`pictureInPicture` 会在**图层自己的像素**上打圆角蒙版，并补一圈描边和一层柔和投影（尺寸随内嵌画面走）；
图层**已经**带的描边、投影或蒙版会被保留，不会重复叠加。

### 37.5 中间强调条 / Accent divider bar

```json
{
  "tool": "editor_split_screen",
  "arguments": {
    "action": "divider",
    "projectPath": "C:\\work\\reaction.comp",
    "startFrame": 0,
    "endFrame": 240,
    "vertical": true,
    "thicknessPx": 10,
    "color": [1.0, 0.82, 0.18, 1.0]
  }
}
```

条子是一条**普通图层**，落在栈顶，所以之后还能改色、加动画或被别的图层遮住。

### 37.6 返回字段 / Reply

`tool`、`action`、`projectPath`、`canvas{width,height}`、`vertical`、`startFrame`、`endFrame`、
`timeline{exists,durationFrames,framesPerSecond,loop,trackCount}`（无时间线时 `{exists:false}`）、
`layers[{layerId,layerName,visible,x,y,width,height,hasMask,inFrame,outFrame,positionXKeys,positionYKeys}]`
（每个请求到的图层一条，坐标保留 6 位小数）、`createdLayerIds[]`（本次新建的图层，`divider` 的条子就在这里）、
`saved`、`note`。

### 37.7 拒绝条件 / Refusals

- `action` 缺失或不在四个值里；`projectPath` 缺失或目录里没有 `manifest.json`。
- `startFrame` 为负或超过 215998；`endFrame` 小于 `startFrame + 2` 或超过 216000。
- 面板图层数量不对（`quadrant` 不是恰好 4 个、`twoWay` 不是恰好 2 个、`pictureInPicture` 不是恰好 1 个）
  或出现重复 UUID。
- 目标是文件夹、调整层、没有像素的图层、锁定位置的图层，或带原生媒体片段的图层。
- `gutterPx`/`marginPx`/`thicknessPx`/`widthFrac` 越界，或间距宽到让面板不足 1 像素；
  `color` 不是 3–4 个 0–1 的有限数。被拒时**什么都没写**。

### 37.8 典型组合 / Typical combinations

- **反应视频**：`editor_split_screen quadrant` → `editor_smart_caption topTicker` 加新闻条 →
  `editor_export_video_hq` 出片。
- **前后对比**：`editor_split_screen twoWay vertical=false` 上"调色前"、下"调色后" →
  `editor_split_screen divider` 补一条金线。
- **解说画中画**：主画面 → `editor_split_screen pictureInPicture` 叠主播 →
  `editor_kinetic_title_v2 typewriter` 上人名条。

---

## §38 `editor_motion_path` — 图层路径飞行 / Layer motion paths

**中文速查.** 把图层沿一条**真实曲线**飞出去，并**逐帧烘成关键帧**，而不是你手算几十个关键帧：`quadratic_arc`
一段二次贝塞尔弧、`elliptical_orbit` 闭合椭圆轨道、`figure_eight` 8 字无限循环。窗口是**闭区间**
`[startFrame, endFrame]`，长度必须落在 2–2000 帧；`loops` 控制绕几圈，`1` 正好回到起点、小数则停在半途。
`orientAlongPath` 打开时按切线写 `Rotation`，让图层**朝着飞行方向**（`quadratic_arc` 默认开、
`elliptical_orbit` 默认关、`figure_eight` 忽略）。

**English.** Fly one layer along a real curve — a quadratic arc, a closed ellipse or a figure-eight — baked
to position keys frame by frame, with optional tangent-aligned rotation.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（类 `EditorTools`；读包 + 曲线库逐帧烘帧 + 摘要守卫原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `action`、`projectPath`、`layerId` |
| 类位置 | `EditorTools.MotionPath.cs` 的 `public static partial class EditorTools` |

### 38.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 action | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `action` | string enum | 是 | — | `quadratic_arc` \| `elliptical_orbit` \| `figure_eight` | — | 也接受同义词（忽略大小写）：`quadraticArc`/`arc`/`bezier`、`ellipticalOrbit`/`orbit`/`ellipse`、`figureeight`/`figure8`/`eight`/`infinity`。 |
| `projectPath` | string | 是 | — | 含 `manifest.json` 的目录 | all | 要改的 `.comp` 文件夹。 |
| `layerId` | string | 是 | — | 现有图层 UUID | all | 要飞的图层。文件夹、调整层、锁定位置、带媒体/网格/固定片段的图层会被拒绝。 |
| `startFrame` | integer | 否 | `0` | ≥ 0 | all | 飞行首个帧（含）。时间线增长而不是被裁。 |
| `endFrame` | integer | 否 | `startFrame + 59` | **1 – 215999**，窗口须为 **2 – 2000** 帧 | all | 飞行末帧（**含**）。 |
| `startX` | number | 否 | 图层当前中心 x | ±**1000000** | `quadratic_arc` | 第一个锚点中心的 x。 |
| `startY` | number | 否 | 图层当前中心 y | ±**1000000** | `quadratic_arc` | 第一个锚点中心的 y。 |
| `controlX` | number | 否 | — | ±**1000000** | `quadratic_arc` | 控制点 x，**必需**。 |
| `controlY` | number | 否 | — | ±**1000000** | `quadratic_arc` | 控制点 y，**必需**。 |
| `endX` | number | 否 | — | ±**1000000** | `quadratic_arc` | 末锚点中心 x，**必需**。 |
| `endY` | number | 否 | — | ±**1000000** | `quadratic_arc` | 末锚点中心 y，**必需**。 |
| `centerX` | number | 否 | 图层当前中心 x | ±**1000000** | `elliptical_orbit`、`figure_eight` | 轨道中心 x。 |
| `centerY` | number | 否 | 图层当前中心 y | ±**1000000** | `elliptical_orbit`、`figure_eight` | 轨道中心 y。 |
| `radiusX` | number | 否 | — | **0.5 – 1000000** | `elliptical_orbit` | 水平半径（文档像素），**必需**。 |
| `radiusY` | number | 否 | — | **0.5 – 1000000** | `elliptical_orbit` | 垂直半径，**必需**。 |
| `widthPx` | number | 否 | — | **0.5 – 1000000** | `figure_eight` | 8 字横向总跨度，**必需**。 |
| `heightPx` | number | 否 | — | **0.5 – 1000000** | `figure_eight` | 8 字纵向总跨度，**必需**。 |
| `loops` | number | 否 | `1.0` | **0.01 – 16** | `elliptical_orbit`、`figure_eight` | 绕几圈；`1` 正好闭合到起点，小数停在途中。 |
| `orientAlongPath` | boolean | 否 | `quadratic_arc` 为 `true`，`elliptical_orbit` 为 `false` | — | `quadratic_arc`、`elliptical_orbit` | 是否逐帧按切线写 `Rotation`；`figure_eight` 忽略。 |
| `save` | boolean | 否 | `true` | — | all | `false` = 算完并校验，不写盘。 |

### 38.2 二次贝塞尔弧 / Quadratic arc

```json
{
  "tool": "editor_motion_path",
  "arguments": {
    "action": "quadratic_arc",
    "projectPath": "C:\\work\\mv.comp",
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "startFrame": 0,
    "endFrame": 90,
    "controlX": 1400,
    "controlY": 120,
    "endX": 380,
    "endY": 980,
    "orientAlongPath": true
  }
}
```

### 38.3 椭圆轨道 / Elliptical orbit

```json
{
  "tool": "editor_motion_path",
  "arguments": {
    "action": "elliptical_orbit",
    "projectPath": "C:\\work\\mv.comp",
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "startFrame": 0,
    "endFrame": 120,
    "centerX": 960,
    "centerY": 540,
    "radiusX": 420,
    "radiusY": 160,
    "loops": 1,
    "orientAlongPath": true
  }
}
```

### 38.4 8 字无限循环 / Figure eight

```json
{
  "tool": "editor_motion_path",
  "arguments": {
    "action": "figure_eight",
    "projectPath": "C:\\work\\mv.comp",
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "startFrame": 0,
    "endFrame": 180,
    "centerX": 960,
    "centerY": 540,
    "widthPx": 900,
    "heightPx": 420,
    "loops": 2
  }
}
```

### 38.5 返回字段 / Reply

`tool`、`action`、`projectPath`、`layerId`、`layerName`、`window{firstFrame,lastFrame,frames}`、
`curve{action, firstFrame, lastFrame, …}`（`quadratic_arc` 回 `start`/`control`/`end` 三个 `[x,y]` 与
`orientAlongPath`；`elliptical_orbit` 回 `center`、`radiusX`、`radiusY`、`loops`、`orientAlongPath`；
`figure_eight` 回 `center`、`widthPx`、`heightPx`、`loops`）、
`timeline{exists,durationFrames,framesPerSecond,loop,trackCount}`、
`track{exists,inFrame,outFrame,positionXKeys,positionYKeys,rotationKeys,firstPose,lastPose,firstRotation,lastRotation}`
（`firstPose`/`lastPose` 是 `[x,y]`，只在有位移键时出现）、`saved`、`note`。

### 38.6 拒绝条件 / Refusals

- `action` 缺失或不认识；`projectPath` 缺失或没有 `manifest.json`；`layerId` 缺失、不是 UUID，或工程里没有该图层。
- 目标是文件夹、调整层、没有像素的图层、锁定位置的图层，或带媒体/网格/固定片段的图层。
- `quadratic_arc` 缺 `controlX`/`controlY`/`endX`/`endY`；`elliptical_orbit` 缺 `radiusX`/`radiusY`；
  `figure_eight` 缺 `widthPx`/`heightPx`。
- 任一座标越出 ±1000000；半径或跨度不在 0.5–1000000；整条路径落点离原点超过 1000000 像素。
- `loops` 不在 0.01–16；`startFrame` 为负；`endFrame` 不晚于 `startFrame`；窗口不在 2–2000 帧之间。
  被拒时**什么都没写**。

### 38.7 典型组合 / Typical combinations

- **飞入标题**：`editor_kinetic_title_v2 typewriter` 出字幕 → `editor_motion_path quadratic_arc` 把整组飞入 →
  `editor_camera_shake` 补冲击。
- **环绕产品**：`editor_procedural_texture brushedMetal` 出一块金属板 → `editor_motion_path elliptical_orbit`
  让徽章绕它转 → `editor_optical_flare` 补光。
- **MV 漂浮**：`editor_motion_path figure_eight loops:2` → `editor_mask_reveal` → 出片。

---

## §39 `editor_kinetic_title_v2` — 高燃动态标题 v2 / Kinetic titles v2

**中文速查.** 用一个工具做出四种"高燃"标题，全部由**可编辑文本层**组成，一次调用一次 Undo：`typewriter`
逐字打出来（`showCursor` 打开时还有一枚跟随打字的方块光标并一路闪到窗口末）、`scramble` 像坏掉的信号那样
先乱码再逐帧锁字（乱码取自**这一行自己的字符**，所以宽度不跳）、`glitch` 把标题拆成红/青两个鬼影夹着实心
字按种子抖动、`wordPop` 一词一顿地弹入（最后一个词用强调色）。每个图层都被严格裁剪在 `[startFrame, endFrame)`
里：窗口之前/之后的帧一字节不变，而且每个写下的关键帧都落在自己的片段内，所以不会溢到相邻镜头。

**English.** Four high-burn kinetic title looks built from ordinary editable text layers, each call one
Undo, every layer clipped strictly inside `[startFrame, endFrame)`.

| 项 | 值 |
| --- | --- |
| 路由 | 内存文档（`CallKineticTitleV2Async(EditorDocument, JsonObject)`）——**不读盘不写盘**，宿主 load → 校验 → 原子保存 |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `effect`、`text` |
| 类位置 | `EditorTools.KineticTitleV2.cs` 的 `public static partial class EditorTools` |

### 39.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 effect | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `effect` | string enum | 是 | — | `typewriter` \| `scramble` \| `glitch` \| `wordPop` | — | 四种效果，严格区分大小写。 |
| `text` | string | 是 | — | 1 – **200** 字符，连续空白折成单空格 | all | 要排的文字；`wordPop` 另限最多 **24** 个词。 |
| `startFrame` | integer | 否 | `0` | ≥ 0 | all | 标题首个可见帧（含）。 |
| `endFrame` | integer | 否 | — | ≥ `startFrame + 2` | `typewriter`、`glitch` | 首个**不可见**帧（**不含**），这两个效果**必需**；`scramble`/`wordPop` 忽略它、改用各自的帧数推窗口。 |
| `yFrac` | number | 否 | `0.5` | **0.02 – 0.98** | `typewriter` | 这一行的垂直中心占画布高的比例。 |
| `showCursor` | boolean | 否 | `true` | — | `typewriter` | 是否有跟随打字的闪烁方块光标。 |
| `decodeFrames` | integer | 否 | `18` | **2 – 240** | `scramble` | 解码花多少帧（每帧多锁一个真字符）。 |
| `holdFrames` | integer | 否 | `30` | **1 – 6000** | `scramble` | 解码完成后停留多少帧。 |
| `jitterPx` | number | 否 | `8` | **0.5 – 64** | `glitch` | 标题最大水平偏移（文档像素）。 |
| `framesPerWord` | integer | 否 | `8` | **1 – 240** | `wordPop` | 一个词到下一个词之间隔多少帧。 |
| `seed` | integer | 否 | `42` | ≥ 0 | `scramble`、`glitch` | 乱码与抖动节奏的种子；同种子永远重排出同样的帧。 |
| `color` | array\<number\> | 否 | 预设自带墨色（打字机暖白 / 乱码荧光绿） | 3 或 4 个通道，每个 **0–1** | `typewriter`、`scramble` | 墨色。 |
| `accentColor` | array\<number\> | 否 | 暖琥珀 | 3 或 4 个通道，每个 **0–1** | `wordPop` | 最后一个词的墨色。 |

### 39.2 打字机 / Typewriter

```json
{
  "tool": "editor_kinetic_title_v2",
  "arguments": {
    "effect": "typewriter",
    "text": "WE ARE LIVE",
    "startFrame": 0,
    "endFrame": 72,
    "yFrac": 0.52,
    "showCursor": true
  }
}
```

### 39.3 信号乱码解码 / Scramble decode

```json
{
  "tool": "editor_kinetic_title_v2",
  "arguments": {
    "effect": "scramble",
    "text": "SIGNAL LOST",
    "startFrame": 0,
    "decodeFrames": 18,
    "holdFrames": 36,
    "seed": 7
  }
}
```

`scramble` **不要**给 `endFrame`：窗口由 `decodeFrames + holdFrames` 推出来。

### 39.4 RGB 抖动标题 / Glitch jitter headline

```json
{
  "tool": "editor_kinetic_title_v2",
  "arguments": {
    "effect": "glitch",
    "text": "SYSTEM ERROR",
    "startFrame": 0,
    "endFrame": 48,
    "jitterPx": 14,
    "seed": 3
  }
}
```

### 39.5 逐词弹入 / Word-by-word pop

```json
{
  "tool": "editor_kinetic_title_v2",
  "arguments": {
    "effect": "wordPop",
    "text": "THIS IS THE DROP",
    "startFrame": 0,
    "framesPerWord": 6,
    "accentColor": [1.0, 0.72, 0.16, 1.0]
  }
}
```

### 39.6 返回字段 / Reply

`tool`、`effect`、`layerCount`、`keyframeCount`、`firstFrame`、`lastFrame`（= 内部 `endFrame − 1`）、
`window{startFrame,endFrame,frames}`、`timeline{durationFrames,framesPerSecond,loop}`、`layerIds[]`、`note`。
**没有** `saved`、**没有** `projectPath`——写盘是宿主的责任。

### 39.7 拒绝条件 / Refusals

- `effect` 缺失或不在四个值里；`text` 缺失、空白或超过 200 字符；`wordPop` 超过 24 个词。
- `typewriter`/`glitch` 缺 `endFrame`，或 `endFrame < startFrame + 2`；窗口超出 216000 帧。
- `scramble` 的 `decodeFrames` 小于 2 或 `holdFrames` 小于 1；`wordPop` 的 `framesPerWord` 小于 1。
- 画布放不下这些图层（文档像素预算或图层预算超限）。被拒时**什么都没写**。

### 39.8 典型组合 / Typical combinations

- **开场高燃**：`editor_kinetic_title_v2 glitch` → `editor_camera_shake` → `editor_glitch_transition` 切镜。
- **打字机人名条**：`editor_smart_caption cinematicSubtitle` 铺底 → `editor_kinetic_title_v2 typewriter`
  打人名 → `editor_neon_stroke stickerOutline` 加贴纸边。
- **歌词式弹字**：`editor_import_lyrics` 拆行 → 每行 `editor_kinetic_title_v2 wordPop` 对齐卡点。

---

## §40 `editor_smart_caption` — 安全区字幕 / Safe-area captions

**中文速查.** 一次调用铺一种"平台级"字幕：`cinematicSubtitle` 电影下三分之一（白主行 + 更小的副行，
缩进到水平安全区、按底部安全线上叠，`includeBackdropBar` 打开时两行底下有半透明底板）、`subjectCallout`
主体标注（在 `startFrame` 量出目标图层剪影，把标注浮到**没有主体的那一侧**，并按该列换行，永不压住主体）、
`topTicker` 顶部新闻条（满宽条钉在顶边，`tickerText` 匀速从右缘外向左侧滚出）、`wordHighlight` 逐词卡拉
OK（1–16 个词各占一个时隙，整句保持压暗、轮到的词亮成 `highlightColor`）。每个图层同样严格裁在
`[startFrame, endFrame)` 内。

**English.** Typeset one platform-grade caption look — film subtitle, subject callout, top ticker or
karaoke word highlight — from editable text layers plus one rectangle where a plate or bar belongs.

| 项 | 值 |
| --- | --- |
| 路由 | 内存文档（`CallSmartCaptionAsync(EditorDocument, JsonObject)`）——**不读盘不写盘**，宿主 load → 校验 → 原子保存 |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `operation`、`startFrame`、`endFrame` |
| 类位置 | `EditorTools.SmartCaption.cs` 的 `public static partial class EditorTools` |

### 40.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 operation | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `operation` | string enum | 是 | — | `cinematicSubtitle` \| `subjectCallout` \| `topTicker` \| `wordHighlight` | — | 四种字幕，严格区分大小写。 |
| `startFrame` | integer | 是 | — | ≥ 0 | all | 字幕首个可见帧（含）。 |
| `endFrame` | integer | 是 | — | ≥ `startFrame + 2` | all | 首个**不可见**帧（**不含**）；`wordHighlight` 还要求每个词至少 1 帧。 |
| `primaryText` | string | 否 | — | 1 – **400** 字符 | `cinematicSubtitle` | 观众先读的那一行；连续空白折成单空格。 |
| `secondaryText` | string | 否 | — | — | `cinematicSubtitle` | 译文/第二行，排得比主行小、在其下方。 |
| `safeMarginFrac` | number | 否 | **0.08** | **0 – 0.4** | `cinematicSubtitle` | 安全区相对每条画布边的内缩比例。 |
| `includeBackdropBar` | boolean | 否 | `true` | — | `cinematicSubtitle` | 是否在文字底下画半透明底板。 |
| `subjectLayerId` | string | 否 | — | 现有图层 UUID | `subjectCallout` | 镜头主体图层；标注避开它在 `startFrame` 的包围盒。 |
| `captionText` | string | 否 | — | 1 – **400** 字符 | `subjectCallout` | 要排的标注文字。 |
| `paddingPx` | number | 否 | **24** | **0 – 400** | `subjectCallout` | 主体包围盒与标注底板之间的文档像素间距。 |
| `tickerText` | string | 否 | — | 1 – **240** 字符 | `topTicker` | 要滚动播出的文字。 |
| `barHeightPx` | number | 否 | **56** | **16 – 400**，且不超过画布高的 40% | `topTicker` | 新闻条的文档像素高度。 |
| `barColor` | array\<number\> | 否 | 近黑半透明 | 3 或 4 个通道，每个 **0–1** | `topTicker` | 条的墨色；**alpha 就是条的不透明度**。 |
| `words` | array\<string\> | 否 | — | **1 – 16** 个非空词 | `wordHighlight` | 按阅读顺序给出的词。 |
| `highlightColor` | array\<number\> | 否 | 暖琥珀 | 3 或 4 个通道，每个 **0–1** | `wordHighlight` | 亮起那个词的墨色。 |

### 40.2 电影双语字幕 / Cinematic subtitle

```json
{
  "tool": "editor_smart_caption",
  "arguments": {
    "operation": "cinematicSubtitle",
    "startFrame": 48,
    "endFrame": 144,
    "primaryText": "DON'T LOOK BACK",
    "secondaryText": "别回头",
    "safeMarginFrac": 0.08,
    "includeBackdropBar": true
  }
}
```

### 40.3 主体标注 / Subject callout

```json
{
  "tool": "editor_smart_caption",
  "arguments": {
    "operation": "subjectCallout",
    "startFrame": 96,
    "endFrame": 192,
    "subjectLayerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "captionText": "This is the part everyone screenshots",
    "paddingPx": 28
  }
}
```

主体在左就推到右、在右就推到左；某一侧完全没空位时**拒绝**而不是压到主体上。

### 40.4 顶部新闻条 / Top ticker

```json
{
  "tool": "editor_smart_caption",
  "arguments": {
    "operation": "topTicker",
    "startFrame": 0,
    "endFrame": 300,
    "tickerText": "BREAKING  ·  the drop is at 00:42  ·  tickets on sale now",
    "barHeightPx": 64,
    "barColor": [0.05, 0.05, 0.07, 0.85]
  }
}
```

### 40.5 逐词点亮 / Word highlight

```json
{
  "tool": "editor_smart_caption",
  "arguments": {
    "operation": "wordHighlight",
    "startFrame": 0,
    "endFrame": 96,
    "words": ["WE", "DON'T", "STOP", "HERE"],
    "highlightColor": [1.0, 0.72, 0.16, 1.0]
  }
}
```

### 40.6 返回字段 / Reply

`tool`、`effect`（**注意：回执键名是 `effect`，参数名却是 `operation`**）、`layerCount`、`keyframeCount`、
`firstFrame`、`lastFrame`、`window{startFrame,endFrame,frames}`、`bounds{x,y,width,height}`（字幕实际占的
文档像素框，保留 4 位小数）、`timeline{durationFrames,framesPerSecond,loop}`、`layerIds[]`、`note`。
**没有** `saved`/`projectPath`。

### 40.7 拒绝条件 / Refusals

- `operation` 缺失或不在四个值里；缺 `startFrame`/`endFrame`；`endFrame < startFrame + 2`。
- `cinematicSubtitle` 的 `primaryText` 空白或超过 400 字符；`safeMarginFrac` 越出 0–0.4。
- `subjectCallout` 的 `subjectLayerId` 缺失、不是 UUID、工程里没有该图层或该图层没有包围盒；
  **画布上没有可用的自由列**；`captionText` 空白或超过 400 字符；`paddingPx` 越出 0–400。
- `topTicker` 的 `tickerText` 空白或超过 240 字符；`barHeightPx` 不在 16–400 或超过画布高 40%。
- `wordHighlight` 的 `words` 为空或超过 16 个（含空白词）；窗口容不下“每词至少 1 帧”。
- 画布放不下这些图层。被拒时**什么都没写**。

### 40.8 典型组合 / Typical combinations

- **纪录片外宣**：`editor_cinematic_flow match_cut_zoom` → `editor_smart_caption cinematicSubtitle` →
  `editor_atmosphere_backdrop` 铺氛围。
- **竖屏短视频**：`editor_project_template tiktok-9x16-60fps` → `editor_smart_caption topTicker` →
  `editor_export_video_hq`。
- **科普标注**：`editor_split_screen pictureInPicture` → `editor_smart_caption subjectCallout` 指着画面中心。

---

## §41 `editor_procedural_texture` — 程序化材质板 / Procedural texture plates

**中文速查.** 给一个镜头加一层**确定性**程序化材质，落成**普通可编辑栅格图层**再存盘：`brushedMetal`
抛光金属板（细横向拉丝 + 两处柔高光 + 几道发丝划痕）、`vintagePaper` 旧暖纸（大片霉斑、纸纤维颗粒、
压暗的边框和灰尘）、`comicHalftone` 45° 漫画网点（点在斜向色调坡上膨胀）、`blueprintGrid` 蓝图（重工程
网格 + 淡细分 + 画好的图框）。**没有素材下载**、不需要运行中的编辑器。片段闭在 `[startFrame, endFrame)`，
所以窗口之前/之后的帧与未改动的镜头**逐字节相同**。

**English.** Add one deterministic procedural plate — brushed metal, aged paper, comic halftone or a
cyanotype blueprint — as an ordinary editable raster layer, anchored by seed, saved atomically.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（类 `EditorTools`；服务进程内生成像素 + 写素材 + 摘要守卫原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `projectPath`、`texture`、`startFrame`、`endFrame` |
| 类位置 | `EditorTools.ProceduralTexture.cs` 的 `public static partial class EditorTools` |

### 41.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 texture | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `projectPath` | string | 是 | — | 含 `manifest.json` 的目录 | all | 要加材质的 `.comp` 文件夹。 |
| `texture` | string enum | 是 | — | `brushedMetal` \| `vintagePaper` \| `comicHalftone` \| `blueprintGrid` | — | 每种材质**只读自己的字段**，其余忽略。 |
| `startFrame` | integer | 是 | — | 0 – **215998** | all | 材质板首个可见帧（含）。 |
| `endFrame` | integer | 是 | — | **2 – 216000**，且 ≥ `startFrame + 2` | all | **不含**的结束帧。 |
| `baseColor` | object | 否 | 中性铝色 | `{red*,green*,blue*}`，各 **0–1**（缺省 .5） | `brushedMetal` | 金属的 sRGB 底色；高光与暗部会**乘**进它，中灰像钢、偏暖像黄铜。 |
| `streakIntensity` | number | 否 | **0.25** | **0 – 1** | `brushedMetal` | 拉丝强度；0 是平光板，上限是重拉丝。 |
| `paperTint` | object | 否 | 暖黄奶白 | `{red*,green*,blue*}`，各 0–1 | `vintagePaper` | 纸的 sRGB 底色。 |
| `grainAmount` | number | 否 | **0.18** | **0 – 1** | `vintagePaper` | 纤维与纸纹强度；0 是光滑纸。 |
| `dotColor` | object | 否 | 漫画黑 | `{red*,green*,blue*}`，各 0–1 | `comicHalftone` | 网点的 sRGB 墨色。 |
| `bgColor` | object | 否 | 半调为暖纸白、蓝图为青蓝 | `{red*,green*,blue*}`，各 0–1 | `comicHalftone`、`blueprintGrid` | 印这张板的纸色。 |
| `cellSizePx` | integer | 否 | **12** | **2 – 256** | `comicHalftone` | 网屏节距（文档像素）；越小网越细。 |
| `dotRadiusRatio` | number | 否 | **0.38** | **0.05 – 1** | `comicHalftone` | 最大点半径占半个格对角线的比例；满点时整格并成实墨。 |
| `majorGridPx` | integer | 否 | **64** | **4 – 2048** | `blueprintGrid` | 重网格节距（文档像素）。 |
| `minorSubdivisions` | integer | 否 | **4** | **1 – 16** | `blueprintGrid` | 每格内的细分数量；节距细到栅格化不了时细分家族会被丢掉。 |
| `lineColor` | object | 否 | 淡青 | `{red*,green*,blue*}`，各 0–1 | `blueprintGrid` | 线色。 |
| `seed` | integer | 否 | **42** | — | `brushedMetal`、`vintagePaper` | 确定性种子；同种子复现同样的拉丝、划痕、霉斑、纤维和灰尘。 |
| `opacity` | number | 否 | 金属 **1**、纸 **0.85**、半调 **0.45**、蓝图 **1** | **0 – 1** | all | 图层不透明度，方便之后在编辑器里再调。 |
| `save` | boolean | 否 | `true` | — | all | `false` = 生成并校验，不写盘。 |

> **数值约定.** 颜色对象只接受 `red`/`green`/`blue` 三个键（全必填，各 0–1），没有 `alpha`。
> 数值参数出现 **NaN 或无穷**时**回落到上面的默认值**，出现**有限但越界**的值时**夹到边界**——这两条和
> “越界就拒”的其他工具不同，见 §81.3。

### 41.2 抛光金属 / Brushed metal

```json
{
  "tool": "editor_procedural_texture",
  "arguments": {
    "projectPath": "C:\\work\\product.comp",
    "texture": "brushedMetal",
    "startFrame": 0,
    "endFrame": 300,
    "baseColor": { "red": 0.72, "green": 0.74, "blue": 0.78 },
    "streakIntensity": 0.34,
    "seed": 11
  }
}
```

### 41.3 旧纸 / Vintage paper

```json
{
  "tool": "editor_procedural_texture",
  "arguments": {
    "projectPath": "C:\\work\\product.comp",
    "texture": "vintagePaper",
    "startFrame": 0,
    "endFrame": 300,
    "grainAmount": 0.24,
    "opacity": 0.8,
    "seed": 5
  }
}
```

### 41.4 漫画网点 / Comic halftone

```json
{
  "tool": "editor_procedural_texture",
  "arguments": {
    "projectPath": "C:\\work\\product.comp",
    "texture": "comicHalftone",
    "startFrame": 0,
    "endFrame": 240,
    "cellSizePx": 10,
    "dotRadiusRatio": 0.42,
    "dotColor": { "red": 0.09, "green": 0.09, "blue": 0.11 }
  }
}
```

### 41.5 蓝图 / Blueprint grid

```json
{
  "tool": "editor_procedural_texture",
  "arguments": {
    "projectPath": "C:\\work\\product.comp",
    "texture": "blueprintGrid",
    "startFrame": 0,
    "endFrame": 240,
    "majorGridPx": 80,
    "minorSubdivisions": 5,
    "lineColor": { "red": 0.7, "green": 0.95, "blue": 1.0 }
  }
}
```

### 41.6 返回字段 / Reply

`tool`、`texture`、`projectPath`、`layerIds`、`layerNames`、`createdLayerId`、`createdLayerName`、
`inFrame`、`outFrame`、`frames`（= `outFrame − inFrame`）、`opacity`、`layerCount`、
`canvas{width,height}`、`saved`、`note`。

### 41.7 拒绝条件 / Refusals

- `projectPath` 缺失或没有 `manifest.json`；`texture` 缺失或不认识。
- 片段短于 **2** 帧；`startFrame` 为负或超过 215998；`endFrame` 大于 216000 或不足 `startFrame + 2`。
- 颜色键缺失 `red`/`green`/`blue`，或通道超出 0–1（**注意**：`streakIntensity`/`grainAmount` 等标量越界
  会被**夹紧**而不是拒绝，见 §81.3）。
- `cellSizePx`、`dotRadiusRatio`、`majorGridPx`、`minorSubdivisions` 的组合让画布超出文档像素预算。
  被拒时**什么都没写**。

### 41.8 典型组合 / Typical combinations

- **产品特写**：`editor_procedural_texture brushedMetal` → `editor_lens_optics` 加鱼眼 →
  `editor_optical_flare` 补高光。
- **漫画风**：`editor_procedural_texture comicHalftone` → `editor_manga_overlay` 集中线 →
  `editor_neon_stroke neonOuterGlow`。
- **纪录片档案感**：`editor_procedural_texture vintagePaper` → `editor_analog_damage` →
  `editor_apply_film_lut`。

---

## §42 `editor_project_template` — 一键工程模板 / Project templates

**中文速查.** 用一条命令从四套**标准化模板**建/改一个 `.comp`：`operation=list` 只回目录（画布、帧率、长度、
时间线分段、安全区边距），**不读盘**；`operation=apply` 写入模板结构——画布与帧率、一组**原生仍可编辑**的
占位栈（满画布背景 + 居中标题占位 + 名为 `Safe Area Reference` 的文件夹与标明平台边距的标签）、四条安全区
参考线和名为 `Timeline Segments` 的文件夹（每段一条按自己帧窗裁剪的标记），所以时间线第一眼就读得出分镜。
已经是 `.comp` 的目录会**原地重配**（自己的作品保留、上一次模板留下的栈被替换而不是叠加），空目录或不存在
的目录则新建工程。

**English.** Create or reconfigure a `.comp` project from one of four standardized edit templates — canvas,
frame rate, safe-area guides and a segment-marked timeline — in one call, with no running editor.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（类 `EditorTools`；服务进程内建工程 + 写素材 + 摘要守卫原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `operation` |
| 类位置 | `EditorTools.ProjectTemplate.cs` 的 `public static partial class EditorTools` |

### 42.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 operation | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `operation` | string enum | 是 | **`list`** | `list` \| `apply` | — | `list` 只报目录、什么都不改；`apply` 把一套模板建到盘上。 |
| `templateId` | string enum | 否（`apply` 时必须） | — | 见 §42.4 的四个 id | `apply` | 用哪套模板。 |
| `projectPath` | string | 否（`apply` 时必须） | — | 绝对 `.comp` 目录 | `apply` | 已有包则原地重配；空目录或不存在则新建。 |
| `title` | string | 否 | 模板名 | ≤ **200** 字符 | `apply` | 写进标题占位的工程标题。 |
| `save` | boolean | 否 | `true` | — | `apply` | `false` = 建好并校验，不写盘。 |

### 42.2 列目录 / List

```json
{ "tool": "editor_project_template", "arguments": { "operation": "list" } }
```

### 42.3 建/重配工程 / Apply

```json
{
  "tool": "editor_project_template",
  "arguments": {
    "operation": "apply",
    "templateId": "youtube-16x9-60fps",
    "projectPath": "C:\\work\\episode01.comp",
    "title": "Episode 01 — The Drop"
  }
}
```

### 42.4 模板目录 / Template catalog

| `templateId` | 画布 | fps | 长度 | 用途 |
| --- | --- | --- | --- | --- |
| `youtube-16x9-60fps` | 1920 x 1080 | 60 | 600 帧 | 横屏长视频/正片 |
| `tiktok-9x16-60fps` | 1080 x 1920 | 60 | 900 帧 | 竖屏短视频 |
| `bilibili-amv-60fps` | 1920 x 1080 | 60 | 1800 帧 | AMV/剪辑向长片 |
| `square-promo-30fps` | 1080 x 1080 | 30 | 450 帧 | 方形投放/社媒宣传 |

### 42.5 返回字段 / Reply

`operation=list` 时：`tool`、`operation`（`"list"`）、`count`、`templates[]`（每项
`id`、`displayName`、`width`、`height`、`framesPerSecond`、`durationFrames`、`durationSeconds`、`aspect`、
`description`、`segments[{name,start,end,inFrame,outFrame}]`、
`safeArea{left,top,right,bottom,caption,guides[{axis,position}]}`）、`note`。

`operation=apply` 时：`tool`、`operation`（`"apply"`）、`projectPath`、`created`（是否新建）、
`template{…同上一条目录项…}`、`projectTitle`、`canvas{width,height,aspect}`、
`timeline{durationFrames,framesPerSecond,durationSeconds,trackCount}`、
`placeholders{backgroundLayerId,titleLayerId,safeAreaFolderId,segmentFolderId,guideCount,layerCount,imageCount}`、
`segments[{name,layerId,inFrame,outFrame}]`、`saved`、`note`。

### 42.6 拒绝条件 / Refusals

- `operation` 缺失或不是 `list`/`apply`。
- `apply` 缺 `templateId`（或 id 不在四套里）；缺 `projectPath`。
- 目标目录**既不是工程也不是空目录**；工程里有锁定图层；已有动画比模板时间线更长——
  这些都会在**不写任何东西**的情况下失败。
- `title` 超过 200 字符。被拒时**什么都没写**。

### 42.7 典型组合 / Typical combinations

- **开新片**：`editor_project_template apply youtube-16x9-60fps` →
  `editor_assemble_storyboard` 灌分镜 → `editor_apply_style_bundle` 定调。
- **竖屏开工**：`editor_project_template apply tiktok-9x16-60fps` →
  `editor_smart_caption topTicker` → `editor_export_video_hq`。
- **把旧工程改成新规格**：对已有 `.comp` 再 `apply`（作品保留、模板栈被替换）→ `editor_reframe_aspect_ratio`。

---

## §43 `editor_color_histogram` — 直方图与曝光判读 / Histogram and exposure

**中文速查.** 量**一帧**的颜色与曝光：256 桶的 R/G/B 与 Rec. 709 亮度直方图、平均亮度、压死黑与爆亮像素占比、
动态范围（档）、平均 HSV 饱和度，以及一个稳定的曝光判词（`empty`/`underexposed`/`overexposed`/`clipped`/
`balanced`）。回执是**紧凑的统计对象**而不是 1024 个原始计数；`includeBins` 打开才附 16 桶概览。建议值给成
**按 1/3 档取整的曝光档位**和有符号的对比度比例。`operation=analyze` 什么都不改；`operation=auto_fix` 把建议
发布成**恰好一次 Undo** 的 Exposure 与 Levels 调整层，**从不改像素**，画面已平衡时拒绝写入。每次调用以
`maxAnalysisWidth` 或更小的尺寸重新合成——4K 工程不会为了量一次而全尺寸合成。

**English.** Measure one frame's color and exposure — four 256-bin histograms plus a stable verdict and
thirds-of-a-stop recommendations — and optionally publish the fix as one undoable adjustment pair.

| 项 | 值 |
| --- | --- |
| 路由 | 内存文档（`CallColorHistogramAsync(EditorDocument, JsonObject)`）——**不读盘不写盘**，宿主 load → 校验 → 原子保存 |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `operation` |
| 类位置 | `EditorTools.ColorHistogram.cs` 的 `public static partial class EditorTools` |

### 43.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 operation | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `operation` | string enum | 是 | — | `analyze` \| `auto_fix` | — | `analyze` 只量；`auto_fix` 量完把建议发布成一次 Undo，无建议时拒绝写入。 |
| `frame` | integer | 否 | `0` | ≥ 0 | both | 要渲染并分析的零基帧；没有时间线的文档是静帧，只有 `0` 有意义。 |
| `maxAnalysisWidth` | integer | 否 | **320** | **16 – 2048** | both | 分析用的最大宽度；合成器**直接按缩小后的尺寸**渲染。 |
| `includeBins` | boolean | 否 | `false` | — | `analyze` | 是否附上每行直方图的折叠概览（默认关，回执更紧凑）。 |
| `binGroups` | integer | 否 | **16** | **1 – 256** | `analyze`（需 `includeBins`） | 把 256 桶折成几桶。 |
| `targetLayerId` | string | 否 | — | 现有图层 UUID | `auto_fix` | 把修正锚到某个图层上（新调整层落在它上面、在其文件夹内）；目标本身是 Exposure/Levels 时**就地更新**而不新建。 |

### 43.2 只量不改 / Analyze

```json
{
  "tool": "editor_color_histogram",
  "arguments": {
    "operation": "analyze",
    "frame": 120,
    "includeBins": true,
    "binGroups": 16
  }
}
```

### 43.3 一键修正 / Auto fix

```json
{
  "tool": "editor_color_histogram",
  "arguments": {
    "operation": "auto_fix",
    "frame": 120,
    "targetLayerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41"
  }
}
```

返回里的 `before` 与（写入成功时的）`after` 都是同一份统计对象，可以直接对比修了多少。

### 43.4 判词与建议 / Verdicts and recommendations

| `exposureVerdict` | 含义 |
| --- | --- |
| `empty` | 没有可见像素，无从判断 |
| `underexposed` | 平均亮度偏低（< 0.33）或暗部压死过多（≥ 20%） |
| `overexposed` | 平均亮度偏高或高光爆掉过多 |
| `clipped` | 两端同时丢细节（各自 ≥ 10%），单靠曝光救不回来 |
| `balanced` | 平均影调与两端裁切都落在健康区间 |

`recommendedExposureDelta` 是**按 1/3 档取整**的档位；`recommendedContrastDelta` 是相对影调跨度的**有符号比例**。
`needsCorrection` 为 `false` 时 `auto_fix` 拒绝写入。

### 43.5 返回字段 / Reply

`analyze`：`tool`、`operation`、`frame`、
`analysis{width,height,pixels,meanLuma,crushedBlackPercent,blownHighlightPercent,dynamicRange,meanSaturation,
exposureVerdict,recommendedExposureDelta,recommendedContrastDelta,blackPoint,whitePoint,needsCorrection}`、
可选 `bins{groups,red[],green[],blue[],luma[]}`、`note`。

`auto_fix`：`tool`、`operation`、`frame`、`changed`、`before{…analysis 同上…}`、`targetLayerId`、
`createdLayers[{layerId,name,kind,exposure|black,white,gamma}]`、`modifiedLayer`（就地更新时给出，否则 `null`）、
`after{…}`（**仅** `changed` 为真时出现）、`note`。

### 43.6 拒绝条件 / Refusals

- `operation` 缺失或既不是 `analyze` 也不是 `auto_fix`。
- **`targetLayerId` 配 `operation=analyze`** 会被直接拒绝（它只对 `auto_fix` 有意义）。
- `maxAnalysisWidth` 越出 16–2048；`binGroups` 越出 1–256；`frame` 为负。
- `auto_fix` 时画面已经落在推荐区间（`needsCorrection=false`）——**不写任何东西**。

### 43.7 典型组合 / Typical combinations

- **审片统一曝光**：`editor_color_histogram analyze` 逐帧读数 → 人工决定 → `editor_color_histogram auto_fix`
  落到 `targetLayerId`。
- **前后对比**：`editor_snapshot_diff capture_baseline` → `editor_color_histogram auto_fix` →
  `editor_snapshot_diff diff_against_baseline` 看这次到底动了什么。
- **配色调和**：`editor_color_histogram analyze` → `editor_extract_palette` 提主色 →
  `editor_apply_style_bundle`。

---

## §44 `editor_snapshot_diff` — 工程状态差分 / Snapshot diff

**中文速查.** 一条命令 diff 一个 `.comp` 的**两个状态**：`compare` 读 `beforePath` 与 `afterPath` 报出全部结构
差异；`capture_baseline` 把某个工程的 manifest 记在本服务进程里，`diff_against_baseline` 拿盘上的包跟它比，
`clear_baseline` 忘掉一条——这就是"我刚才那步到底改了什么"的工作流，**不用在盘上留副本**。比较**按 UUID**
认图层，所以改名不算变、重排栈也不算变；它会报画布尺寸、分辨率、色彩空间、帧率、时长与循环标记，每个新增/
删除/修改的图层，修改图层上**具体动了哪些字段**（名称、显隐、不透明度、混合、父级、分组、图像与蒙版素材名、
蒙版设置、变换、片段窗口、调整、文本、形状、Web 场景、运动特效、图钉绑定），以及每一条新增/删除/修改的
关键帧和特效种类。复杂值**按自身 manifest JSON 比较**，所以回执给的是属性名（`adjustment.brightness`、
`text.fontSize`、`effects.stroke`）而不是两坨不透明数据。

**English.** Diff two states of a saved `.comp` — by path pair or against an in-memory baseline — keying
layers by UUID and naming the exact fields and keyframes that moved.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（类 `EditorTools`；**只读** `manifest.json`，不解码 PNG、不写盘） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | **`readOnlyHint=true`**、`destructiveHint=false`、**`idempotentHint=true`**、`openWorldHint=false` |
| 必填 | `operation` |
| 类位置 | `EditorTools.SnapshotDiff.cs` 的 `public static partial class EditorTools` |

### 44.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 operation | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `operation` | string enum | 是 | — | `compare` \| `capture_baseline` \| `diff_against_baseline` \| `clear_baseline` | — | 比较两个路径、记一条基线、跟基线比、或忘掉一条基线。 |
| `projectPath` | string | 否 | — | 含 `manifest.json` 的目录 | `capture_baseline`、`diff_against_baseline`、`clear_baseline` | 目标包；同时是**默认的基线 id**。 |
| `beforePath` | string | 否 | — | 绝对 `.comp` 目录 | `compare` | 较早的那个状态。 |
| `afterPath` | string | 否 | — | 绝对 `.comp` 目录 | `compare` | 较晚的那个状态。 |
| `baselineId` | string | 否 | 绝对 `projectPath` | — | `capture_baseline`、`diff_against_baseline`、`clear_baseline` | 记住状态的稳定名字，一个服务可存多条基线。 |
| `format` | string enum | 否 | `markdown` | `markdown` \| `text` | `compare`、`diff_against_baseline` | 人类可读摘要的格式；结构化字段两种格式**相同**。 |

### 44.2 比两个路径 / Compare two paths

```json
{
  "tool": "editor_snapshot_diff",
  "arguments": {
    "operation": "compare",
    "beforePath": "C:\\work\\episode01-before.comp",
    "afterPath": "C:\\work\\episode01.comp",
    "format": "markdown"
  }
}
```

### 44.3 记一条基线 / Capture and diff a baseline

```json
{
  "tool": "editor_snapshot_diff",
  "arguments": {
    "operation": "capture_baseline",
    "projectPath": "C:\\work\\episode01.comp",
    "baselineId": "before-grade"
  }
}
```

```json
{
  "tool": "editor_snapshot_diff",
  "arguments": {
    "operation": "diff_against_baseline",
    "projectPath": "C:\\work\\episode01.comp",
    "baselineId": "before-grade",
    "format": "text"
  }
}
```

### 44.4 忘掉一条基线 / Clear a baseline

```json
{
  "tool": "editor_snapshot_diff",
  "arguments": {
    "operation": "clear_baseline",
    "baselineId": "before-grade"
  }
}
```

基线存在**这个服务进程的内存里**，进程退出就没了——它不落盘，也不进工程目录。

### 44.5 返回字段 / Reply

四个 action 回三种形状：

- `compare` / `diff_against_baseline`：`tool`、`operation`、`hasChanges`、`totalChanges`、`keyframeChanges`、
  `effectChanges`、`beforeLayerCount`、`afterLayerCount`、
  `canvas{before{width,height},after{width,height},changed}`、
  `timeline{before,after,frameRateChanged,durationChanged}`、
  `documentChanges[{field,before,after}]`、`addedLayers[]`、`removedLayers[]`、`modifiedLayers[]`（每项
  `{id,name,kind,changeCount,keyframeChanges,effectChanges,changes[{field,before,after}]}`）、
  `summary`（按 `format` 渲染的 Markdown 或纯文本）、`summaryFormat`、`note`；`compare` 另回
  `beforePath`、`afterPath`。
- `capture_baseline`：`tool`、`operation`、`baselineId`、`projectPath`、`captured`、`layerCount`、`width`、
  `height`、`framesPerSecond`、`durationFrames`、`baselineCount`、`note`。
- `clear_baseline`：`tool`、`operation`、`baselineId`、`cleared`、`baselineCount`。

### 44.6 拒绝条件 / Refusals

- `operation` 缺失或不在四个值里。
- `compare` 缺 `beforePath` 或 `afterPath`，或其中任一路径不是工程目录。
- `capture_baseline`/`diff_against_baseline`/`clear_baseline` 缺 `projectPath`（`diff_against_baseline` 还要求
  那条基线**确实存在**）。
- 基线数量超过服务端上限时要求先 `clear_baseline` 释放。**全程不写盘**，所以不存在"被拒后工程被改坏"。

### 44.7 典型组合 / Typical combinations

- **验证一步操作**：`editor_snapshot_diff capture_baseline` → 跑任意 `editor_*` 工具 →
  `editor_snapshot_diff diff_against_baseline`。
- **验收交付**：`editor_export_edl` 前后各 `capture_baseline` 一次，比两次 diff 的 `totalChanges`。
- **审片留证**：把 `compare` 的 `summary` 直接贴进审片文档（`format=markdown` 自带每图层一张表）。

---

## §45 `editor_batch_render` — 批量渲染队列 / Batch render queue

**中文速查.** 在一个**有序批次**里排队并渲染多个导出，不需要运行中的编辑器：`enqueue` 加入 `png_sequence`、
`contact_sheet` 或 `mp4` 任务（各自带工程、帧范围与 `resolutionScale`）；`list` 报队列与每个任务的状态；
`validate` 是整队预检，按输出路径、帧范围与工程可读性列出每个任务的问题；`clear` 清空队列；`run_dry` 只规划
不出帧，点名每个任务会写什么；`run` 按入队顺序逐个渲染。**失败的任务记为 `failed`、队列继续跑下一个**，
所以一次坏渲染不会毁掉整批。PNG 序列与接触表是**内建**的，不需要 ffmpeg、不需要字体、不需要网络；`mp4`
会被内建执行器**拒绝**并让你改用 `editor_export_video_hq`。队列属于**这个服务会话**而不是工程：所有包只读，
唯一的写入是任务点名的输出路径（同名文件会被替换）。

**English.** Queue several exports of saved `.comp` packages and render them in order, one job at a time,
where one failed job never costs the batch.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（类 `EditorTools`；读包 + 文档自身渲染器出帧 + 平台图像栈编码，只写输出路径） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `action`（`enqueue` 时另有 `jobs` 或 `job`） |
| 类位置 | `EditorTools.BatchRender.cs` 的 `public static partial class EditorTools` |

### 45.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `action` | string enum | 是 | — | `enqueue` \| `list` \| `validate` \| `clear` \| `run_dry` \| `run` | 六个动作，严格区分大小写。 |
| `projectPath` | string | 否 | — | 绝对 `.comp` 目录 | 每个任务的默认工程；任务自己的 `projectPath` 覆盖它。 |
| `jobs` | array\<object\> | 否 | — | **1 – 64** | `enqueue`：要追加的任务，按渲染顺序给。 |
| `job` | object | 否 | — | 同 `jobs[]` 的一项 | 单个任务的便捷写法（与 `jobs` 同构，二者选一）。 |

### 45.2 单个任务对象 / The job object

| 字段 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `name` | string | 否 | 输出路径最后一段 | ≤ **200** 字符 | 显示名。 |
| `projectPath` | string | 否 | 本调用的 `projectPath` | 绝对 `.comp` 目录 | 要渲染的包，**只读**。 |
| `outputPath` | string | **是** | — | 绝对路径 | `png_sequence` 写进这个**文件夹**（每帧一张 PNG）；`contact_sheet` 与 `mp4` 写这个**文件**。缺的目录会被创建。 |
| `format` | string enum | 否 | `png_sequence` | `png_sequence` \| `contact_sheet` \| `mp4` | 写什么。`mp4` 需要自定义执行器（内建队列只出 PNG 帧与接触表）。 |
| `startFrame` | integer | 否 | `0` | ≥ 0 | 首个渲染帧（含）。 |
| `endFrame` | integer | 否 | `0` | ≥ 0 | 首个**不渲染**的帧；**`0` 表示整条时间线**。 |
| `resolutionScale` | number | 否 | `1` | **> 0 且 ≤ 1** | 相对文档自身像素的倍率；`0.5` 出半尺寸审片代理。 |
| `columns` | integer | 否 | `4` | **1 – 32** | `contact_sheet`：横向格数。 |
| `rows` | integer | 否 | `3` | **1 – 32** | `contact_sheet`：纵向格数。 |
| `cellWidth` | integer | 否 | `320` | **8 – 8192**，并乘 `resolutionScale` | `contact_sheet`：格宽（像素）。 |
| `cellHeight` | integer | 否 | `180` | **8 – 8192**，并乘 `resolutionScale` | `contact_sheet`：格高（像素）。 |
| `sampleCount` | integer | 否 | 全部格 | **1 – 1024**（= `columns × rows`） | `contact_sheet`：取样帧数，最多一格一帧。 |
| `stampFrameBadge` | boolean | 否 | `true` | — | `contact_sheet`：用内建像素字体给每格盖帧号与时码。 |
| `sampleMode` | string enum | 否 | `even` | `even` \| `cuts` | `contact_sheet`：`even` 在时间线上均匀取样；`cuts` 取每个镜头的首帧。 |

### 45.3 入队与渲染 / Enqueue, validate, run

```json
{
  "tool": "editor_batch_render",
  "arguments": {
    "action": "enqueue",
    "projectPath": "C:\\work\\episode01.comp",
    "jobs": [
      {
        "outputPath": "C:\\out\\ep01_frames",
        "format": "png_sequence",
        "startFrame": 0,
        "endFrame": 300,
        "resolutionScale": 0.5
      },
      {
        "outputPath": "C:\\out\\ep01_sheet.png",
        "format": "contact_sheet",
        "startFrame": 0,
        "endFrame": 900,
        "columns": 4,
        "rows": 4,
        "sampleMode": "cuts"
      }
    ]
  }
}
```

```json
{ "tool": "editor_batch_render", "arguments": { "action": "validate" } }
```

```json
{ "tool": "editor_batch_render", "arguments": { "action": "run_dry" } }
```

```json
{ "tool": "editor_batch_render", "arguments": { "action": "run" } }
```

### 45.4 返回字段 / Reply

所有动作都带 `tool` 与 `action`（包裹在 `content[].text` 的 JSON 里）。

- `enqueue`：`enqueued`、`jobs[{jobId,name,format,projectPath,outputPath,startFrame,endFrame,wholeTimeline,
  resolutionScale,status}]`、`queue`、`note`。
- `list`：`queue`、`jobs[{…同上，已跑完的另带 `frames`、`fileSizeBytes`、`dryRun`、可选 `error`…}]`、`note`。
- `validate`：`valid`、`jobCount`、`invalidJobs`、`issueCount`、
  `jobs[{jobId,name,format,outputPath,startFrame,endFrame,valid,issues[]}]`、`note`。
- `clear`：`removed`、`queue`、`note`。
- `run_dry` / `run`：`succeeded`、`dryRun`、`canceled`、`jobCount`、`completed`、`failed`、`canceledJobs`、
  `frames`、`fileSizeBytes`、`elapsedSeconds`、
  `results[{jobId,name,format,status,outputPath,frames,fileSizeBytes,dryRun,elapsedSeconds,error?}]`、
  `queue`、`note`。

`queue` 固定是 `{total,queued,running,completed,failed,canceled}`；`status` 只会是
`queued`/`running`/`completed`/`failed`/`canceled` 之一。

### 45.5 拒绝条件 / Refusals

- `action` 缺失或不在六个值里；`enqueue` 既没给 `jobs` 也没给 `job`，或 `jobs` 超过 **64** 项。
- 任务缺 `outputPath`；`format` 不在三个值里。
- `resolutionScale` 不在 (0, 1]；`columns`/`rows` 不在 1–32；`cellWidth`/`cellHeight` 不在 8–8192；
  `sampleCount` 不在 1–`columns × rows`。
- `run` 时 `format=mp4` 的任务会被内建执行器判为失败并在 `error` 里点名改用 `editor_export_video_hq`
  ——**整批仍继续**，前面的任务照常出片。
- `name` 超过 200 字符。入队/预检被拒时**队列不变**。

### 45.6 典型组合 / Typical combinations

- **批量审片**：`editor_batch_render enqueue` 一串 `contact_sheet` 任务 → `validate` → `run`。
- **粗剪交付**：`editor_reframe_aspect_ratio` 统一画幅 → `editor_batch_render` 出半尺寸 `png_sequence` 代理 →
  `editor_export_video_hq` 出成片。
- **多语言版本**：同一 `projectPath` 入队多次、各自 `outputPath` 与 `startFrame`/`endFrame` →
  `editor_snapshot_diff` 记一次基线前后对比。

---

---

## §46 `editor_audio_ducking` — 音频闪避与收尾 / Audio ducking and finishing

**中文速查.** 一件配乐在成片前必须做的四个收尾动作，全部只处理 **WAV 文件**、不碰工程、不需要编辑器：
`duck` 让音乐床（`bgmPath`）在人声（`voicePath`）出现时**按阈值自动下沉**、人声一停再按 release 回弹
（所以"沉下去"总是和台词同生共死）；`fade` 给 `inputPath` 的头尾加升余弦斜坡；`crossfade` 把 `firstPath`
与 `secondPath` 在 `crossfadeSec` 内交叉淡化拼起来；`normalize` 把 `inputPath` 整体缩放到
`targetPeakDbfs`。输出是 **16-bit PCM RIFF/WAVE**、采样率与声道数跟着输入走，并且**一次原子移动**写盘——
播放器永远看不到写了一半的音频。

**English.** The four audio finishing moves an edit needs before a cue ships — duck a music bed under
voice, fade the head and tail, crossfade two cues, or normalize a peak — writing one 16-bit WAV atomically.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（类 `EditorTools`；纯文件处理，**不读工程、不写工程**，只写 `outputPath`） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、**`idempotentHint=true`**、`openWorldHint=false` |
| 必填 | `outputPath`（`operation` 缺省为 `duck`） |
| 类位置 | `EditorTools.AudioDucking.cs` 的 `public static partial class EditorTools` |

### 46.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 operation | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `operation` | string enum | 否 | **`duck`** | `duck` \| `fade` \| `crossfade` \| `normalize` | — | 四个收尾动作；**大小写不敏感**（实现先 `Trim()` 再转小写，`Duck`、`DUCK` 都认）。 |
| `outputPath` | string | **是** | — | 绝对或工作区 `.wav` 路径 | all | 写盘目标；缺的目录会被创建，同名文件**一次移动**替换。 |
| `bgmPath` | string | 否 | — | `.wav` 文件 | `duck` | 要下沉的音乐床；单声道或立体声，8–192 kHz。 |
| `voicePath` | string | 否 | — | `.wav` 文件 | `duck` | 驱动闪避的人声；任意支持的采样率，会重采样到床的采样率。 |
| `inputPath` | string | 否 | — | `.wav` 文件 | `fade`、`normalize` | 要处理的文件。 |
| `firstPath` | string | 否 | — | `.wav` 文件 | `crossfade` | 先播的那条；它的采样率与位宽决定结果。 |
| `secondPath` | string | 否 | — | `.wav` 文件 | `crossfade` | 后播的那条。 |
| `duckThresholdDb` | number | 否 | **−26.02**（= 线性 0.05） | **−80 – 0** | `duck` | 人声多响才算"在场"（dBFS）；默认忽略房间底噪、抓得住说话。 |
| `duckGainDb` | number | 否 | **−12.04**（= 线性 0.25） | **−60 – 0** | `duck` | 人声在场时床下沉多少 dB；`0` 等于关掉闪避。 |
| `duckAttackSec` | number | 否 | **0.04** | **0 – 5** | `duck` | 下沉的时间常数（63% 距离）；0.04 s 读作"瞬间让位"且不咔哒。 |
| `duckReleaseSec` | number | 否 | **0.25** | **0 – 5** | `duck` | 回弹的时间常数；太短会在句间抽气，太长会糊住下一句。 |
| `voiceOffsetSec` | number | 否 | `0` | **0 – 600** | `duck` | 人声在床上的起始秒数；默认从第一帧开始。 |
| `fadeInSec` | number | 否 | schema 写 `0`，`fade` 实际用 **0.5** | **0 – 60** | `fade`、`duck` | 头部升余弦斜坡，夹到片段长度；第一帧完全静音。`duck` 只有显式给值才淡化。 |
| `fadeOutSec` | number | 否 | schema 写 `0`，`fade` 实际用 **1.0** | **0 – 60** | `fade`、`duck` | 尾部升余弦斜坡；最后一帧完全静音。 |
| `crossfadeSec` | number | 否 | **0.25** | **0 – 600** | `crossfade` | 重叠长度；`0` 表示直接拼接。 |
| `normalizePeak` | boolean | 否 | `true` | — | `duck` | 闪避与淡化之后是否再归一到 `targetPeakDbfs`；`false` 保留床原来的电平。 |
| `targetPeakDbfs` | number | 否 | **−1** | **−60 – 0** | `normalize`、`duck` | 要落到的峰值（dBFS）；`−1` 留十分之一 dB 余量。 |

### 46.2 配乐让人声 / Duck the bed under voice

```json
{
  "tool": "editor_audio_ducking",
  "arguments": {
    "operation": "duck",
    "outputPath": "C:\\out\\ep01_mix.wav",
    "bgmPath": "C:\\audio\\bed.wav",
    "voicePath": "C:\\audio\\vo.wav",
    "duckGainDb": -14,
    "duckReleaseSec": 0.35,
    "normalizePeak": true
  }
}
```

### 46.3 头尾淡化 / Fade the head and tail

```json
{
  "tool": "editor_audio_ducking",
  "arguments": {
    "operation": "fade",
    "outputPath": "C:\\out\\cue.wav",
    "inputPath": "C:\\audio\\cue_raw.wav",
    "fadeInSec": 0.5,
    "fadeOutSec": 1.0
  }
}
```

### 46.4 交叉淡化拼接 / Crossfade two cues

```json
{
  "tool": "editor_audio_ducking",
  "arguments": {
    "operation": "crossfade",
    "outputPath": "C:\\out\\joined.wav",
    "firstPath": "C:\\audio\\a.wav",
    "secondPath": "C:\\audio\\b.wav",
    "crossfadeSec": 0.6
  }
}
```

### 46.5 峰值归一 / Normalize peak

```json
{
  "tool": "editor_audio_ducking",
  "arguments": {
    "operation": "normalize",
    "outputPath": "C:\\out\\cue_norm.wav",
    "inputPath": "C:\\audio\\cue_raw.wav",
    "targetPeakDbfs": -1.5
  }
}
```

### 46.6 返回字段 / Reply

所有 operation 共有：`tool`、`operation`、`outputPath`、`sampleRate`、`channels`、`bitsPerSample`（固定 `16`）、
`frames`、`durationSeconds`、`peak`、`peakDbfs`、`gainApplied`、`gainAppliedDb`、`fileSizeBytes`、`note`。

按 operation 追加：

- `duck`：`bgmPath`、`voicePath`、`fadeInSeconds`、`fadeOutSeconds`、`normalized`、
  `ducking{thresholdDbfs,gainDb,attackSeconds,releaseSeconds,voiceOffsetSeconds,activeSeconds,active}`。
- `fade`：`inputPath`、`fadeInSeconds`、`fadeOutSeconds`。
- `crossfade`：`firstPath`、`secondPath`、`crossfadeSeconds`（结果长度 = 第一条 + 第二条 − 重叠）。
- `normalize`：`inputPath`、`targetPeakDbfs`。

### 46.7 拒绝条件 / Refusals

- 缺 `outputPath`；`operation` 不在四个值里。
- 该 operation 缺它必需的路径：`duck` 缺 `bgmPath` 或 `voicePath`；`fade`/`normalize` 缺 `inputPath`；
  `crossfade` 缺 `firstPath` 或 `secondPath`。
- 输入不是可读的 RIFF/WAVE、采样率或声道布局超出支持范围（库层抛 `InvalidDataException`，
  工具层转成**参数错误** `-32602`，因为这是调用方选错了文件）。
- `targetPeakDbfs` 越出 −60–0；`duckAttackSec`/`duckReleaseSec` 越出 0–5；`fadeInSec`/`fadeOutSec` 越出
  0–60；`crossfadeSec`/`voiceOffsetSec` 越出 0–600（库层按秒校验，负值同样被拒）。
- `duckThresholdDb`/`duckGainDb` 的真实边界是 **≤ 0 dB**：它们先被换算成线性增益再校验 0–1，所以 **大于 0 的
  dB 值会被拒**，而低于 schema 下限（−80 / −60）的值**不会**被拒——只是阈值低到几乎不触发（这是实现比
  schema 宽的地方，见 §81.3）。
  **注意**：被拒时目标文件不会被创建或改动。

### 46.8 典型组合 / Typical combinations

- **MV 配乐不压唱**：`editor_synth_sfx` 出音效 → `editor_audio_ducking duck` 压到人声下 →
  `editor_mix_audio_tracks` 出总混音。
- **多段串场**：`editor_audio_ducking fade` 各自收尾 → `editor_audio_ducking crossfade` 两两拼接。
- **交付前统一响度**：`editor_audio_ducking normalize` → `editor_export_video_hq` 带上
  `audioPath` 出片。

---

## §47 `editor_watermark_branding` — 水印与品牌标记 / Watermarks and branding

**中文速查.** 四种"平台感"标记，全部由**可编辑文本层/形状层**组成，一次调用一次 Undo：`channel-bug`
角落台标（圆角底板 + 台名，`fadeFrames` 帧淡入、同样帧淡出）、`draft-watermark` 审片水印
（把标记按 `rows × cols` 铺成斜向网格，`angleDeg` 折进 −180–180，**不淡化**、整段保持恒定不透明度）、
`social-bar` 社媒条（账号条 + 可选平台小标签；只接受**底部两个角**）、`review-slate` 审片板
（版本号 + 可选的审阅说明）。每个图层同样严格裁在 `[startFrame, endFrame)` 内。

**English.** The four marks a finished cut needs — a fading corner channel bug, the tiled screener
watermark, the social handle bar and the review slate — built from editable layers in one undoable call.

| 项 | 值 |
| --- | --- |
| 路由 | 内存文档（`CallWatermarkBrandingAsync(EditorDocument, JsonObject)`）——**不读盘不写盘**，宿主 load → 校验 → 原子保存 |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `operation`、`startFrame`、`endFrame` |
| 类位置 | `EditorTools.Watermark.cs` 的 `public static partial class EditorTools` |

### 47.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 operation | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `operation` | string enum | 是 | — | `channel-bug` \| `draft-watermark` \| `social-bar` \| `review-slate` | — | 四种标记，严格区分大小写。 |
| `startFrame` | integer | 是 | — | ≥ 0 | all | 标记首个可见帧（含）。 |
| `endFrame` | integer | 是 | — | ≥ `startFrame + 2` | all | 首个**不可见**帧（**不含**）。 |
| `labelText` | string | 否 | — | 1 – **200** 字符 | `channel-bug` | 台标上的文字（台名/呼号）。 |
| `watermarkText` | string | 否 | — | 1 – **200** 字符 | `draft-watermark` | 水印本身（`DRAFT`、人名、账号）。 |
| `handleText` | string | 否 | — | 1 – **200** 字符 | `social-bar` | 账号，例如 `@avalin`。 |
| `platformTag` | string | 否 | — | 0 – **200** 字符 | `social-bar` | 账号旁的小标签，例如 `@youtube`；省略或留空则只有账号。 |
| `projectVersion` | string | 否 | — | 1 – **200** 字符 | `review-slate` | 版本戳，例如 `v2.1`、`Cut 4`。 |
| `reviewerNote` | string | 否 | — | 0 – **200** 字符 | `review-slate` | 读数下方的一行审阅说明；省略或留空则没有。 |
| `corner` | string enum | 否 | schema `top-right`；`social-bar` 实际默认 `bottom-left` | `top-left` \| `top-right` \| `bottom-left` \| `bottom-right` | `channel-bug`、`social-bar` | 钉在哪个角；分隔符无关（`topRight`、`top_right`、`top-right` 等价）。`social-bar` 只接受**底部两个角**。 |
| `opacity` | number | 否 | **0.72**（bug）/ **0.22**（screener 瓦片） | **0.02 – 1**（`MinOpacity`；越界**夹取**，不拒绝） | `channel-bug`、`draft-watermark` | 标记不透明度；台标的底板本身还要更淡一档。 |
| `fadeFrames` | integer | 否 | **12** | **1 – 60**（`MaxFadeFrames`；越界夹到 1–60，再夹到窗口的一半以内） | `channel-bug` | 淡入与淡出各用多少帧，短片段自动淡得更快。审片水印**不淡化**。 |
| `angleDeg` | number | 否 | **−30** | **−180 – 180** | `draft-watermark` | 每个瓦片的旋转角度（顺时针）；折进 −180–180，所以 `330` 与 `−30` 等价。 |
| `rows` | integer | 否 | **3** | **1 – 8** | `draft-watermark` | 瓦片行数；与 `cols` 相乘就是这次写入的图层数。 |
| `cols` | integer | 否 | **3** | **1 – 8** | `draft-watermark` | 瓦片列数。 |

### 47.2 角落台标 / Channel bug

```json
{
  "tool": "editor_watermark_branding",
  "arguments": {
    "operation": "channel-bug",
    "startFrame": 0,
    "endFrame": 900,
    "labelText": "AVALIN TV",
    "corner": "top-right",
    "opacity": 0.7,
    "fadeFrames": 8
  }
}
```

### 47.3 审片水印 / Screener watermark

```json
{
  "tool": "editor_watermark_branding",
  "arguments": {
    "operation": "draft-watermark",
    "startFrame": 0,
    "endFrame": 1200,
    "watermarkText": "DRAFT — NOT FOR DISTRIBUTION",
    "opacity": 0.2,
    "angleDeg": -28,
    "rows": 3,
    "cols": 3
  }
}
```

### 47.4 社媒条 / Social bar

```json
{
  "tool": "editor_watermark_branding",
  "arguments": {
    "operation": "social-bar",
    "startFrame": 0,
    "endFrame": 500,
    "handleText": "@avalin",
    "platformTag": "@youtube",
    "corner": "bottom-right"
  }
}
```

### 47.5 审片板 / Review slate

```json
{
  "tool": "editor_watermark_branding",
  "arguments": {
    "operation": "review-slate",
    "startFrame": 0,
    "endFrame": 240,
    "projectVersion": "v2.1",
    "reviewerNote": "Color pass 3 — check the last 20 seconds"
  }
}
```

### 47.6 返回字段 / Reply

`tool`、`operation`、`layerCount`、`keyframeCount`、`firstFrame`、`lastFrame`（= `endFrame − 1`）、
`window{startFrame,endFrame,frames}`、`tileGrid{rows,columns,tiles}`（`tileGrid` 对四种 operation 都回，
非平铺 operation 回 `1 x 1`）、`timeline{durationFrames,framesPerSecond,loop}`、`layerIds[]`、`note`。
**没有** `saved`/`projectPath`。

### 47.7 拒绝条件 / Refusals

- `operation` 缺失或不在四个值里；缺 `startFrame`/`endFrame`；窗口起点为负、不足 **2** 帧或越过 216000。
- 该 operation 缺它的文字：`channel-bug` 缺 `labelText`；`draft-watermark` 缺 `watermarkText`；
  `social-bar` 缺 `handleText`；`review-slate` 缺 `projectVersion`（可选字段填了就同样校验 1–200）。
- `corner` 不是四个角之一，或 `social-bar` 给了**顶部**的角。
- `rows`/`cols` 越出 1–8（平铺网格只在 `draft-watermark` 上校验）。
- `opacity`、`fadeFrames`、`angleDeg` 越界**不会**被拒：不透明度夹到 0.02–1，`fadeFrames` 夹到 1–60 再夹到
  窗口的一半以内，`angleDeg` 折进 −180–180（非有限值回落到 −30）。
- 画布放不下这些图层（文档像素预算或图层预算超限）。被拒时**什么都没写**。

### 47.8 典型组合 / Typical combinations

- **交付版加台标**：`editor_apply_style_bundle` → `editor_watermark_branding channel-bug` →
  `editor_export_video_hq`。
- **审片包**：`editor_watermark_branding draft-watermark` + `review-slate` 同一窗口 →
  `editor_color_histogram analyze` 记基线。
- **社媒分发**：`editor_project_template square-promo-30fps` → `editor_watermark_branding social-bar` →
  `editor_reframe_aspect_ratio 1:1`。

---

---

## §48 `editor_asset_cleanup` — 素材表清理 / Asset cleanup

**中文速查.** 量一下工程里的**素材表**，按需回收没人用的和内容重复的那部分：`audit` 只测量、什么都不改；
`prune_orphans` 删掉**没有任何图层引用**的素材条目；`deduplicate` 把**内容完全相同**的普通副本折进它的规范
图层（其余引用改指向规范图层）。三个动作都**只改内存文档**，一次调用一次 Undo，从不碰盘上的 PNG 文件本身。
`audit` 的回执给出素材总数、估算占用、缺失素材数、孤儿数与孤儿字节、重复组数与重复字节、**可折**与**不可折**
的字节拆分，以及"潜在可回收"总量；两个清理动作的回执给出**实际**删掉多少素材/图层、改写了多少引用、
释放多少字节，并附一份清理**之后**的同一套测量。

**English.** Audit the document's asset table, then reclaim what nothing references or what exists twice,
as one undoable in-memory step that reports what was actually freed.

| 项 | 值 |
| --- | --- |
| 路由 | 内存文档（`CallAssetCleanupAsync(EditorDocument, JsonObject)`）——**不读盘不写盘**，宿主 load → 校验 → 原子保存 |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、**`destructiveHint=true`**、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `operation` |
| 类位置 | `EditorTools.AssetCleanup.cs` 的 `public static partial class EditorTools` |

> **唯一标了 `destructiveHint=true` 的工具.** 这是全表唯一一个把 `destructiveHint` 置真的工具：`prune_orphans`
> 与 `deduplicate` 会**删除图层**。但 `operation=audit` 本身是只读的，回执也明写"没有动过任何图层、素材或
> 历史步骤"——客户端不该因为注解就把 `audit` 当成危险操作（见 §81.3 第 30 条）。

### 48.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `operation` | string enum | 是 | — | `audit` \| `prune_orphans` \| `deduplicate` | `audit` 只测量；`prune_orphans` 删掉无人引用的素材条目；`deduplicate` 把内容相同、可折的副本折进规范图层。严格区分大小写。 |

这个工具**只有这一个参数**：没有任何路径参数，也没有 `save`——它作用于已加载的文档。

### 48.2 只测量 / Audit

```json
{ "tool": "editor_asset_cleanup", "arguments": { "operation": "audit" } }
```

### 48.3 回收孤儿与重复 / Prune and deduplicate

```json
{ "tool": "editor_asset_cleanup", "arguments": { "operation": "prune_orphans" } }
```

```json
{ "tool": "editor_asset_cleanup", "arguments": { "operation": "deduplicate" } }
```

两个清理动作都是"先测量、再决定写不写"：`applied=false` 时文档**一字节未动**，`note` 说明为什么没动
（比如没有孤儿、或所有重复都不满足折叠条件）。

### 48.4 返回字段 / Reply

`operation=audit`：`assetCount`、`estimatedMemoryBytes`、`missingAssetCount`、`orphanAssetCount`、`orphanBytes`、
`duplicateGroupCount`、`duplicateAssetCount`、`foldableGroupCount`、`redundantDuplicateBytes`、
`foldableDuplicateBytes`、`potentialSavingsBytes`、`clean`、
`orphans[{layerId,kind,fileName,width,height,bytes,contentHash,opaque}]`、
`duplicateGroups[{kind,contentHash,canonicalLayerId,canonicalFileName,assetCount,canFold,status,reason,
redundantBytes,foldableBytes,foldableLayerIds[],copies[{…同 orphans 的条目…}]}]`、
`tool`、`operation`、`summary`、`note`。

`operation=prune_orphans` 或 `deduplicate`：`tool`、`operation`、`applied`、`removedAssetCount`、
`removedLayerCount`、`redirectedReferenceCount`、`freedBytes`、`removedLayerIds[]`、`note`（`result.Note` 原文）、
`summary`（成功时是"回收了 N 字节、一步 Undo，还剩 X 个素材 Y 字节"；未应用时是"文档未动，原因…"）、
`after{…与 audit 同一套测量字段…}`。**没有** `saved`/`projectPath`。

### 48.5 拒绝条件 / Refusals

- `operation` 缺失，或不在 `audit`/`prune_orphans`/`deduplicate` 三个值里——这是它**唯一**的参数错误来源。
- 工程 **缺失的素材文件**（`missingAssetCount > 0`）只会被**报出来**，不会因为缺失而拒绝调用。

### 48.6 典型组合 / Typical combinations

- **交付前瘦身**：`editor_asset_cleanup audit` 看 `potentialSavingsBytes` → `prune_orphans` →
  `deduplicate` → 再 `audit` 确认 `clean: true`。
- **查丢失素材**：`editor_asset_cleanup audit` 看 `missingAssetCount` 与 `orphans` →
  `editor_audit_project_health` 交叉核对健康分。
- **改前留证**：`editor_snapshot_diff capture_baseline` → `editor_asset_cleanup deduplicate` →
  `editor_snapshot_diff diff_against_baseline` 确认只删了该删的图层。

---

---

## §49 `editor_thumbnail_poster` — 封面与缩略图 / Thumbnail and poster covers

**中文速查.** 一次调用把一张"点得动"的封面排出来，全部由**普通可编辑**的文本层、形状层和调整层组成，
一次 Undo：`impactBoldCover` 巨大 Impact 标题压在强调色条上（上面可加一行更小的 kicker，字还有一圈墨色描边，
压在任何画面上都读得清）；`showdownVsCover` 左红右蓝两块色调中间夹一枚 `VS` 徽章、两侧各排一个名字，
做反应/对比类视频；`magazineEditorialCover` 纸带上一横排宽字距的衬线刊头 + 发丝细线 + 期号标签，
封面标题落在画面底部的纸面板上；`neonShockFrameCover` 用四根霓虹条把画框围起来，顶条下挂一枚徽章胶囊，
标题用同一个霓虹色描边。**每个**边距、字号、细线和条宽都是**较短画布边**的比例，每行文案都会先量宽再
换行或缩号直到放得下——所以同一次调用在 320×180 的缩略图、1280×720 的正片和 1080×1920 的 Story 上
读数一致。

**English.** Typeset one click-bait thumbnail or poster cover — four templates of ordinary editable text,
shape and adjustment layers, every measurement a fraction of the shorter canvas side.

| 项 | 值 |
| --- | --- |
| 路由 | 内存文档（`CallThumbnailPosterAsync(EditorDocument, JsonObject)`）——**不读盘不写盘**，宿主 load → 校验 → 原子保存 |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `template`（各模板另有自己的文案字段，见 §49.1） |
| 类位置 | `EditorTools.ThumbnailPoster.cs` 的 `public static partial class EditorTools` |

### 49.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于模板 | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `template` | string enum | 是 | — | `impactBoldCover` \| `showdownVsCover` \| `magazineEditorialCover` \| `neonShockFrameCover` | — | 四套版式；每套只读自己的文案字段，其余忽略。严格区分大小写。 |
| `headline` | string | 否（该模板必需） | — | ≤ **200** 字符 | `impactBoldCover` | 压在强调条上的大标题；最多换三行（竖屏四行），放不下就缩号。 |
| `subHeadline` | string | 否 | — | ≤ **200** 字符 | `impactBoldCover` | 标题上方的 kicker；省略或留空则不排。 |
| `leftLabel` | string | 否（该模板必需） | — | ≤ **200** 字符 | `showdownVsCover` | 接缝左侧的选手名。 |
| `rightLabel` | string | 否（该模板必需） | — | ≤ **200** 字符 | `showdownVsCover` | 接缝右侧的选手名。 |
| `masthead` | string | 否（该模板必需） | — | ≤ **200** 字符 | `magazineEditorialCover` | 横跨顶部的刊名。 |
| `issueTag` | string | 否（该模板必需） | — | ≤ **200** 字符 | `magazineEditorialCover` | 细线下方的日期/期号/价格行。 |
| `featureTitle` | string | 否（该模板必需） | — | ≤ **200** 字符 | `magazineEditorialCover` | 画面底部纸面板上的封面标题。 |
| `badgeText` | string | 否（该模板必需） | — | ≤ **200** 字符 | `neonShockFrameCover` | 顶条下徽章胶囊里的字，用框色排。 |
| `titleText` | string | 否（该模板必需） | — | ≤ **200** 字符 | `neonShockFrameCover` | 下半部的标题，用框色描边。 |
| `startFrame` | integer | 否 | `0` | ≥ 0 | all | 首个可见帧（含）。 |
| `endFrame` | integer | 否 | `startFrame + durationFrames` | **2 – 216000**，且 ≥ `startFrame + 2` | all | 首个**不可见**帧（**不含**）。 |
| `durationFrames` | integer | 否 | **72** | **2 – 216000** | all | 省略 `endFrame` 时用的片段长度。 |
| `accentColor` | array\<number\> | 否 | 缩略图黄 | **3 或 4 个**通道，每个 0–1 | `impactBoldCover` | 强调条的颜色。形状层的透明来自图层不透明度，所以通常只给 3 个通道（第 4 个会被读取成 alpha，不拒绝）。 |
| `leftColor` | array\<number\> | 否 | 正红 | **3 或 4 个**通道，每个 0–1 | `showdownVsCover` | 左侧色调；以 **58%** 不透明度绘制，所以镜头还能透出来。 |
| `rightColor` | array\<number\> | 否 | 钴蓝 | **3 或 4 个**通道，每个 0–1 | `showdownVsCover` | 右侧色调。 |
| `frameColor` | array\<number\> | 否 | 电光青 | **3 或 4 个**通道，每个 0–1 | `neonShockFrameCover` | 四根条、徽章字与标题描边共用的框色。 |

### 49.2 冲击式封面 / Impact cover

```json
{
  "tool": "editor_thumbnail_poster",
  "arguments": {
    "template": "impactBoldCover",
    "headline": "THIS CHANGED EVERYTHING",
    "subHeadline": "episode 12",
    "startFrame": 0,
    "durationFrames": 72,
    "accentColor": [1.0, 0.84, 0.12]
  }
}
```

### 49.3 对决封面 / Showdown cover

```json
{
  "tool": "editor_thumbnail_poster",
  "arguments": {
    "template": "showdownVsCover",
    "leftLabel": "TEAM COBALT",
    "rightLabel": "TEAM CRIMSON",
    "startFrame": 0,
    "durationFrames": 48,
    "leftColor": [0.12, 0.34, 0.95],
    "rightColor": [0.95, 0.12, 0.22]
  }
}
```

### 49.4 杂志封面 / Magazine cover

```json
{
  "tool": "editor_thumbnail_poster",
  "arguments": {
    "template": "magazineEditorialCover",
    "masthead": "AVALIN",
    "issueTag": "No. 07 — December",
    "featureTitle": "The quiet revolution in color grading",
    "durationFrames": 72
  }
}
```

### 49.5 霓虹画框封面 / Neon frame cover

```json
{
  "tool": "editor_thumbnail_poster",
  "arguments": {
    "template": "neonShockFrameCover",
    "badgeText": "PREMIERE",
    "titleText": "AFTER HOURS",
    "durationFrames": 72,
    "frameColor": [0.2, 0.95, 1.0]
  }
}
```

### 49.6 返回字段 / Reply

`tool`、`template`、`window{startFrame,endFrame,frames}`、`canvas{width,height,aspect}`（保留 2 位小数）、
`layerCount`、`keyframeCount`、`layers[{role,id,name,box{x,y,width,height}}]`（`role` 标明每层在版式里的作用，
`box` 是它在文档像素里的位置与尺寸，保留 2 位小数）、`activeLayerId`（没有活动图层时为 `null`）、`note`。
**没有** `saved`/`projectPath`。

### 49.7 拒绝条件 / Refusals

- `template` 缺失或不在四套里。
- 该模板必需的文案缺失、全是空白，或超过 200 字符——`impactBoldCover` 要 `headline`；
  `showdownVsCover` 要 `leftLabel` 与 `rightLabel`；`magazineEditorialCover` 要 `masthead`、`issueTag`、
  `featureTitle`；`neonShockFrameCover` 要 `badgeText` 与 `titleText`。
- `startFrame` 为负；片段短于 **2** 帧；`endFrame`/`durationFrames` 超过 216000。
- 颜色不是 **3 或 4** 个 0–1 的通道（4 个时第 4 个是 alpha）。
- 画布放不下这些图层（文档像素预算或图层预算超限）。被拒时**什么都没写**。

### 49.8 典型组合 / Typical combinations

- **YouTube 封面**：`editor_split_screen twoWay` 摆好双人镜头 → `editor_thumbnail_poster impactBoldCover`
  压标题 → `editor_export_image` 出 PNG。
- **对比视频**：`editor_thumbnail_poster showdownVsCover` → `editor_kinetic_title_v2 wordPop` 让 VS 弹一下 →
  `editor_camera_shake` 补冲击。
- **竖屏 Story**：`editor_project_template tiktok-9x16-60fps` → `editor_thumbnail_poster neonShockFrameCover` →
  `editor_watermark_branding social-bar`。

---

## §50 `editor_srt_subtitle` — SRT / WebVTT 字幕进出 / SRT and WebVTT subtitles

**中文速查.** 在**字幕文件**和**时间线文本层**之间双向搬运：`import_srt` / `import_vtt` 把订阅稿（从盘上
`path` 读，或直接给 `content`）**每条 cue 排成一个普通可编辑文本层**——在画布上居中、底边吊在
`bottomMarginFrac` 高度处、按 `fontSizePx` 排版，宽度超过画布 92% 时**缩号**（但不低于 6 px），并按工程
**自己的帧率**把每条 cue 裁成恰好它的 `[startFrame, endFrame)`（1.000 s 在 30 fps 是第 30 帧、在 24 fps 是
第 24 帧）。整个文件是**一次 Undo**，存盘后的 manifest 仍然校验通过。解析器容忍 BOM、CRLF/LF、缺 cue 号、
空分隔、逗号或点毫秒、多行字幕、行内标签以及 WebVTT 的注释/标识/设置与 STYLE/REGION 块；**读不出时钟的块
会被跳过**而不是整份文件报错。`export_srt` / `export_vtt` 反过来把工程里**可见的**文本层导出一份字幕稿，
可以同时写盘（`outputPath`）或只把文档放在回执里。

**English.** Move between subtitle files and timeline text: author one editable layer per cue at the
project's own frame rate, or format the visible text layers back out as SubRip or WebVTT.

| 项 | 值 |
| --- | --- |
| 路由 | 内存文档（`CallSrtSubtitleAsync(EditorDocument, JsonObject)`）——**导入只改内存文档**；导出仅当给了 `outputPath` 时写那一个文件 |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `operation` |
| 类位置 | `EditorTools.SrtSubtitle.cs` 的 `public static partial class EditorTools` |

### 50.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 operation | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `operation` | string enum | 是 | — | `import_srt` \| `import_vtt` \| `export_srt` \| `export_vtt` | — | 导入两种格式、导出两种格式，严格区分大小写。 |
| `content` | string | 否 | — | 字幕文本文档 | `import_*` | 直接给文档内容。与 `path` 二选一；**两者都给时 `content` 胜出**。 |
| `path` | string | 否 | — | 绝对路径，`.srt`/`.vtt` | `import_*` | 省略 `content` 时读这个文件；**只读**。相对路径、缺失文件、超大文件会被拒绝。 |
| `bottomMarginFrac` | number | 否 | **0.09** | **0 – 0.4**（越界**夹取**，不拒绝） | `import_*` | 画布底边到字幕底边的距离占画布高的比例。 |
| `fontSizePx` | number | 否 | **42** | **6 – 300**（越界**夹取**，不拒绝） | `import_*` | 字号（文档像素）；一行比水平安全区宽时会自动缩号，但绝不小于 6 px。 |
| `outputPath` | string | 否 | — | 绝对路径，扩展名必须匹配 | `export_*` | 要写的文件；缺的目录会被创建、同名文件被替换。**省略则只在回执里返回文档**。 |

> 导入时的字号与边距只影响**新排的**文本层；工程既有的其它图层不受影响。字体名固定为库层的
> `DefaultFontName`（`Segoe UI`）。

### 50.2 导入字幕 / Import

```json
{
  "tool": "editor_srt_subtitle",
  "arguments": {
    "operation": "import_srt",
    "path": "C:\\subs\\ep01.en.srt",
    "bottomMarginFrac": 0.08,
    "fontSizePx": 44
  }
}
```

```json
{
  "tool": "editor_srt_subtitle",
  "arguments": {
    "operation": "import_vtt",
    "content": "WEBVTT\n\n00:00:01.000 --> 00:00:03.500\nHello there\n"
  }
}
```

### 50.3 导出字幕 / Export

```json
{
  "tool": "editor_srt_subtitle",
  "arguments": {
    "operation": "export_srt",
    "outputPath": "C:\\subs\\ep01.en.srt"
  }
}
```

```json
{ "tool": "editor_srt_subtitle", "arguments": { "operation": "export_vtt" } }
```

不给 `outputPath` 时回执里带着整份文档，可以直接交给播放器，不用再读盘。

### 50.4 返回字段 / Reply

`import_*`：`tool`、`operation`、`format`（`srt` 或 `vtt`）、`cueCount`（**成功解析**的 cue 数）、
`layerCount`、`window{startFrame,endFrame,frames}`（整批覆盖的帧窗）、
`timeline{durationFrames,framesPerSecond,loop}`、`layerIds[]`、
`source{kind:"content"}` 或 `source{kind:"file",path}`、`note`。

`export_*`：`tool`、`operation`、`format`、`cueCount`、`characters`（文档字符数）、`content`（整份字幕文档）、
`timeline{durationFrames,framesPerSecond,loop}`、可选 `savedTo`（真的写盘时给出的绝对路径）、`note`。
隐藏图层与没有任何文字的图层**不会**被导出。

### 50.5 拒绝条件 / Refusals

- `operation` 缺失或不在四个值里。
- 导入时 `content` 与 `path` **都**没给；`path` 是相对路径、是文件夹、不存在、或超出大小上限。
  内容里读不出时钟的块会被**跳过**，不会因此拒绝整份文件。
- `bottomMarginFrac`/`fontSizePx` 不是**有限数**（`NaN`/`Infinity`）：工具层直接拒绝；而**有限的越界值会被
  夹进 0–0.4 / 6–300 而不是报错**（库层 `Math.Clamp`）——这与 schema 的 `minimum`/`maximum` 读起来像校验的
  印象不同，属于实现比描述宽的地方（见 §81.3）。
- 导出时 `outputPath` 不是绝对路径、指向一个**文件夹**，或扩展名与 `export_srt`/`export_vtt` 不匹配。
- 每条字幕都是一个图层，所以 cue 数受工程的图层预算约束（库层另有 `MaxCues = 2000` 的解析上限）。

### 50.6 典型组合 / Typical combinations

- **接外挂字幕**：`editor_srt_subtitle import_srt` → `editor_smart_caption cinematicSubtitle` 统一字型 →
  `editor_export_video_hq`。
- **出审片字幕**：`editor_watermark_branding review-slate` → `editor_srt_subtitle export_vtt` →
  `editor_batch_render` 出样片。
- **换语言版本**：`editor_srt_subtitle import_vtt` 导入译文 → `editor_snapshot_diff capture_baseline` 留证。

---

---

## §51 `editor_motion_curve` — 物理动效曲线烘焙 / Physical motion curves

**中文速查.** 把一个 AE 级别的**物理曲线**烘到一个图层的变换轨道上并原子存盘，不需要运行中的编辑器。四个预置：
`springSlideIn` 让图层从 `fromOffsetX`/`fromOffsetY` 的位置被一根阻尼弹簧（`stiffness`、`damping`）抛过目标位，
再**刚好**落回它原本的姿势；`elasticPopScale` 把缩放从 `fromScale` 弹到 `toScale`，越过目标 `overshoot` 之后
回弹到位；`anticipationWhip` 先朝反方向蓄力 `pullbackRatio`，再以 `deltaX`/`deltaY` 甩过去、回弹一次停住；
`smoothSettleRotate` 用一条五次 S 曲线把旋转从 `fromDeg` 走到 `toDeg`，两端速度都为零。曲线在
`startFrame..endFrame`（**含两端**）的**每一帧**都采样，所以在编辑器的线性求值器下**逐帧精确**，
首末帧就是你要的值。`springSlideIn` 与 `anticipationWhip` 会在窗口内采样**已有关键帧**再把偏移叠上去，
因此能和现有动画叠加。

**English.** Bake one After Effects grade physical motion curve — spring, elastic pop, anticipation whip
or quintic rotation — onto a layer of a saved `.comp`, sampled on every frame and saved atomically.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（类 `EditorTools`；服务进程内读包 + 曲线库逐帧烘焙 + 摘要守卫原子保存） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `projectPath`、`layerId`、`preset`、`startFrame`、`endFrame` |
| 类位置 | `EditorTools.MotionCurve.cs` 的 `public static partial class EditorTools` |

### 51.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 preset | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `projectPath` | string | 是 | — | 含 `manifest.json` 的目录 | all | 要读写的 `.comp` 文件夹。 |
| `layerId` | string | 是 | — | 现有图层 UUID | all | 接收曲线的图层。文件夹与调整层被拒绝（它们没有自己的摆放）。 |
| `preset` | string enum | 是 | — | `springSlideIn` \| `elasticPopScale` \| `anticipationWhip` \| `smoothSettleRotate` | — | 四条曲线，严格区分大小写。 |
| `startFrame` | integer | 是 | — | ≥ 0 | all | 曲线首个时间线帧（含），承载起始姿势。 |
| `endFrame` | integer | 是 | — | ≥ 1，且**严格大于** `startFrame` | all | 曲线末帧（**含**）。窗口最长 **2000** 帧；超出当前时长会**增长**时间线而不是裁掉。 |
| `fromOffsetX` | number | 否 | `0` | ±100000 | `springSlideIn` | 起始帧上的水平位移（文档像素）：图层从这里出发，越过后才落位。 |
| `fromOffsetY` | number | 否 | `0` | ±100000 | `springSlideIn` | 起始帧上的垂直位移。 |
| `stiffness` | number | 否 | **180** | **1 – 10000** | `springSlideIn` | 弹簧刚度（自然角频率的平方）；越大入场越快越紧。 |
| `damping` | number | 否 | **14** | **0.5 – 500** | `springSlideIn` | 单位质量的阻尼系数；14 约是临界阻尼的 0.55、过冲约 15%。 |
| `fromScale` | number | 否 | `0` | **0 – 1000** | `elasticPopScale` | 起始帧的缩放；`0` 表示"从无到有"弹出，内部按时间线允许的最小值 **.001** 处理。 |
| `toScale` | number | 否 | `1` | **.001 – 1000** | `elasticPopScale` | 末帧的缩放，精确落在这里。 |
| `overshoot` | number | 否 | **.22** | **0 – 0.6** | `elasticPopScale` | 越过目标的峰值回弹量，按行程的比例；`0` 就是没有回弹的平顺落位。 |
| `deltaX` | number | 否 | `0` | ±100000 | `anticipationWhip` | 水平行程（文档像素）；末帧停在原姿势 + 这个行程上。 |
| `deltaY` | number | 否 | `0` | ±100000 | `anticipationWhip` | 垂直行程。 |
| `pullbackRatio` | number | 否 | **.18** | **0 – 1** | `anticipationWhip` | 甩出前反方向蓄力的深度，按行程比例；`0.18` 表示先退 18%。 |
| `fromDeg` | number | 否 | `0` | ±10000 | `smoothSettleRotate` | 起始帧的**绝对**旋转角（度）。 |
| `toDeg` | number | 否 | `0` | ±10000 | `smoothSettleRotate` | 末帧的**绝对**旋转角。 |
| `save` | boolean | 否 | `true` | — | all | `false` = 算完并校验，不写盘。 |

### 51.2 弹簧入场 / Spring slide in

```json
{
  "tool": "editor_motion_curve",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "preset": "springSlideIn",
    "startFrame": 0,
    "endFrame": 24,
    "fromOffsetX": -420,
    "fromOffsetY": 0,
    "stiffness": 180,
    "damping": 14
  }
}
```

### 51.3 弹性弹入 / Elastic pop

```json
{
  "tool": "editor_motion_curve",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "preset": "elasticPopScale",
    "startFrame": 0,
    "endFrame": 18,
    "fromScale": 0,
    "toScale": 1,
    "overshoot": 0.24
  }
}
```

### 51.4 预备甩出 / Anticipation whip

```json
{
  "tool": "editor_motion_curve",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "preset": "anticipationWhip",
    "startFrame": 0,
    "endFrame": 20,
    "deltaX": 620,
    "deltaY": -80,
    "pullbackRatio": 0.18
  }
}
```

### 51.5 平顺转角 / Smooth settle rotation

```json
{
  "tool": "editor_motion_curve",
  "arguments": {
    "projectPath": "C:\\work\\mv.comp",
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "preset": "smoothSettleRotate",
    "startFrame": 0,
    "endFrame": 30,
    "fromDeg": -12,
    "toDeg": 0
  }
}
```

### 51.6 返回字段 / Reply

`tool`、`projectPath`、`layerId`、`layerName`、`preset`（回显规范名）、
`window{startFrame,endFrame,frames}`（`frames = endFrame − startFrame + 1`）、
`parameters{…本次实际使用的参数…}`、
`curve{minimum,maximum,overshoot,anticipation}`（烘焙出的取值区间；`overshoot` 是超出 1 的正向余量、
`anticipation` 是跌破 0 的负向余量）、`properties[]`（被写曲线的属性名）、
`endpoints{<属性>:{first,last}}`（首末帧的确切值）、`keyframeCount`、
`timeline{durationFrames,framesPerSecond}`、`saved`、`note`。

### 51.7 拒绝条件 / Refusals

- `projectPath` 缺失或目录里没有 `manifest.json`；`layerId` 缺失、不是 UUID、或工程里没有该图层。
- 目标是**文件夹或调整层**（没有自己的摆放可动）。
- `preset` 缺失或不在四个值里；缺 `startFrame` 或 `endFrame`；`startFrame` 为负；
  `endFrame` 不大于 `startFrame`；窗口超过 **2000** 帧。
- `stiffness` 不在 1–10000、`damping` 不在 0.5–500、`overshoot` 不在 0–0.6、`pullbackRatio` 不在 0–1、
  `toScale` 不在 .001–1000、位移超出 ±100000、角度超出 ±10000。
- 烘焙后的 manifest 校验不通过（例如画布放不下）。被拒时**什么都没写**。

### 51.8 典型组合 / Typical combinations

- **UI 弹入**：`editor_vector_badge` 生成徽章 → `editor_motion_curve elasticPopScale` →
  `editor_apply_bezier_curve` 修速度手感。
- **大标题入场**：`editor_kinetic_title_v2 typewriter` → `editor_motion_curve springSlideIn` →
  `editor_camera_shake` 补冲击。
- **转场甩镜**：`editor_motion_curve anticipationWhip` → `editor_glitch_transition` →
  `editor_export_video_hq`。

---

---

## §52 `editor_chapter_markers` — 章节标记与目录 / Chapter markers and table of contents

**中文速查.** 一次调用补齐"成片章节"的四个方向：`detect` 从**已保存的 `.comp` 包**里推导章节——每个**顶层可见
画面层**切入的边界都是一个候选起点，第 0 帧永远开出第一章（YouTube 与 Bilibili 只显示以 00:00 开头的列表），
起点间距小于 `minChapterFrames`（默认 **30** 帧）的候选**折进正在运行的那一章**，所以几帧之内先后开始的标题、
台标与下三分之一读作**一节**而不是三节；结尾不足同样帧数的短章也会折回前一章。隐藏层、**分组内**的层和调整层
永远不开章（它们不改变观众看到的画面），音轨片段（`audioOnly`）也不算。章节名取开启它的图层名，空白则回落到
`Chapter N`。回执同时带 **YouTube/Bilibili 时间戳列表**、**FFmpeg 章节文档**与**平台门槛提示**，所以一次调用就
能回答"这版能上目录吗"。`format_youtube` 与 `format_ffmpeg` 格式化调用方**已有**的 `chapters` 数组，省略该数组
时就从 `projectPath` 现场推导；`parse_youtube` 是反向操作：把粘贴来的简介读回章节，每章结束于下一章起点，最后
一章结束于 `totalFrames`。只读包；只有 `outputPath` 会写盘，且写前先校验扩展名。

**English.** The four directions of the chapter library behind one MCP surface: detect a saved timeline's
chapters, write the platform timestamp list, write the FFmpeg `;FFMETADATA1` chapter document, or read a
pasted description back into chapters — all without a running editor, reading the package and nothing else.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内读包 + 推导/格式化 + 可选写一个文本文件；**不写包**） |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、**`idempotentHint=true`**、`openWorldHint=false` |
| 必填 | `operation`（schema 只标这一个；`detect` 另需 `projectPath`，`parse_youtube` 另需 `content`，`format_*` 需要 `chapters` 或 `projectPath` 二者之一） |
| 类位置 | `EditorTools.Chapters.cs` 的 `public static partial class EditorTools` |

> 与 §50 的 `editor_srt_subtitle`、§37 的 `editor_export_edl` 同一形状：库函数干活，工具层只做参数解析与
> 分发，`Program.cs` 接入时**不需要**先 `open_project`——它自己按 `projectPath` 读包。回执里有 `projectPath`
> （服务端解析后的绝对路径或 `null`），**没有** `saved`。

### 52.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 用于 operation | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- | --- |
| `operation` | string enum | **是** | — | `detect` \| `format_youtube` \| `format_ffmpeg` \| `parse_youtube` | — | 四个动作，**严格区分大小写**（`StringComparer.Ordinal`）。一次调用只做一个。 |
| `projectPath` | string | 条件 | — | 含 `manifest.json` 的绝对 `.comp` 目录 | all | `detect` 的必填项；其余动作靠它取**帧率、时长与默认标题**。包**只读**。 |
| `chapters` | array | 条件 | — | `{startFrame*, endFrame*, title}` 数组 | `format_youtube`、`format_ffmpeg` | 要格式化的章节，按序。省略时从 `projectPath` 现场检测。章节不得重叠：`startFrame` 必须递增、`endFrame` 不得越过下一章起点、且必须大于自己的 `startFrame`。数组元素 `additionalProperties:false`。 |
| `chapters[].startFrame` | integer | **是** | — | ≥ 0 | 同上 | 章节首帧，从 0 数、**含**。 |
| `chapters[].endFrame` | integer | **是** | — | > `startFrame` | 同上 | 章节后第一帧，**不含**。 |
| `chapters[].title` | string | 否 | 空 → `Chapter N` | ≤ **200** 字符（超长**截断**，不拒绝） | 同上 | 章节标题；折叠成一行并去掉控制字符与零宽字符。 |
| `fps` | number | 条件 | 有 `projectPath` 时用工程帧率 | **1 – 120**（接受 23.976 这类小数） | all | 章节帧号的计数帧率。没有 `projectPath` 就必须给，否则拒绝。 |
| `totalFrames` | integer | 否 | 有 `projectPath` 时用时间线时长 | ≥ 1 | `parse_youtube` | 视频总长；**最后一章结束于此**。 |
| `content` | string | 条件 | — | 粘贴的时间戳文本 | `parse_youtube` | 要读回的简介/时间戳列表。**必填**。 |
| `minChapterFrames` | integer | 否 | **30** | ≥ 0（`0` = 保留每个边界） | `detect`（`format_*` 现场检测时同样生效） | 两个起点相距多远才另开一章；负值被库层拒绝。 |
| `projectTitle` | string | 否 | 有 `projectPath` 时用**包文件夹名** | ≤ 200 字符（截断） | `format_ffmpeg` | 写在第一个 `[CHAPTER]` 之前的全局 `title=`；两者都没有则不写全局标题。 |
| `outputPath` | string | 否 | — | **绝对路径**；`format_youtube` 要 `.txt`/`.md`，`format_ffmpeg` 要 `.txt`/`.ffmetadata`/`.metadata` | `format_youtube`、`format_ffmpeg` | 要写的文件；缺的目录会被创建，同名文件被替换（UTF-8 无 BOM）。**省略则只在回执里返回文档**。 |

### 52.2 从时间线检测章节 / Detect the chapters

```json
{
  "tool": "editor_chapter_markers",
  "arguments": {
    "operation": "detect",
    "projectPath": "C:\\work\\ep01.comp"
  }
}
```

- 第 0 帧**永远**是第一章（两个平台都只显示以 `00:00` 开头的列表）。
- 起点间距 `< minChapterFrames` 的候选折进当前章；结尾不足 `minChapterFrames` 的短章折回前一章。
- 只有**顶层、可见、带画面**的层的轨道起点算边界；隐藏层、分组内的层、调整层、`audioOnly` 片段都不算。
- 章节名 = 开启它的图层名；图层名为空白时用**媒体素材名**，都没有则 `Chapter N`。
- 检测结果**恰好覆盖** `[0, durationFrames)`：非重叠、按起点升序、无空洞。

### 52.3 生成平台时间戳列表 / Write the platform timestamp list

```json
{
  "tool": "editor_chapter_markers",
  "arguments": {
    "operation": "format_youtube",
    "projectPath": "C:\\work\\ep01.comp",
    "outputPath": "C:\\work\\out\\ep01-chapters.txt"
  }
}
```

格式：每章一行 `MM:SS Title`；某章起点进入一小时以后整体切换成 `HH:MM:SS Title`；时钟是章起点**四舍五入到
整秒**；行尾是 CRLF（与项目其它文本导出一致）；空白标题写成 `Chapter N`。**不会**把第一章强行改成 `00:00`——
调用方要发布就得自己把第一章移到第 0 帧。

### 52.4 生成 FFmpeg 章节文档 / Write the FFmpeg chapter document

```json
{
  "tool": "editor_chapter_markers",
  "arguments": {
    "operation": "format_ffmpeg",
    "chapters": [
      { "startFrame": 0,   "endFrame": 720,  "title": "Cold open" },
      { "startFrame": 720, "endFrame": 1800, "title": "Act 1 — the letter" }
    ],
    "fps": 30,
    "projectTitle": "Ep01 — The Letter",
    "outputPath": "C:\\work\\out\\ep01.ffmetadata"
  }
}
```

文档形如 `;FFMETADATA1` + 可选全局 `title=` + 每章一个 `[CHAPTER]` 块，块内固定 `TIMEBASE=1/1000`、
整数毫秒 `START`/`END`（四舍五入）与转义过的 `title=`（`\`、`=`、`;`、`#` 各加一个反斜杠，正是 FFmpeg 读取端
的反转义规则）。它就是 `ffmpeg -i in.mp4 -i ep01.ffmetadata -map_metadata 1 -codec copy out.mp4` 吃的那份。

### 52.5 读回粘贴的时间戳 / Parse a pasted description

```json
{
  "tool": "editor_chapter_markers",
  "arguments": {
    "operation": "parse_youtube",
    "content": "BEST OF 2026\n\n00:00 Cold open\n00:41 The letter\n01:02:03 Long take\n- 02:10: Outro",
    "fps": 30,
    "totalFrames": 3960
  }
}
```

接受：`00:00`、`0:00`、`01:02:03` 三种时钟，可选小数秒（`.` 或 `,`，最多 3 位），前置项目符号
（`*`、`•`、`·`、`▪`、`●`、`○`、`◦`、`>`、`-`、`–`、`—`），时钟与标题之间的 `-`、`:`、`|` 分隔符。**读不出时钟
的行**（标题、句子、链接、分/秒越过 59 的假时钟）直接**跳过**而不拒绝整份粘贴；时钟落在 `totalFrames` 之外的
丢弃；重复时钟保留第一次的标题；解析结果按帧号排序，每章结束于下一章起点，最后一章结束于 `totalFrames`。

### 52.6 返回字段 / Reply

`tool`、`operation`、`projectPath`（服务端解析后的绝对路径，未给则为 `null`）、
`timeline{durationFrames,framesPerSecond}`（未给包时两个都是 `null`）、`fps`、
`minChapterFrames`（只有 `detect` 有值，其余 `null`）、`totalFrames`（只有 `parse_youtube` 有值，其余 `null`）、
`chapterCount`、`chapters[{startFrame,endFrame,durationFrames,timestamp,title}]`（`timestamp` 是按 `fps` 算出的
时钟串）、`youtubeText`（`format_ffmpeg` 时为 `null`，其余为完整时间戳文档）、`ffmpegMetadata`（`format_youtube`
时为 `null`，其余为完整元数据文档）、`outputPath`（真的写盘时为绝对路径，否则 `null`）、`fileSizeBytes`（没有
写盘则 `null`）、`requirements[]`（平台门槛提示）、`note`。

`requirements` 逐条给出"这份列表还不能发布"的原因：

| 提示 | 触发条件 |
| --- | --- |
| 列表为空 | `chapterCount == 0` |
| 首章不在 `00:00` | `chapters[0].startFrame != 0`（两个平台都只显示以 00:00 开头的列表） |
| 章节数不足 | `chapterCount < 3` |
| 章节太短 | 最短一章 `< 10 秒`（`YouTubeMinimumChapterSeconds × fps`） |

### 52.7 拒绝条件 / Refusals

- `operation` 缺失，或不在四个值里（给出可用的四个名字）。
- `detect` 没有 `projectPath`；`projectPath` 不是工程目录（没有 `manifest.json`）。
- 既没有 `fps` 也没有 `projectPath`（无法把帧号换算成时钟）；`fps` 非有限数或不在 1–120。
- `parse_youtube` 没有 `content`；`totalFrames` 小于 1（库层拒绝）。
- `format_youtube`/`format_ffmpeg` 既没给 `chapters` 也没给 `projectPath`。
- `chapters` 不是数组、元素不是对象、缺 `startFrame`/`endFrame`，或章节重叠/起点不递增/终点不大于起点。
- `minChapterFrames` 为负。
- `outputPath` 给了但 `operation` 是 `detect`/`parse_youtube`；路径不是绝对路径；扩展名与动作不匹配
  （`format_youtube` 只收 `.txt`/`.md`，`format_ffmpeg` 只收 `.txt`/`.ffmetadata`/`.metadata`）。
- 包读不出来（manifest 损坏、版本不认识）。被拒时**不写任何文件**。

### 52.8 典型组合 / Typical combinations

- **发片清单**：`editor_export_video_hq` 出片 → `editor_chapter_markers detect` 看 `requirements[]` 是否全绿 →
  `format_youtube` 写 `ep01-chapters.txt` 粘进简介。
- **把章节真正嵌进 MP4**：`detect` → `format_ffmpeg`（`projectTitle`）→ 外部
  `ffmpeg -i out.mp4 -i ep01.ffmetadata -map_metadata 1 -codec copy` 封装。
- **章节 + 字幕一起交付**：`editor_srt_subtitle export_vtt` → `editor_chapter_markers format_youtube` →
  `editor_batch_render` 出多规格样片。
- **审片回读**：客户给回一份带时间码的反馈 → `parse_youtube` 读成章节 → `editor_snapshot_diff capture_baseline`
  记基线，逐条对照。

---

## §53 `editor_chroma_key` — 绿幕抠像与去溢色 / Chroma key and despill

**中文速查.** 把绿幕、蓝幕或任意自定义色从**一个栅格图层**里抠掉，并把幕布溢色一起压平，发布成该图层新的
透明像素资产——**一次 Undo**。蒙版建在 YCbCr 的**色度**距离里（每个像素的色度与键色各自除以自己的亮度再比较），
所以照明不均的圆形天幕（顶部 100%、角落 40%）会落在同一个值上一块抠掉，蓝幕与绿幕也不必重新调参：`similarity`
是"抠到全透明"的半径、`smoothness` 是它上面那条羽化带，两者都以**键色自身色度强度**为单位，因此同一组数字对任何
键色含义相同。任何**中性**像素（无色相可言的白、灰、黑）到键色的距离恒为 1，所以白衬衫、灰墙、黑遮光罩永远在键色
够不到的地方（只要 `similarity + smoothness ≤ 1`）。`despillStrength` 在同一个 pass 里把**键色通道**高过另两个通道的部分拉平到较高的
那个：皮肤、头发、服装上的绿色反弹会变中性，而红、暖色**不受影响**（它们的键色通道本来就不占优）。回执报告
真正发生了什么——多少像素变全透明、多少落在羽化带、多少保持不透明——所以"抠掉了主体"在回执里就能看出来。

**English.** Cut a green screen, a blue screen or a custom color out of one raster layer, suppress the
screen's spill and publish the result as that layer's new transparent asset in one undoable step — with a
pixel census so a key that ate the subject is visible in the reply.

| 项 | 值 |
| --- | --- |
| 路由 | 内存文档（`CallChromaKeyAsync(EditorDocument, JsonObject, ICollection<string>?)`）——**不读盘不写盘**，宿主 load → 校验 → 摘要守卫原子保存 |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、**`destructiveHint=true`**、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `layerId` |
| 类位置 | `EditorTools.ChromaKey.cs` 的 `public static partial class EditorTools` |

> 需要先用 `open_project` 打开工程：它和 §48 的 `editor_asset_cleanup`、§49 的 `editor_thumbnail_poster` 一样
> 作用于**已加载的文档**，由宿主负责校验与保存。第三个参数 `rewrittenAssets` 是给宿主的**出口**：像素真的变了
> 才会把该图层的 PNG 名加进去，于是保存时只重编码这一个文件，其余资产原样留在盘上。
> `destructiveHint=true` 的原因很具体：它**替换像素**，只是恰好一步 Undo 能撤回。

### 53.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `layerId` | string | **是** | — | 工程内栅格图层的 UUID | 要抠的图层。分组、调整层、可编辑文本、形状层、网页场景都会被拒（像素编辑会让它们不能再编辑）。 |
| `preset` | string enum | 否 | **`green`** | `green` \| `blue` \| `custom` | `green` 抠纯绿 `#00FF00`、`blue` 抠纯蓝 `#0000FF`，两者容差完全相同；`custom` 用 `keyColor`。**区分大小写**。 |
| `keyColor` | string | 条件 | — | `#RRGGBB` | `custom` 必填的幕布色；中性灰没有色度可抠，会被拒。读取端**也接受** `[r, g, b]` 三元数组（任一通道 > 1 时按 0–255 解释），虽然 schema 只声明了字符串。 |
| `similarity` | number | 否 | **0.45** | **0–1** | 抠到全透明的半径（以键色色度为单位的距离）。调大能吃掉更不均的幕布，也会更贴主体。 |
| `smoothness` | number | 否 | **0.25** | **0–1** | `similarity` 之上的羽化带宽度（同样单位），用 smoothstep 过渡；`0` 是硬边。 |
| `despillStrength` | number | 否 | **1** | **0–1** | 每个剩余像素被移除的键色溢色比例；`1` 全移除，`0` 原样保留。 |
| `save` | boolean | 否 | **`true`** | — | `false` = 照常抠并报告计数，但**不写盘**，让客户端先看 `stats` 再决定提交。 |

### 53.2 绿幕抠像 / Green screen

```json
{
  "tool": "editor_chroma_key",
  "arguments": {
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "preset": "green",
    "similarity": 0.45,
    "smoothness": 0.25,
    "despillStrength": 1.0
  }
}
```

图层保留自己的 id、名称、摆放、蒙版、特效与关键帧：只有像素资产被同一尺寸的新透明图替换，画面里没有任何东西
位移一个像素的子单位，一步 Undo 就把旧资产放回来。

### 53.3 蓝幕与自定义色 / Blue screen and a custom key

```json
{
  "tool": "editor_chroma_key",
  "arguments": {
    "layerId": "9A2B7C10-4D3E-4A55-8B21-7C0D9E1F2A34",
    "preset": "blue",
    "similarity": 0.38,
    "smoothness": 0.18
  }
}
```

```json
{
  "tool": "editor_chroma_key",
  "arguments": {
    "layerId": "9A2B7C10-4D3E-4A55-8B21-7C0D9E1F2A34",
    "preset": "custom",
    "keyColor": "#12B5A0",
    "similarity": 0.5,
    "smoothness": 0.3,
    "despillStrength": 0.8
  }
}
```

自定义色的两个写法都读得懂：`"keyColor": "#12B5A0"`（推荐），或 `"keyColor": [18, 181, 160]`（0–255 字节，
任一通道 > 1 时按 255 缩放）。三个通道全是 0–1 的小数则按 0–1 直通 sRGB 解释。

### 53.4 先干跑再提交 / Dry run first

```json
{
  "tool": "editor_chroma_key",
  "arguments": {
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "preset": "green",
    "similarity": 0.62,
    "save": false
  }
}
```

读 `stats.keyedShare`：**接近 1** 说明幕布确实就是背景；**接近 0** 说明这个键色一个像素都没找到，或者容差太紧。
确认后再带 `save:true` 重跑（或由宿主直接保存）。

### 53.5 返回字段 / Reply

`tool`、`layerId`、`layerName`、`key{preset,hex,color[red,green,blue]}`（`hex` 是 `#RRGGBB`，`color` 是 0–1 直通
sRGB 三元组）、`options{similarity,smoothness,despillStrength}`（**实际生效**的三个数字，回显解析后的值）、
`surface{width,height}`（图层自己的像素网格，从不重采样）、`changed`（是否真的发布了新资产与一步历史）、
`stats{keyedTransparentPixels,edgeFeatherPixels,opaquePixels,totalPixels,keyedShare}`（三个计数相加恰好等于
`totalPixels`；`keyedShare = 全透明像素 / totalPixels`，空画面报 0 而不是 NaN）、`saved`（`save` 的回显，**不是**
"已经存盘"的保证——保存由宿主完成）、`note`。

`changed:false` 只有一种情形，且**不会**新增历史步骤：抠完之后每个字节都与原样相同——图层里没有这个键色的
任何字节（连同溢色也没有），或容差紧到一个像素都没碰到。文档处于文本草稿时是**报错**，不是 `changed:false`。
`stats` 描述的是**蒙版判定**而不是像素原本的覆盖度：本来半透明的主体像素仍算进主体，本来完全不透明的像素才会
被算进幕布。

### 53.6 拒绝条件 / Refusals

- 没有打开的工程（先 `open_project`）；`layerId` 缺失或不是 UUID；工程里没有这个图层（回执提示先调
  `get_project_state` 取当前 id）。
- `preset` 不是 `green`/`blue`/`custom`；`custom` 没给 `keyColor`，给了但不是 `#RRGGBB`，或键色是**中性灰**
  （没有色度可抠，库层抛错）。
- `similarity`/`smoothness`/`despillStrength` 不是有限数或不在 0–1（**报错而不是静默夹取**）。
- 图层不能被抠：分组、调整层、可编辑文本、形状层、网页场景、没有存像素的图层、锁定像素或透明度编辑的图层，
  或文档正处于文本草稿中——一律拒绝并**什么都不写**。
- `save` 不是布尔值。

### 53.7 典型组合 / Typical combinations

- **绿幕合成**：`editor_layer_import` 导入前景 → `editor_chroma_key green` → `editor_reframe_aspect_ratio`
  换画幅（透明区保留）→ `editor_export_video_hq`。
- **要求严格的边缘**：`editor_chroma_key` 先 `save:false` 读 `edgeFeatherPixels` 调 `smoothness` →
  再真跑 → `editor_apply_bezier_curve` 给图层补入场动效。
- **抠像后出封面**：`editor_chroma_key custom` 抠掉品牌色底板 → `editor_thumbnail_poster impactBoldCover`
  压标题 → `editor_export_image` 出带 alpha 的 PNG。
- **审片前确认没有误伤**：`editor_chroma_key` → `editor_color_histogram analyze` 看边缘区域有没有被吃掉 →
  `editor_snapshot_diff capture_baseline` 留证。

---

## §54 `editor_scene_transition` — 双镜转场 / Shot-to-shot transitions

**中文速查.** 把**两个相邻镜头**合成一次转场，四选一：`dip_to_color`（过一张纯色卡，默认黑场，也可白闪或任意
品牌色）、`whip_push`（两个镜头同速同向甩出/甩入，接缝上带三帧运动模糊）、`zoom_punch`（出镜加速到
`peakScale`，入镜从同一放大倍数落回，切点藏在一次连续变焦里）、`cross_dissolve`（同一曲线叠化，同时向外
"呼吸"，所以快叠化读起来像光圈或扇面张开而不是鬼影）。库层把两个镜头**重新计时**进同一个窗口——片段只会被
**加宽**去覆盖窗口，绝不缩短——并在窗口的**每一帧**上打关键帧，所以转场在 app 里原生播放、事后仍可编辑、一次
Undo 就撤回两边的片段与关键帧。每个镜头的第一颗键落在窗口首帧、最后一颗落在窗口末帧，因此不会有任何数值泄漏
到相邻帧上；交接点固定在 `transitionStartFrame + durationFrames / 2`（整除）。`save=false` 是干跑：同样的编辑
算出来、`ProjectValidator.Validate` 校验过，但**不写盘**。

**English.** Cut between two adjacent shots with one of four library transitions, retimed into one window and keyed on
every frame of it, validated and saved atomically under the package digest guard.

| 项 | 值 |
| --- | --- |
| 路由 | 服务进程内读包 → `TransitionPackLibrary` 一步编辑 → `ProjectValidator.Validate` → `ProjectStore.SaveAsync`（摘要守卫）；**不需要运行编辑器** |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、**`destructiveHint=true`**、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `action`、`projectPath`、`outgoingLayerId`、`incomingLayerId`、`transitionStartFrame` |
| 类位置 | `EditorTools.Transitions.cs` 的 `public static partial class EditorTools` |
| 入口 | `SceneTransitionTools()`、`IsSceneTransitionTool(name)`、`CallSceneTransitionAsync(arguments)` |

> `required` 里**没有** `durationFrames`/`dipColor`/`direction`/`peakScale`/`save`：前四个的默认值**按 action 不同**
> （见 54.1），`save` 缺省是 `true`。默认值来自 `TransitionPackLibrary` 自己的常量
> （`DefaultDipToColorFrames=16`、`DefaultWhipPushFrames=14`、`DefaultZoomPunchFrames=14`、
> `DefaultCrossDissolveFrames=18`），不是工具层另抄一份。

### 54.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `action` | string enum | **是** | — | `dip_to_color` \| `whip_push` \| `zoom_punch` \| `cross_dissolve` | 要做的转场。**区分大小写**（`Ordinal` 字典查找），且必须正好是这四个之一。 |
| `projectPath` | string | **是** | — | 含 `manifest.json` 的绝对 `.comp` 目录 | 要改的工程包。不是工程目录直接拒（`ProjectStore.IsProjectDirectory`）。 |
| `outgoingLayerId` | string | **是** | — | 工程内的图层 UUID | 转场里**离开**的镜头。必须是可绘制、位置未锁定的栅格图层；分组、调整层、坏变换都会被拒。 |
| `incomingLayerId` | string | **是** | — | 工程内的图层 UUID | 转场里**进入**的镜头。必须与 `outgoingLayerId` 不同，否则拒。 |
| `transitionStartFrame` | integer | **是** | — | **0 – 215999** | 转场第一帧。窗口 = 该帧起 `durationFrames` 帧，交接点 = 该帧 + `durationFrames / 2`。超出时间线规划上限直接拒。 |
| `durationFrames` | integer | 否 | 按 action：dip **16**、whip **14**、zoom **14**、dissolve **18** | **3 – 240** | 窗口长度。`startFrame + durationFrames` 超出 216000 会被拒（不是夹取）。 |
| `dipColor` | array\<number\> | 否 | 黑 `[0,0,0]`（alpha 1） | **3 或 4** 个通道，每个 **0–1** | 仅 `dip_to_color`：中途过的色卡。`[1,1,1]` 是白闪，四通道时第四位是 alpha。只给 3 位 = 不透明。 |
| `direction` | string enum | 否 | **`left`** | `left` \| `right` \| `up` \| `down` | 仅 `whip_push`：画面行进方向。**大小写不敏感**（`OrdinalIgnoreCase` 集合比较）。 |
| `peakScale` | number | 否 | **1.45** | **1.05 – 4.0** | 仅 `zoom_punch`：交接帧的放大倍数。非有限数或越界都拒。 |
| `save` | boolean | 否 | **`true`** | — | `false` = 算出并校验转场，但**一个字节都不写**，让客户端先看回执再决定提交。 |

### 54.2 最小调用：黑场过色 / Minimal call

```json
{
  "tool": "editor_scene_transition",
  "arguments": {
    "action": "dip_to_color",
    "projectPath": "D:\\Projects\\Ep01.comp",
    "outgoingLayerId": "0F1E2D3C-4B5A-4978-8695-A4B3C2D1E0F9",
    "incomingLayerId": "1A2B3C4D-5E6F-4A7B-8C9D-0E1F2A3B4C5D",
    "transitionStartFrame": 96
  }
}
```

上例吃 action 自带的 16 帧：窗口 `96–111`，交接帧 `104`。

### 54.3 甩镜与变焦 / Whip push and zoom punch

```json
{
  "tool": "editor_scene_transition",
  "arguments": {
    "action": "whip_push",
    "projectPath": "D:\\Projects\\Ep01.comp",
    "outgoingLayerId": "0F1E2D3C-4B5A-4978-8695-A4B3C2D1E0F9",
    "incomingLayerId": "1A2B3C4D-5E6F-4A7B-8C9D-0E1F2A3B4C5D",
    "transitionStartFrame": 240,
    "durationFrames": 12,
    "direction": "Up"
  }
}
```

```json
{
  "tool": "editor_scene_transition",
  "arguments": {
    "action": "zoom_punch",
    "projectPath": "D:\\Projects\\Ep01.comp",
    "outgoingLayerId": "0F1E2D3C-4B5A-4978-8695-A4B3C2D1E0F9",
    "incomingLayerId": "1A2B3C4D-5E6F-4A7B-8C9D-0E1F2A3B4C5D",
    "transitionStartFrame": 240,
    "durationFrames": 10,
    "peakScale": 2.2
  }
}
```

`whip_push` 的两个镜头**走同样的距离与进度**，所以中途不可能裂出缝；`direction` 写成 `"Up"` 也读得懂
（大小写不敏感）。`zoom_punch` 的入镜从出镜离开时的同一倍数起手，切点因此藏在一个连续动作里。

### 54.4 干跑 / Dry run before committing

```json
{
  "tool": "editor_scene_transition",
  "arguments": {
    "action": "cross_dissolve",
    "projectPath": "D:\\Projects\\Ep01.comp",
    "outgoingLayerId": "0F1E2D3C-4B5A-4978-8695-A4B3C2D1E0F9",
    "incomingLayerId": "1A2B3C4D-5E6F-4A7B-8C9D-0E1F2A3B4C5D",
    "transitionStartFrame": 480,
    "durationFrames": 24,
    "save": false
  }
}
```

回执的 `saved:false` 与 `note` 都写明"只写进了分离的草稿并校验，没有落盘"。

### 54.5 返回字段 / Reply

`tool`、`action`、`projectPath`、`window{firstFrame, peakFrame, lastFrame, frames}`（`peakFrame` 是
`firstFrame + frames / 2`，`lastFrame` 是 `firstFrame + frames - 1`，即**含**末帧）、
`layers[{layerId, layerName, role, kind, inFrame, outFrame, keyCount, properties[]}]`（只列两个镜头与**这次新增**
的支撑层——`dip_to_color` 的色卡；`role` 是 `outgoing`/`incoming`/`supporting`，`kind` 是调整层类型名或
`raster`，`keyCount` 是该轨全部属性的键数总和，`properties` 是真正有键的属性名）、
`timeline{durationFrames, framesPerSecond, loop, trackCount}`（工程**没有**时间线时是 `{"exists": false}`）、
`saved`（`save` 的回显，**不是**"已经落盘"的保证——干跑时它就是 `false`）、`note`。

`save:true` 时保存走摘要守卫：读包前抓的 digest 与写回时的盘上 digest 不一致会抛
`ProjectConflictException` → `-32000`，并提示"别的东西写过这个工程，重读后再发"。

### 54.6 拒绝条件 / Refusals

- `action` 缺失或不是那四个之一；`projectPath` 缺失或不是工程目录（无 `manifest.json`）。
- `outgoingLayerId`/`incomingLayerId` 缺失、不是 UUID，或两者相**同**；工程里没有这两个图层。
- `transitionStartFrame` 不在 0–215999；`durationFrames` 不在 3–240；`startFrame + durationFrames` 越过
  216000（**报错而不是夹取**）。
- `direction` 不在 `left/right/up/down`；`peakScale` 非有限或不在 1.05–4.0；`dipColor` 不是 3–4 个 0–1 通道。
- 库层拒绝（`applied == false`）：两个镜头里任一个不是可绘制的、位置未锁定的栅格图层；分组/调整层/断掉的
  变换；色卡放不进文档像素预算；窗口放不进时间线。抛出的 `ArgumentException` 会逐 action 说明是哪一条
  （`SceneTransitionRefusal` 生成的文案），所以 `-32602` 的 message 本身就是修法。
- `save` 不是布尔值；包读不出来（`ProjectFormatException`）；盘上包已变（`-32000` 冲突）。

### 54.7 典型组合 / Typical combinations

- **整集装配线**：`editor_assemble_storyboard` 排镜头 → `editor_scene_transition` 逐个接缝 → `editor_color_match`
  把 B 机位拉向 A 机位 → `editor_export_edl` 出剪辑表 → `editor_export_video_hq` 出片。
- **卡点转场组**：`editor_keyframe_tools quantize` 先把镜头轨的字幕键卡到节拍网格 → 用同一个
  `transitionStartFrame`（网格线）跑 `zoom_punch durationFrames:8` → `editor_motion_curve` 补冲击收尾。
- **社媒竖屏**：`editor_reframe_aspect_ratio 9:16` → `editor_scene_transition dip_to_color`（白闪）→
  `editor_social_export_preset audit` 合规 → `editor_social_export_preset ffmpeg_args` 取渲染命令。
- **审片留痕**：转场前 `editor_snapshot_diff capture_baseline` → 转场 → `editor_snapshot_diff` 看键与片段
  到底改了多少条。

---

## §55 `editor_color_match` — 统计色彩匹配 / Statistics color transfer

**中文速查.** 把**一个栅格图层**的画面调向**另一个图层**的颜色分布，经典 Reinhard 统计迁移：参考图的每通道
均值与标准差在 YCbCr 里测量，亮度（Y）携带曝光与反差、Cb/Cr 携带蓝-黄与红-绿轴，目标被搬到那套分布上，所以
一个镜头可以直接借走另一个镜头的暖黄昏或冷月光，不必凭眼睛调。`strength` 是"搬多远"：`0` 逐字节写回原图，
`1` 完整复制参考图的分布，默认 **0.85** 读起来像"一种色调"而不是"一次硬切"。目标保留自己的 id、名称、摆放、
蒙版、特效与关键帧——**只有像素资产**换了，在同一尺寸上、alpha 与软边都不动，所以一次 Undo 就把旧资产放回来。
回执同时给出目标**匹配前**、参考图**自身**、以及**实际写入**的三套分布，所以匹配效果可以按数字验收：
写入后的均值应当落在"目标的均值 → 参考的均值"这一段上 `strength` 的位置。

**English.** Move one raster layer's color distribution onto another's with the classic Reinhard YCbCr transfer, in one
undoable step, and report the three distributions so the match can be checked numerically instead of by eye.

| 项 | 值 |
| --- | --- |
| 路由 | **内存文档**（`CallColorMatchAsync(EditorDocument, JsonObject, ICollection<string>?)`）——不读盘不写盘，宿主 load → 校验 → 摘要守卫原子保存 |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、**`destructiveHint=true`**、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `referenceLayerId`（`targetLayerId` 省略时用文档的活动图层） |
| 类位置 | `EditorTools.ColorMatch.cs` 的 `public static partial class EditorTools` |
| 入口 | `ColorMatchTools()`、`IsColorMatchTool(name)`、`CallColorMatchAsync(document, arguments, rewritten)`、`ColorMatchRequestedSave(arguments)` |

> 需要先用 `open_project` 打开工程。第三个参数 `rewrittenAssets` 是给宿主的出口：**像素真的变了**才会把该图层的
> PNG 名加进去，保存时只重编码这一个文件。`destructiveHint=true` 的原因很具体：它替换像素，只是恰好一步 Undo
> 能撤回。

### 55.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `targetLayerId` | string | 否 | 文档的 `ActiveLayerId` | 工程内栅格图层 UUID | 被调色的图层。省略时用活动图层；文档没有活动图层会拒（"Pass targetLayerId"）。分组、调整层、可编辑文本、形状、网页场景都会被拒。 |
| `referenceLayerId` | string | **是** | — | 工程内栅格图层 UUID | 被**复制**的那份观感，通常是下一个镜头。它只被读取，所以任何有存像素的栅格图层都行——包括目标自己（那样什么都不会变）。 |
| `strength` | number | 否 | **0.85** | **0–1** | 朝参考图搬多远。`0` 原样写回；`0.85` 是一种"色调"；`1` 完整复制参考图的分布。非有限或越界**报错而不是夹取**。 |
| `save` | boolean | 否 | **`true`** | — | `false` = 照样匹配并报告数字，但**不写盘**。 |

### 55.2 最小调用 / Minimal call

```json
{
  "tool": "editor_color_match",
  "arguments": {
    "targetLayerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "referenceLayerId": "9A2B7C10-4D3E-4A55-8B21-7C0D9E1F2A34"
  }
}
```

`strength` 省略即 0.85。目标与参考交换位置就是反向匹配：参考只读，所以"把参考拉向目标"要显式对调两个 id。

### 55.3 只算不写 / Measure first

```json
{
  "tool": "editor_color_match",
  "arguments": {
    "targetLayerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "referenceLayerId": "9A2B7C10-4D3E-4A55-8B21-7C0D9E1F2A34",
    "strength": 0.5,
    "save": false
  }
}
```

读 `matchedStats.mean` 与 `referenceStats.mean`：两者的差值按 `strength` 收缩。两个均值本来就接近时，
`changed` 仍可能是 `true`（字节级仍有差异），但画面上几乎看不出——这正是"这两个镜头本来就在同一光区"的证据。

### 55.4 返回字段 / Reply

`tool`、`targetLayerId`、`targetLayerName`、`referenceLayerId`、`referenceLayerName`、`strength`（**实际生效**的
数字，回显解析后的值）、`surface{width, height}`（图层自己的像素网格，从不重采样）、`changed`（是否真的发布了
新资产与一步历史）、`targetStats`、`referenceStats`、`matchedStats`、`saved`（`save` 的回显）、`note`。

三套 `*Stats` 结构完全相同：

- `pixelCount`；
- `mean{red, green, blue, luma, chromaBlue, chromaRed}`；
- `standardDeviation{red, green, blue, luma, chromaBlue, chromaRed}`。

单位是 **8 位码值 0–255**；Cb/Cr 带 128 偏移，所以 128 是中性（没有色度）。`changed:false` 只有一种情形，且
**不会**新增历史步骤：按这次 `strength` 写出来的字节与原来逐字节相同。

### 55.5 拒绝条件 / Refusals

- 没有打开的工程（先 `open_project`）；`targetLayerId` 不是 UUID；工程里没有该图层（回执提示先调
  `get_project_state`）；`referenceLayerId` 缺失或不是 UUID。
- `strength` 非有限或不在 0–1（**报错而不是静默夹取**）。
- 目标不能被调：分组、调整层、可编辑文本、形状、网页场景、没有存像素、锁定像素或透明度编辑；参考图也必须是
  有存像素的栅格图层；文档正处于文本草稿中——一律拒绝并**什么都不写**。
- `save` 不是布尔值。

### 55.6 典型组合 / Typical combinations

- **对切镜头统一**：`editor_scene_transition cross_dissolve` 接上 → `editor_color_match`（B 拉向 A）→
  `editor_color_histogram analyze` 复核曝光 → `editor_export_video_hq`。
- **先看有没有必要**：`editor_extract_palette` 两边各取主色 → 差异大才 `editor_color_match`；差异小就直接
  `editor_apply_style_bundle` 统一风格。
- **调色链路**：`editor_color_match strength:0.7` → `editor_apply_film_lut`（同一图层再压一层胶片色调）→
  `editor_thumbnail_poster` 出封面。
- **抠像前后**：`editor_chroma_key` 抠完再 `editor_color_match`，避免把幕布的绿色反光带进目标分布。

---

## §56 `editor_social_export_preset` — 社媒交付规格 / Social delivery presets

**中文速查.** 一次调用管三件事：`operation=list` 列出**全部内置交付规格**（画布、画幅、帧率、单次上传上限、
推荐视频/音频码率、H.264 level 与一句平台口径说明）；`operation=audit` 读一个已保存的 `.comp` 包，把画布尺寸、
画幅、时间线帧率与总时长逐项对照某个规格，回 `isCompliant` 加上**每一条发现**（严重度、实测事实、具体修法）；
`operation=ffmpeg_args` 生成一条**确定性的 FFmpeg 参数表**，从渲染出的图序列（`frame%06d.png`）或 `pipe:0` 或
现成视频文件编码成该规格的 MP4，可选把一条本地音频混成 AAC 音轨。**三个操作都不写文件、不起编码器、不需要
运行编辑器**。参数表只含参数本身（不含可执行名、不做 shell 引号），顺序固定、输出路径在最后，所以可以原样塞进
`ProcessStartInfo.ArgumentList`。

**English.** Plan and check a mainstream-platform delivery: list the built-in specifications, audit a saved package
against one, or get the exact FFmpeg argument vector that renders it. Nothing is written and no encoder is started.

| 项 | 值 |
| --- | --- |
| 路由 | 服务进程内（`list`/`ffmpeg_args` 纯计算；`audit` 只读包）——**不需要运行编辑器** |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | **`readOnlyHint=true`**、`destructiveHint=false`、**`idempotentHint=true`**、`openWorldHint=false` |
| 必填 | `operation` |
| 类位置 | `EditorTools.SocialPresets.cs` 的 `public static partial class EditorTools` |
| 入口 | `SocialExportPresetTools()`、`IsSocialExportPresetTool(name)`、`CallSocialExportPresetAsync(arguments)` |

### 56.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `operation` | string enum | **是** | — | `list` \| `audit` \| `ffmpeg_args` | 一次调用只做一件事。**区分大小写**。 |
| `presetId` | string enum | 否 | **`youtube_1080p60`** | 7 个内置 id（见 56.2） | 要审计或渲染的规格。`list` 不需要它。读取端**还接受** `preset` 作为同义词。 |
| `projectPath` | string | 条件 | — | 含 `manifest.json` 的绝对 `.comp` 目录 | 仅 `audit` 必填。包**只被读取**，一个字节都不写。 |
| `input` | string | 条件 | — | 图序列模式（`C:\render\frame%06d.png`）、媒体文件路径或 `pipe:0` | 仅 `ffmpeg_args` 必填，原样作为第一个 `-i`。读取端**还接受** `inputPatternOrPipe` 作为同义词。 |
| `audioPath` | string | 否 | — | 绝对本地音频路径 | 仅 `ffmpeg_args`：作为**唯一**音轨按 AAC 混入，码率取规格的音频码率。省略则输出**无声** MP4（图序列本来也没声）。必须绝对路径。 |
| `outputPath` | string | 条件 | — | 绝对 **`.mp4`** 路径 | 仅 `ffmpeg_args` 必填。已存在的同名文件会被命令覆盖；**本工具自己不写**。必须绝对路径且以 `.mp4` 结尾。 |
| `preferHardwareEncoder` | boolean | 否 | **`false`** | — | `true` 用 NVENC（`h264_nvenc`）而不是 `libx264`，目标码率相同。机器上的 FFmpeg 与 GPU **不会被探测**，命令也不会假装回退。 |

### 56.2 内置规格 / The seven specifications

| `presetId` | 平台 | 画布 | fps | 单次上传上限 | 视频码率 | 音频码率 | H.264 level |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `youtube_1080p60` | YouTube | 1920×1080 | 60 | 43200 s（12 h） | 12000 kbps | 384 kbps | 4.2 |
| `youtube_4k60` | YouTube | 3840×2160 | 60 | 43200 s（12 h） | 45000 kbps | 384 kbps | 5.2 |
| `bilibili_1080p60` | Bilibili | 1920×1080 | 60 | 14400 s（4 h） | 12000 kbps | 320 kbps | 4.2 |
| `douyin_tiktok_vertical` | Douyin, TikTok | 1080×1920 | 30 | 600 s（10 min） | 6000 kbps | 192 kbps | 4.1 |
| `xiaohongshu_vertical` | Xiaohongshu | 1080×1920 | 30 | 300 s（5 min） | 6000 kbps | 192 kbps | 4.1 |
| `instagram_reels_vertical` | Instagram | 1080×1920 | 30 | 180 s（3 min） | 8000 kbps | 192 kbps | 4.1 |
| `wechat_channels_vertical` | WeChat Channels | 1080×1920 | 30 | 1800 s（30 min） | 6000 kbps | 192 kbps | 4.1 |

### 56.3 三个操作的最小调用 / Minimal calls

```json
{ "tool": "editor_social_export_preset", "arguments": { "operation": "list" } }
```

```json
{
  "tool": "editor_social_export_preset",
  "arguments": {
    "operation": "audit",
    "presetId": "douyin_tiktok_vertical",
    "projectPath": "D:\\Projects\\Ep01.comp"
  }
}
```

```json
{
  "tool": "editor_social_export_preset",
  "arguments": {
    "operation": "ffmpeg_args",
    "presetId": "youtube_1080p60",
    "input": "D:\\render\\frame%06d.png",
    "audioPath": "D:\\render\\mix.wav",
    "outputPath": "D:\\render\\Ep01_youtube1080p60.mp4"
  }
}
```

### 56.4 `ffmpeg_args` 的确切形状 / The exact argument vector

不带音轨时是 **31** 个参数，顺序固定：

```text
-hide_banner -y -nostdin -i <input>
-map 0:v:0
-vf scale=<W>:<H>:force_original_aspect_ratio=decrease,pad=<W>:<H>:(ow-iw)/2:(oh-ih)/2:color=black,setsar=1,fps=<FPS>
-c:v libx264 -preset slow -b:v <VBR>k -maxrate <VBR*1.5>k -bufsize <VBR*2>k -g <FPS*2>
-profile:v high -level <H264Level> -pix_fmt yuv420p
-an
-movflags +faststart
<outputPath>
```

带 `audioPath` 时多出 `-i <audio>`、`-map 1:a:0`、`-c:a aac -b:a <ABR>k -ar 48000 -ac 2`，`-an` 消失，
`-shortest` 出现在 `-movflags +faststart` 之后（画面与声音取短的那条）。`preferHardwareEncoder:true` 时编码器
换成 `h264_nvenc`、`-preset p6`，并多一个 `-rc vbr`，其余数字不变。

> 滤镜先**缩小到刚好装进**画布再用黑色补齐（`pad` 而不是 `crop`）：生成的命令**绝不**替人裁画，
> 重构图是 `audit` 该建议的事。`setsar=1` 保证像素长宽比为方。

### 56.5 返回字段 / Reply

三套回执都带 `tool`、`operation`、`note`，其余按操作不同：

- **`list`**：`presetCount`、`presetIds[]`、`presets[]`（每项是 56.6 的 `preset` 结构）。
- **`audit`**：`projectPath`（`Path.GetFullPath` 之后的绝对路径）、`preset{…}`、
  `project{width, height, aspectRatio, framesPerSecond, durationSeconds}`（无时间线时后两项为 `null`，
  `durationSeconds` 保留 3 位小数）、`isCompliant`、`errorCount`、`warningCount`、
  `issues[{area, severity, blocking, message, recommendation}]`（`area` 是 `resolution`/`aspectRatio`/
  `frameRate`/`duration`/`timeline`；`severity` 是 `error`/`warning`；`blocking` 与 `error` 同义）、
  `recommendations[]`（去重后的修法）、`summary`。
- **`ffmpeg_args`**：`presetId`、`preset{…}`、`encoder`（`libx264` 或 `h264_nvenc`）、`preferHardwareEncoder`、
  `audioMuxed`、`argumentCount`、`args[]`（可直接执行的字符串数组）。

`preset{…}` 结构（三处共用，来自 `SocialPresetFacts`）：`id`、`name`、`platform`、`width`、`height`、
`aspectRatio`、`framesPerSecond`、`maxDurationSeconds`、`maxDurationMinutes`（保留 2 位）、`videoBitrateKbps`、
`audioBitrateKbps`、`h264Level`、`isVertical`、`notes`。

### 56.6 拒绝条件 / Refusals

- `operation` 缺失或不是三选一（`-32602`）。
- `audit` 缺 `projectPath`，或它指向的目录没有 `manifest.json`。
- `presetId` 不是 7 个内置 id 之一（库抛 `KeyNotFoundException`，工具层**改写**成 `ArgumentException`，所以
  客户端看到的是 `-32602` 而不是内部错误）。
- `ffmpeg_args` 缺 `input`（或 `inputPatternOrPipe`）、缺 `outputPath`；`outputPath` 不是绝对路径或不以
  `.mp4` 结尾；`audioPath` 给了但不是绝对路径。
- `preferHardwareEncoder` 不是布尔值；包读不出来（`ProjectFormatException`）。

### 56.7 典型组合 / Typical combinations

- **交付前三连**：`editor_social_export_preset audit` 看 `isCompliant` →（不合规）`editor_reframe_aspect_ratio`
  改画布 → 再 `audit` → `ffmpeg_args` 取命令交给外部渲染。
- **竖屏短链**：`editor_smart_caption` 上安全区字幕 → `editor_social_export_preset audit presetId:
  douyin_tiktok_vertical` → `editor_chapter_markers` 出时间戳 → `editor_thumbnail_poster` 出竖版封面。
- **码率对齐**：`editor_export_video_hq` 出母版 → `editor_social_export_preset ffmpeg_args` 用平台推荐码率
  转一份交付版（母版本身不动）。
- **规格速查**：只要一张平台参数表时只调 `list`，一个字节都不写，`idempotentHint=true` 可放心重复。

---

## §57 `editor_keyframe_tools` — 关键帧批处理 / Keyframe batch cleanup

**中文速查.** 在保存好的 `.comp` 上对**一个图层**的关键帧做 AE 级别的批量整理与重定时，一次只做一件事：
`simplify`（Ramer–Douglas–Peucker 清理：每个属性都保留首尾键与所有**阶梯/保持**键，其余键若被邻键直线覆盖到
`tolerance` 以内就删掉——`tolerance` 的单位是**属性自己的单位**，位置/透视是像素、旋转是度、缩放/不透明度是
比例，所以默认 `0.5` 是半像素或半度，**不是半帧**）；`quantize`（把每颗键吸到 `gridStepFrames` 宽、被
`offsetFrames` 移相的网格线上——24 fps 下 12 帧是半秒，120 bpm 的拍也是 12 帧）；`reverse`（把
`startFrame`–`endFrame` 窗口里的键围绕窗口中心镜像，值随键走、窗口外的帧不动、同一窗口反两次精确还原）；
`stretch`（每颗键移到 `anchorFrame + round((frame − anchorFrame) × timeScale)`：锚点上的姿势不动，2 是慢动作、
0.5 是快动作）。四者**只改帧号**：值、插值、片段窗口、媒体设置、蒙版、混合模式与其它图层一个都不动，时间线的
时长与帧率也不变；落在同一帧上的键**合并并保留后出现的那颗**，所以结果永远通过校验。

**English.** Batch-clean and retime one layer's keyframes on a saved package: simplify redundant keys, quantize to a
beat grid, reverse a segment in time, or stretch the whole timing — frame numbers only, validated and digest-guarded.

| 项 | 值 |
| --- | --- |
| 路由 | 服务进程内读包 → `KeyframeCleanupAndQuantizeLibrary` → `ProjectValidator.Validate` → `ProjectStore.SaveAsync`（摘要守卫）；**不需要运行编辑器** |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、**`destructiveHint=false`**、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `projectPath`、`layerId`、`operation` |
| 类位置 | `EditorTools.KeyframeTools.cs` 的 `public static partial class EditorTools` |
| 入口 | `KeyframeTools()`、`KeyframeToolsName`（**注意没有 `ToolName` 后缀**）、`CallKeyframeToolsAsync(arguments)` |

> `destructiveHint=false` 是这一族里少见的一个：按库的语义它不删内容、只挪帧号，所以客户端不该把它当成
> "会毁工程"的操作拦下来。但 `save:true` 仍然会重写 `manifest.json`，因此它不是纯只读。

### 57.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `projectPath` | string | **是** | — | 含 `manifest.json` 的绝对 `.comp` 目录 | 要读写的工程包。 |
| `layerId` | string | **是** | — | 工程内图层 UUID | 要批处理的图层。没有动画轨就拒（提示先 `editor_timeline operation=keyframe`）。 |
| `operation` | string enum | **是** | — | `simplify` \| `quantize` \| `reverse` \| `stretch` | 一次只做一件事。**区分大小写**。 |
| `tolerance` | number | 否 | **0.5** | **≥ 0**（无上限，非有限值被拒） | 仅 `simplify`：被删键允许引入的最大值误差，单位是属性自己的单位。`0` 只删正好落在弦上的键。 |
| `gridStepFrames` | integer | 条件 | — | **1 – 216000** | 仅 `quantize` 必填：网格宽度（帧）。 |
| `offsetFrames` | integer | 否 | **0** | 任意整数 | 仅 `quantize`：网格相位。网格线落在 `offsetFrames + n × gridStepFrames`。 |
| `startFrame` | integer | 条件 | — | **≥ 0** | 仅 `reverse` 必填：镜像窗口首帧（**含**）。 |
| `endFrame` | integer | 条件 | — | **≥ 1** | 仅 `reverse` 必填：镜像窗口末帧（**含**），必须严格晚于 `startFrame`。 |
| `timeScale` | number | 条件 | 运行期 **1**（schema 无 `default`） | **0.125 – 8.0** | 仅 `stretch` 必填：每颗键到 `anchorFrame` 的距离乘数。`> 1` 拉伸（慢动作），`< 1` 压缩（快动作），`1` 不变。 |
| `anchorFrame` | integer | 否 | **0** | **≥ 0** | 仅 `stretch`：姿势不动的那一帧。 |
| `save` | boolean | 否 | **`true`** | — | `false` = 算出来并校验，但**不写盘**。 |

> `startFrame`/`endFrame`/`gridStepFrames`/`timeScale` 在 schema 里**都不是** `required`：它们由 `operation`
> 决定谁是必需的，缺了在运行期拒（见 57.7）。

### 57.2 `simplify`：删掉多余的键

```json
{
  "tool": "editor_keyframe_tools",
  "arguments": {
    "projectPath": "D:\\Projects\\Ep01.comp",
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "operation": "simplify",
    "tolerance": 0.5
  }
}
```

典型场景是跟踪器或表达式烘焙留下的"每帧一颗键"：直线上多出来的键全部消失，阶梯（hold）键一颗都不动。

### 57.3 `quantize`：卡到节拍网格

```json
{
  "tool": "editor_keyframe_tools",
  "arguments": {
    "projectPath": "D:\\Projects\\Ep01.comp",
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "operation": "quantize",
    "gridStepFrames": 12,
    "offsetFrames": 0
  }
}
```

### 57.4 `reverse`：让一段动画倒放

```json
{
  "tool": "editor_keyframe_tools",
  "arguments": {
    "projectPath": "D:\\Projects\\Ep01.comp",
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "operation": "reverse",
    "startFrame": 48,
    "endFrame": 96
  }
}
```

### 57.5 `stretch`：整体变速

```json
{
  "tool": "editor_keyframe_tools",
  "arguments": {
    "projectPath": "D:\\Projects\\Ep01.comp",
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "operation": "stretch",
    "timeScale": 1.8,
    "anchorFrame": 48
  }
}
```

### 57.6 返回字段 / Reply

`tool`、`operation`、`projectPath`、`layerId`、`layerName`、`parameters{…}`（只回显这个操作**真正读过**的参数：
`simplify`→`{tolerance}`、`quantize`→`{gridStepFrames, offsetFrames}`、`reverse`→`{startFrame, endFrame}`、
`stretch`→`{timeScale, anchorFrame}`）、`changed`、`keyframes{before, after, removed, moved}`、
`properties{<属性名>: {keyframes, firstFrame, lastFrame, frames?}}`、`timeline{durationFrames, framesPerSecond,
tracks}`、`saved`、`note`。

`properties` 的键是库的 camelCase 属性名（`AnimationExpressionLibrary.Name`），`frames[]` **只在**
键数 ≤ **64** 时出现，超过就只给首帧/末帧与计数（4 万颗键的轨不会把回执撑爆）。回执里的帧号是**时间线帧**：
媒体轨自己的键存在源时间上，工具会减掉 `ContentOffsetFrames − InFrame` 的偏移，所以两端能和请求的
`startFrame`/`endFrame` 直接对照。

`changed:false` 时不会新增历史步骤，`note` 写明"键已经满足请求"；`saved:true` 时若真写了盘，`note` 会提醒
"重开工程才能看到新键"（编辑器里若开着未保存的改动，以编辑器为准）。

### 57.7 拒绝条件 / Refusals

- `projectPath` 缺失或不是工程目录；`layerId` 缺失或不是 UUID；工程里没有该图层；`operation` 不是四选一。
- `simplify` 的 `tolerance` 非有限或 **< 0**（单位是属性值不是帧，`0` 合法）。
- `quantize` 的 `gridStepFrames` 不在 **1–216000**。
- `reverse` 窗口起点 < 0、终点不晚于起点，或两端超出该轨能容纳的帧范围（无内容偏移的轨是
  `0 – durationFrames−1`，媒体轨是格式上限 216000）。
- `stretch` 的 `timeScale` 不在 **0.125–8.0**、`anchorFrame` < 0，或按该倍率会有键落到时间线外（提示
  加长时间线或用更小的倍率）。
- 工程没有时间线 / 该图层没有动画轨 / 图层被锁了位置编辑（键何时触发属于位置锁的范围）。
- `save` 不是布尔值；包读不出来或结果无效（`ProjectFormatException`）；盘上包已变（`-32000` 冲突）。

### 57.8 典型组合 / Typical combinations

- **动效清理链**：`editor_apply_expression` 烘出逐帧键 → `editor_keyframe_tools simplify tolerance:0.5` →
  文件瘦一圈而画面不变。
- **卡点**：`editor_motion_curve` 出物理曲线 → `editor_keyframe_tools quantize gridStepFrames:12` 落到节拍上 →
  `editor_scene_transition zoom_punch` 在网格线上接镜头。
- **倒放彩蛋**：`editor_keyframe_tools reverse` 一段 → `editor_retime_timeline speed` 配合整体 1.5× →
  `editor_export_video_hq`。
- **慢镜头**：`editor_keyframe_tools stretch timeScale:2` → 时间线若不够就 `editor_timeline operation=settings`
  加长 → 再跑一次 `stretch`。

---

## §58 `editor_layer_align` — 图层对齐、分布与网格 / Align, distribute, and grid

**中文速查.** 一次调用整理 1–256 个图层（或分组）的**摆放**，不碰像素、不裁切、不重采样：
`align`（把每个选中的分支对齐到**画布**边缘（`relativeToCanvas:true`，按 `marginPx` 内缩）或对齐到**选择框**
（`false`，此时极值不动、越界的那个动）：`left`/`center-x`/`right`/`top`/`center-y`/`bottom`/`center`）；
`distribute`（沿选定轴按中心排序，首尾**原地不动**，中间的中心写成两者之间的等距——3 个以上才能做）；
`grid`（按调用顺序、从左到右从上到下铺进 `columns` 列的矩阵，格子之间有 `gutterPx`，整个矩阵从画布四边内缩
`paddingPx`；`scaleToFitCells` 为真时每个分支**等比**缩放到自己的格子能装下，为假时只居中不改尺寸）。
所有测量都用**观看者看到的旋转后边界**，所以旋转过的图层按可见边缘对齐；选中的分组整体作为一个分支移动并带上
它的子树；链接蒙版跟随、独立蒙版留在文档空间。一次调用 = 一步 Undo。

**English.** Align 1–256 layers against the canvas or the selection box, equalize their centers on one axis, or lay them
out in an N-column grid — measured on rotated visible bounds, in one undoable step, without touching pixels.

| 项 | 值 |
| --- | --- |
| 路由 | **内存文档**（`CallLayerAlignAsync(EditorDocument, JsonObject)`）——不读盘不写盘，宿主 load → 校验 → 摘要守卫原子保存 |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、**`destructiveHint=false`**、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `operation`、`layerIds` |
| 类位置 | `EditorTools.LayerAlign.cs` 的 `public static partial class EditorTools` |
| 入口 | `LayerAlignTools()`、`IsLayerAlignTool(name)`、`CallLayerAlignAsync(document, arguments)` |

> 回执里**没有** `projectPath` 也**没有** `saved`（与 §53 的 `editor_chroma_key` 不同）：它只改内存文档，
> 写盘是宿主的责任。要保留这次排版，宿主必须走完整的校验 + 保存流程。

### 58.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `operation` | string enum | **是** | — | `align` \| `distribute` \| `grid` | 一次只做一件事。**区分大小写**。 |
| `layerIds` | array\<string\> | **是** | — | **1–256** 个不重复的图层 UUID | 分组算一个分支并带上子树；同时给了祖先与后代只算一次。`grid` 按这个顺序从左到右、从上到下铺。 |
| `alignment` | string enum | 条件 | — | `left` \| `center-x` \| `right` \| `top` \| `center-y` \| `bottom` \| `center` | 仅 `align` 必填。解析时忽略大小写、空格与标点（`centerx`、`center_x` 同样读得懂）。 |
| `relativeToCanvas` | boolean | 否 | **`true`** | — | 仅 `align`：`true` 对画布边缘，`false` 对选择框的合并边界（极值不动）。 |
| `marginPx` | number | 否 | **0** | 有限、**≥ 0**、且小于对应画布边长 | 仅 `align`：`left`/`right`/`top`/`bottom` 的内缩量（文档像素）。居中对齐与选择框对齐**忽略**它。 |
| `horizontal` | boolean | 否 | **`true`** | — | 仅 `distribute`：`true` 沿 x 等距中心，`false` 沿 y。 |
| `columns` | integer | 条件 | — | **1 – 256** | 仅 `grid` 必填。列数可以大于分支数，此时单行从左填。 |
| `paddingPx` | number | 否 | **32** | 有限、≥ 0，且要能留下有效格子 | 仅 `grid`：矩阵相对画布四边的内缩。 |
| `gutterPx` | number | 否 | **16** | 有限、≥ 0，且要能留下有效格子 | 仅 `grid`：相邻格子两个方向上的间距。 |
| `scaleToFitCells` | boolean | 否 | **`true`** | — | 仅 `grid`：`true` 等比缩放让分支（含旋转后的可见边界）装进格子；`false` 保留原尺寸只居中。 |

### 58.2 `align`：贴边或互相看齐

```json
{
  "tool": "editor_layer_align",
  "arguments": {
    "operation": "align",
    "layerIds": [
      "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
      "9A2B7C10-4D3E-4A55-8B21-7C0D9E1F2A34"
    ],
    "alignment": "center-x",
    "relativeToCanvas": true
  }
}
```

### 58.3 `distribute`：等距中心

```json
{
  "tool": "editor_layer_align",
  "arguments": {
    "operation": "distribute",
    "layerIds": [
      "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
      "9A2B7C10-4D3E-4A55-8B21-7C0D9E1F2A34",
      "3C4D5E6F-7A8B-4C9D-8E0F-1A2B3C4D5E6F"
    ],
    "horizontal": false
  }
}
```

### 58.4 `grid`：铺成 N 列矩阵

```json
{
  "tool": "editor_layer_align",
  "arguments": {
    "operation": "grid",
    "layerIds": [
      "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
      "9A2B7C10-4D3E-4A55-8B21-7C0D9E1F2A34",
      "3C4D5E6F-7A8B-4C9D-8E0F-1A2B3C4D5E6F",
      "4D5E6F70-8B9C-4DAE-9F10-2B3C4D5E6F70"
    ],
    "columns": 2,
    "paddingPx": 48,
    "gutterPx": 24,
    "scaleToFitCells": true
  }
}
```

### 58.5 返回字段 / Reply

`tool`、`operation`，加上**这个操作自己的回显**：

- `align`：`alignment`、`relativeToCanvas`、`marginPx`；
- `distribute`：`horizontal`、`axis`（`"x"` 或 `"y"`）；
- `grid`：`columns`、`rows`（`ceil(branches / columns)`）、`paddingPx`、`gutterPx`、`scaleToFitCells`。

三个操作都再带 `layerCount`（请求里的 id 数）、`branchCount`（去重子树后的顶层分支数）、
`movedLayerCount`（变换**真的变了**的图层数，按 `Origin/Size/Rotation/FlipX/FlipY/Sampling` 快照比对）、
`layerIds[]`（规范化后的 UUID）与 `note`。`movedLayerCount` 是判断"这次调用到底动了没有"的最快依据。

### 58.6 拒绝条件 / Refusals

- `operation` 缺失或不是三选一；`layerIds` 缺失、不是数组、条目数不在 1–256、任一条不是 UUID、工程里没有该
  图层、或同一个 id 出现两次。
- `align` 缺 `alignment` 或名字不认识；`marginPx` 非有限、为负或大于画布边长；对齐后坐标越出支持范围。
- `distribute` 的**有效分支少于 3 个**（回执会回显实际数字）。
- `grid` 缺 `columns`，或 `columns` 不在 1–256；`paddingPx`/`gutterPx` 非有限、为负，或算下来有格子小于
  **1 像素**；分支被锁了位置编辑。
- 任何操作的最终摆放越出支持坐标范围（`−1000000 … 1000000` 量级）。

> `columns` 用的是**严格整数**读取器：`3.0` 会被拒（提示 `'columns' must be an integer.`）。这一族的其它
> 数字读取器（`marginPx`/`paddingPx`/`gutterPx`）也只收有限数。

### 58.7 典型组合 / Typical combinations

- **海报排版**：`editor_layer_import` 依次导入素材 → `editor_layer_align grid columns:3` → `editor_text` 压
  标题 → `editor_layer_align align:center-x marginPx:64`。
- **接触表版式**：`editor_export_contact_sheet` 之前先用 `editor_layer_align grid` 把缩略图摆成网格，
  再统一 `editor_layer_opacity`。
- **标题叠加**：`editor_smart_caption` 生成字幕层 → `editor_layer_align align:bottom relativeToCanvas:true
  marginPx:96` 放到安全区内 → `editor_layer_transform` 微调。
- **封面**：`editor_thumbnail_poster` 出版式后，用 `editor_layer_align distribute` 把角标与标题等距开。

---

## §59 `editor_audio_waveform` — 波形包络与静音检测 / Waveform analysis

**中文速查.** 只读地测一个本地 `.wav`，一次回答"时间线画它需要什么"和"剪它需要什么"：`envelope` 把整条声音
**划分**成 `bucketCount` 列（不是抽样），回每列的 `min`/`max`/`rms`——因为帧是被**分割**的，每一帧正好落进一列，
一列的峰值就是它覆盖的那段声音的峰值，两个探测点之间的瞬态因此不会从图上消失；`detect_silence` 回所有"每一帧的
**每个**通道都不超过 `thresholdDbfs` 且持续至少 `minSilenceSeconds`"的区间——一份可直接跳剪的停顿清单，每段给出
精确的秒与被投射到 `fps` 上的帧（末端**不含**，与片段的半开区间一致），文件**头部与尾部的静音也算**，所以第一个字
之前的停顿与最后一个字之后的停顿都能剪；`loudness` 回峰值、RMS 与峰均比（`dynamicRangeDb`，即 crest factor），
外加是否有采样触顶。三种操作都顺带回 `sampleRate`、`channels`、`frames`、`durationSeconds`，所以一次调用既知道
"长什么样"也知道"有多热"。**什么都不上传、什么都不写**，同一个文件永远给同一组数字。

**English.** Measure one local WAV and report an exact N-column peak/RMS envelope, the silent spans a jump cut can
remove, and the peak/RMS/crest figures — read only, deterministic, no editor process.

| 项 | 值 |
| --- | --- |
| 路由 | 服务进程内读一个本地 `.wav`——**不读工程包、不写任何文件**，不需要运行编辑器 |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | **`readOnlyHint=true`**、`destructiveHint=false`、**`idempotentHint=true`**、`openWorldHint=false` |
| 必填 | `wavPath` |
| 类位置 | `EditorTools.AudioWaveform.cs` 的 `public static partial class EditorTools` |
| 入口 | `AudioWaveformTools()`、`IsAudioWaveformTool(name)`、`CallAudioWaveformAsync(arguments)` |

### 59.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `operation` | string enum | 否 | **`envelope`** | `envelope` \| `detect_silence` \| `loudness` | 要做哪一种测量。**大小写不敏感**（先 `Trim()` 再 `ToLowerInvariant()`）。 |
| `wavPath` | string | **是** | — | PCM 或 IEEE-float，单/双声道，**8–192 kHz** | 源 `.wav`。**只读**，文件永不被修改。 |
| `bucketCount` | integer | 否 | **400** | **1 – 20000** | 仅 `envelope`：要回多少列。帧数少于列数时改成**每帧一列**，回执的 `bucketCount` 是实际返回的列数。 |
| `fps` | number | 否 | **60** | **1 – 240** | 仅 `detect_silence`：`startFrame`/`endFrame` 属于哪条时间线。每个边缘投射到**最近**的帧，所以剪辑落在离真实边缘最近的那一帧而不是向外漂。秒永远是权威。 |
| `thresholdDbfs` | number | 否 | **−40** | **−120 – 0** | 仅 `detect_silence`：一帧要不高于多少 dBFS 才算静音。比较是**含**边界的，且一帧按它**最响**的通道判定。 |
| `minSilenceSeconds` | number | 否 | **0.35** | **0 – 600** | 仅 `detect_silence`：最短停顿。`0.35` 是一拍；调小能抓到呼吸，调大只留换机位之间的空。 |

### 59.2 `envelope`：画波形

```json
{
  "tool": "editor_audio_waveform",
  "arguments": {
    "operation": "envelope",
    "wavPath": "D:\\Projects\\Ep01\\audio\\mix.wav",
    "bucketCount": 800
  }
}
```

### 59.3 `detect_silence`：跳剪清单

```json
{
  "tool": "editor_audio_waveform",
  "arguments": {
    "operation": "detect_silence",
    "wavPath": "D:\\Projects\\Ep01\\audio\\voice.wav",
    "fps": 24,
    "thresholdDbfs": -45,
    "minSilenceSeconds": 0.25
  }
}
```

### 59.4 `loudness`：电平和峰均比

```json
{
  "tool": "editor_audio_waveform",
  "arguments": {
    "operation": "loudness",
    "wavPath": "D:\\Projects\\Ep01\\audio\\mix.wav"
  }
}
```

### 59.5 返回字段 / Reply

三套回执都带 `tool`、`operation`、`wavPath`（`Path.GetFullPath`）、`sampleRate`、`channels`、`frames`、
`durationSeconds`（4 位小数）、`note`，其余按操作不同：

- **`envelope`**：`bucketCount`（实际列数）、`bucketsPerSecond`（4 位）、`peakDbfs`、`rmsDbfs`、
  `dynamicRangeDb`（2 位）、`hasClipping`、`buckets[{min, max, rms}]`（线性 −1…1，5 位小数）。
- **`detect_silence`**：`thresholdDbfs`、`fps`、`minSilenceSeconds`（回显实际生效值）、`silenceCount`、
  `silenceSeconds`、`silenceFrames`、`activeRatio`（`1 − 静音秒 / 总秒`，夹在 0–1）、`peakDbfs`、`rmsDbfs`、
  `hasClipping`、`intervals[{startSeconds, endSeconds, startFrame, endFrame, durationSeconds, durationFrames}]`
  （秒 6 位小数；`endSeconds`/`endFrame` **不含**，剪 `[startFrame, endFrame)` 正好删掉这段）。
- **`loudness`**：`peak`（线性，6 位）、`peakDbfs`、`rms`、`rmsDbfs`、`dynamicRangeDb`、`hasClipping`、
  `clippedSampleCount`。

### 59.6 拒绝条件 / Refusals

- `wavPath` 缺失或为空；`operation` 不是三选一。
- 文件不是可解析的 WAV（库抛 `InvalidDataException`，工具层**改写**成 `ArgumentException` → `-32602`，所以
  "路径写错"和"文件坏了"都落在同一个参数错误桶里）。
- WAV 布局不被接受（声道数、位深、编解码不在支持范围内）；采样率超出 8–192 kHz。
- 参数类型不对：`bucketCount` 不是整数；`fps`/`thresholdDbfs`/`minSilenceSeconds` 不是数字。

> 注意：schema 里的 `minimum`/`maximum` **不是**全部拒绝边界。`bucketCount` 的 1–20000 与 `fps` 的 1–240 由库层
> 校验；`thresholdDbfs` 与 `minSilenceSeconds` 越界同样是库层拒绝，工具层只做类型与默认值处理。

### 59.7 典型组合 / Typical combinations

- **音频可视化**：`editor_audio_waveform envelope bucketCount:400` 的列就是
  `editor_audio_visualizer` 画柱子的同一份数据来源（后者自己再解一次码，不需要你转手）。
- **跳剪**：`editor_audio_waveform detect_silence` 得到段 → 用 `editor_media split` 或
  `editor_timeline clip` 按 `startFrame`/`endFrame` 切 → `editor_mix_audio_tracks` 收尾。
- **配乐落点**：`editor_audio_waveform loudness` 看 `dynamicRangeDb`——接近 6 dB 是压过的混音，14 dB 以上是
  人声在峰值处——再决定 `editor_mix_audio_tracks` 的闪避量。
- **整体交付**：`editor_audio_ducking normalize` → `editor_audio_waveform loudness` 复核 → 
  `editor_social_export_preset ffmpeg_args`（带 `audioPath`）出交付版。

---

## §60 `editor_layer_proxy` — 大图层的离线代理 / Layer proxies

**中文速查.** 把"满是 4K/8K 素材、动画和导出都很慢"的工程变成能流畅预演的工程，而**画面上一根线都不动**。
`audit` 只测量：超过阈值的每个栅格图层现在占多少解码字节、缩小后剩多少、一次代理总共能省多少（**不改任何东西**）；
`generate` 代理一个图层；`generate_large` 一次代理所有超过阈值的图层——两者都**整次调用只发布一步 Undo**，一次
撤销就把这次换掉的每一张栅格放回去。`scaleFactor`（默认 0.5）是保留下来的宽高比例，按四舍五入（远离零）计算，且
不低于 `minDimensionPx`（默认 64）、不超过栅格自身尺寸，所以已经很小的一层会被**拒绝**而不是再压一次。代理是
源像素的**精确面积平均**，4K 降到 25% 是干净的缩小而不是锯齿，像素保持**预乘**，透明边缘因此保住它的覆盖率、
不会沾上一圈黑边。画布上什么都不动：图层保留 id、名称、摆放框、蒙版、特效与关键帧，仍覆盖同一个矩形，回执里的
`canvasScaleFactor` 告诉你**一个代理像素现在覆盖多少文档像素**（50% 代理是 2）。格式把每层的栅格钉在
`<图层 UUID>.png` 上，所以代理是**替换**那个资产，下一次保存按同名写出更小的 PNG——**本工具自己从不保存**。

**English.** Measure, then replace, large raster layers with exact area-averaged editing proxies in one undo step per
call, leaving every placement box untouched so nothing moves on the canvas.

| 项 | 值 |
| --- | --- |
| 路由 | **内存文档**（`CallLayerProxyAsync(EditorDocument, JsonObject)`）——不读盘不写盘，宿主按 `applied` 决定是否保存 |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、**`destructiveHint=true`**、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `operation` |
| 类位置 | `EditorTools.LayerProxy.cs` 的 `public static partial class EditorTools` |
| 入口 | `LayerProxyTools()`、`IsLayerProxyTool(name)`、`CallLayerProxyAsync(document, arguments)` |

> `audit` 是**纯只读**，但整个工具带 `destructiveHint=true`：客户端若按注解一刀切，会把安全的测量动作也拦掉。
> 判断"到底动没动"要看回执的 `applied`。

### 60.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `operation` | string enum | **是** | — | `audit` \| `generate` \| `generate_large` | `audit` 只测量；`generate` 代理 `layerId` 指定的一个图层；`generate_large` 代理所有超过阈值的图层。 |
| `layerId` | string | 条件 | — | 工程内栅格图层 UUID | 仅 `generate` 必填。 |
| `scaleFactor` | number | 否 | **0.5** | 有限、**> 0 且 < 1** | 代理保留下来的宽高比例。库层校验，越界抛 `ArgumentOutOfRangeException`（→ `-32602`）。 |
| `minDimensionPx` | integer | 否 | **64** | **1 – 30000**（`Limits.MaxSide`） | 仅 `generate`：代理最短边不得低于它。**`audit` 与 `generate_large` 不读它**，内部固定用 64。 |
| `widthThresholdPx` | integer | 否 | **1920** | 整数 | `audit`/`generate_large`：一个栅格的**最长边**要超过它才被测量/代理。 |

### 60.2 `audit`：先算账

```json
{
  "tool": "editor_layer_proxy",
  "arguments": { "operation": "audit", "widthThresholdPx": 1920, "scaleFactor": 0.5 }
}
```

读 `candidateCount`、`eligibleCount`、`potentialSavingsBytes` 与 `clean`：`clean:true` 表示"没有可代理的了"
（没有超阈值图层，或每个都会落到像素地板以下）。

### 60.3 `generate`：代理一个图层

```json
{
  "tool": "editor_layer_proxy",
  "arguments": {
    "operation": "generate",
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "scaleFactor": 0.25,
    "minDimensionPx": 64
  }
}
```

### 60.4 `generate_large`：一次代理所有大图

```json
{
  "tool": "editor_layer_proxy",
  "arguments": { "operation": "generate_large", "widthThresholdPx": 1280, "scaleFactor": 0.5 }
}
```

### 60.5 返回字段 / Reply

- **`audit`**：`tool`、`operation`、`summary`、`note`，加上测量块
  `widthThresholdPx`、`scaleFactor`、`candidateCount`、`eligibleCount`、`sourceBytes`、`proxyBytes`、
  `potentialSavingsBytes`、`clean`、`candidates[]`。
- **`generate`**：`tool`、`operation`、`applied`、`layerId`、`layerName`、`readiness`、`sourceWidth`、
  `sourceHeight`、`proxyWidth`、`proxyHeight`、`sourceBytes`、`proxyBytes`、`savedBytes`、`savedShare`、
  `placementWidth`、`placementHeight`、`canvasScaleFactor`、`note`、`summary`、`after{…测量块}`。
- **`generate_large`**：`tool`、`operation`、`applied`、`widthThresholdPx`、`scaleFactor`、`layerCount`、
  `sourceBytes`、`proxyBytes`、`savedBytes`、`savedShare`、`layers[]`、`note`、`summary`、`after{…测量块}`。

`candidates[]` 的每项：`layerId`、`layerName`、`readiness`、`eligible`、`sourceWidth`、`sourceHeight`、
`proxyWidth`、`proxyHeight`、`sourceBytes`、`proxyBytes`、`savedBytes`、`rasterScaleFactor`、`reason`。
`readiness` 只有四个值：`eligible`（可代理）、`under-threshold`（不够大）、`at-the-floor`（会落到像素地板以下）、
`not-a-raster`（不是栅格）。`savedShare` 是 `savedBytes / sourceBytes`，源为 0 时回 0 而不是 NaN。

### 60.6 拒绝条件 / Refusals

- `operation` 缺失或不是三选一；`generate` 缺 `layerId` 或它不是 UUID。
- `scaleFactor` 非有限、`≤ 0` 或 `≥ 1`；`minDimensionPx` 不在 1–30000；`widthThresholdPx` 不是整数。
- 图层不能被代理：分组、调整层、可编辑文本、形状、网页场景、没有存栅格、锁定像素或透明度编辑、文档处于文本
  草稿，或文档已过期。
- 读取器是**严格**的：`minDimensionPx`/`widthThresholdPx` 只收 JSON 整数（`1920.0` 会被拒），
  `scaleFactor` 只收 JSON 数字。

> 拒绝**不抛错**：`generate`/`generate_large` 会回 `applied:false` 加一句 `note`，因为"这个文档没有大图层"
> 是一个答案而不是坏请求。真正的参数错误才抛。

### 60.7 典型组合 / Typical combinations

- **重工程提速**：`editor_layer_proxy audit` → `generate_large scaleFactor:0.5` → `editor_timeline preview`
  预演 → 交付前再导入原尺寸素材重出。
- **单层卡顿**：`editor_layer_proxy generate` 只压那一张 8K 背景 → `editor_layer_transform` 复核摆放没歪。
- **素材体检**：`editor_asset_cleanup audit` 看冗余 → `editor_layer_proxy audit` 看体积 → 两者都不写盘，可
  先出报告再决定。
- **批量渲染前**：`editor_layer_proxy generate_large` → `editor_batch_render` 跑整批 → 失败可整批重跑。

---

## §61 `editor_mask_morphology` — 蒙版羽化与形态学 / Alpha morphology

**中文速查.** 修**一个栅格图层的 alpha 边缘**——从"选出了蒙版"到"能合成"之间的那一步——并把结果写成该图层的
新资产，**一次 Undo**。只改覆盖率：每个像素的颜色还是它来时的颜色，所以主体永远不必为了修边被重画。五个操作：
`erode`（邻域取**最小** alpha，蒙版向内收 `radiusPx` 像素——这正是"抠掉的边缘留了一圈白边"的解药，因为白边就是
选择留下的半覆盖带，腐蚀把它切掉）、`dilate`（邻域取**最大** alpha，向外推，补掉主体里的针孔与缝）、
`feather`（同半径做盒式平均，把硬切摊成一条宽 `2 × radiusPx + 1`、以原边缘为中心的坡道，合成需要的软边）、
`choke`（把羽化打开的又收硬：覆盖率过 `lowCut`–`highCut` 之间的 smoothstep 重映射，低于低切判全透明、高于高切
判全不透明，蒙版同时向内收；**不收半径**）、`invert`（保留与抠掉互换，一张蒙版服务合成的两侧）。全部**边缘钳制**，
所以贴到画框的蒙版是从框边向内收而不是被溶掉，整幅不透明的画面在羽化下仍然整幅不透明。回执报告有多少像素变
全透明、多少落在羽化带、多少保持不透明、多少真的变了，所以"腐蚀把主体吃进去了"能在数字里看出来；什么都没动时
回 `changed:false` 且不新增历史步骤。

**English.** Feather or reshape one raster layer's alpha — erode, dilate, feather, choke, or invert — and publish the
result as that layer's new asset in one undoable step, with a pixel census in the reply.

| 项 | 值 |
| --- | --- |
| 路由 | **内存文档**（`CallMaskMorphologyAsync(EditorDocument, JsonObject, ICollection<string>?)`）——不读盘不写盘，宿主 load → 校验 → 摘要守卫原子保存 |
| 注册 | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 | `readOnlyHint=false`、**`destructiveHint=true`**、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `layerId`、`operation` |
| 类位置 | `EditorTools.MaskMorphology.cs` 的 `public static partial class EditorTools` |
| 入口 | `MaskMorphologyTools()`、`IsMaskMorphologyTool(name)`、`CallMaskMorphologyAsync(document, arguments, rewritten)`、`MaskMorphologyRequestedSave(arguments)` |

> 需要先用 `open_project` 打开工程。第三个参数 `rewrittenAssets` 的语义与 §55 的 `editor_color_match` 一样：
> 只有覆盖率真的变了才把该图层的 PNG 名加进去。`destructiveHint=true` 因为它替换像素。

### 61.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `layerId` | string | **是** | — | 工程内栅格图层 UUID | 要修 alpha 的图层。分组、调整层、可编辑文本、形状、网页场景都被拒（像素编辑会让它们不能再编辑）。 |
| `operation` | string enum | **是** | — | `erode` \| `dilate` \| `feather` \| `choke` \| `invert` | 五个操作之一。**同义词也收**（见下），且忽略大小写、空格与标点。 |
| `radiusPx` | integer | 否 | **2** | **0 – 100** | `erode`/`dilate`/`feather` 的邻域半径；`choke` 与 `invert` **忽略**它。`0` 是恒等。默认 2 正好清掉典型选择留下的白边而不吃进主体。 |
| `lowCut` | number | 否 | **0.2** | **0 – 1** | 仅 `choke`：覆盖率小于等于它判**全透明**。必须严格小于 `highCut`。 |
| `highCut` | number | 否 | **0.8** | **0 – 1** | 仅 `choke`：覆盖率大于等于它判**全不透明**。 |

`operation` 的同义词（都解析到那五个）：

| 同义词 | 解析到 |
| --- | --- |
| `erosion`、`shrink`、`contract` | `erode` |
| `dilation`、`grow`、`expand`、`spread` | `dilate` |
| `blur`、`soften`、`soft` | `feather` |
| `harden`、`sharpen` | `choke` |
| `inverse` | `invert` |

### 61.2 `erode` / `dilate`：去白边与补针孔

```json
{
  "tool": "editor_mask_morphology",
  "arguments": {
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "operation": "erode",
    "radiusPx": 2
  }
}
```

```json
{
  "tool": "editor_mask_morphology",
  "arguments": {
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "operation": "grow",
    "radiusPx": 3
  }
}
```

上例用同义词 `grow`，解析成 `dilate`。腐蚀吃过了头就用膨胀把它补回来——但膨胀也会把白边重新请回来，所以成对的
`erode → dilate` 只适合"补针孔"，不适合"去白边"。

### 61.3 `feather` / `choke`：做软边再收硬

```json
{
  "tool": "editor_mask_morphology",
  "arguments": {
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "operation": "feather",
    "radiusPx": 4
  }
}
```

```json
{
  "tool": "editor_mask_morphology",
  "arguments": {
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "operation": "choke",
    "lowCut": 0.15,
    "highCut": 0.65
  }
}
```

`radiusPx:4` 的羽化把硬切摊成 9 像素宽的坡道；`choke` 再把这条坡道压回去，只留 `0.15–0.65` 之间的一小段过渡。

### 61.4 `invert` 与干跑 / Invert and a dry run

```json
{
  "tool": "editor_mask_morphology",
  "arguments": { "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41", "operation": "invert" }
}
```

```json
{
  "tool": "editor_mask_morphology",
  "arguments": {
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "operation": "erode",
    "radiusPx": 6,
    "save": false
  }
}
```

读 `stats.partialShare`：干跑时先看清这条边有多宽，再决定 `radiusPx`。`radiusPx:6` 通常已经能让细笔画从画面上消失，
所以这个数字要看着计数加。

### 61.5 返回字段 / Reply

`tool`、`layerId`、`layerName`、`operation`（库的规范名，就算你写的是同义词也会回 `dilate`/`feather` 这类）、
`radiusPx`、`cuts`（**只有** `choke` 时是 `{low, high}`，其它操作是 `null`，以免回执暗示它起了作用）、
`surface{width, height}`（图层自己的像素网格，从不重采样）、`changed`、`stats{transparentPixels, partialPixels,
opaquePixels, changedPixels, totalPixels, transparentShare, partialShare}`、`saved`（`save` 的回显）、`note`。

`partialPixels` 是软边最终有多宽：羽化把它抬高、腐蚀把它压低、`choke` 把它推向 0。`changedPixels` 为 0 表示这次
修边没找到任何要动的东西，也**没有**新增历史步骤。

### 61.6 拒绝条件 / Refusals

- 没有打开的工程（先 `open_project`）；`layerId` 缺失或不是 UUID；工程里没有该图层。
- `operation` 缺失或五个（连同同义词）都认不出来。
- 图层不能被修：分组、调整层、可编辑文本、形状、网页场景、没有存像素、锁定像素或透明度编辑，或文档处于文本
  草稿——一律拒绝并**什么都不写**。
- `radiusPx` 不在 0–100（工具层把数字原样交给库，库抛 `ArgumentOutOfRangeException`，它也是
  `ArgumentException` 的子类，所以仍是 `-32602`）。
- `lowCut`/`highCut` 非有限或不在 0–1；`choke` 的 `lowCut` 不严格小于 `highCut`。
- `save` 不是布尔值。

### 61.7 典型组合 / Typical combinations

- **抠像后修边**：`editor_chroma_key` → `editor_mask_morphology erode radiusPx:2` 去白边 →
  `editor_mask_morphology feather radiusPx:1` 补一点点软边 → `editor_perspective_showcase` 或 `editor_batch_render`。
- **贴纸与徽章**：`editor_vector_badge` 生成形状 → `editor_mask_morphology dilate radiusPx:1` 补掉抗锯齿缝 →
  `editor_neon_stroke` 加外沿。
- **画中画**：`editor_split_screen pictureInPicture` → 对嵌入层 `editor_mask_morphology feather radiusPx:3` →
  `editor_layer_align align:center`。
- **审片前确认没吃进主体**：`save:false` 干跑读 `stats.transparentShare` 与 `stats.partialShare` → 确认后再
  真跑 → `editor_snapshot_diff capture_baseline` 留证。

---

---

> **第 25–27 波扫描说明 / Wave 25–27 scan note.** 这一版把第 25–27 波落地的 **10 个**新工具收进 §62–§71。
> 工单点名 8 个，其中 `editor_project_backup` 在开工扫描时**还不存在**、写稿期间才落地（16:30），已按实际
> 源码补成 §69；另有两个**不在工单名单里**的 `editor_audio_speed`（16:34）与 `editor_film_frame`（16:40），
> 也一并收成 §70、§71——本文的原则是"目录里有的都收"，不是"只收工单写过的"。复核方式：
> `Select-String -Path Windows\tools\Compositor.Mcp\*.cs -Pattern 'ToolName = "editor_'` 数一遍（§81.1 第 1 条）。
> 这十个文件的共同点：**全部尚未接入 `Program.cs`**（见 §2）。

## §62 `editor_subtitle_style` — 字幕皮肤 / Subtitle style presets

**中文速查.** 把一套内置字幕皮肤套到已保存 `.comp` 包的**全部文本层**（或 `targetLayerIds` 指定的子集）上，
**一次 Undo**。五个预设：`netflix-crisp`（平台白字 + 极轻投影）、`anime-gold`（金黄字 + 粗黑描边 + 硬投影）、
`tiktok-pop`（Impact 白字 + 厚墨边 + 高亮外发光）、`documentary-serif`（象牙衬线 + 传统软投影）、
`cyberpunk-neon`（电光青字 + 品红描边 + 霓虹外光）。`apply` 只改**样式**：字体、字号（= 皮肤的 `SizeFraction`
× 画布高度，四舍五入后夹到 **12–260 px**）、字距、填充色，`Leading` 归 Auto（存 0），并清掉逐字颜色 run 与逐字
字体 run；描边、投影、外发光写进该图层的 `effects`，皮肤没要求的种类会被**清空**，但美术自己加的颜色叠加、
内阴影、内发光原样保留。文案、对齐、文本框尺寸、时间线片段**一律不动**，所以同一套皮肤重复套用是 no-op。
`list` 不需要工程；给了 `projectPath` 就顺带列出会被改到的文本层，这是拿 layer id 最快的办法。

**English.** Apply one of five built-in subtitle skins to every text layer of a saved package, or to the named
subset, as one undoable step. Only style moves: the face, the type size (the skin's fraction of the canvas height,
rounded and clamped to 12–260 px), the tracking, the fill color, `Leading` back to Auto, and the per-letter color
and face runs are dropped; the preset's stroke, shadow and outer glow are written into the layer's effects, the
kinds the skin does not ask for are cleared, and an artist's color overlay, inner shadow or inner glow survives.
Copy, alignment, box size and timeline clips never change, so re-applying the same skin is a no-op.

| 项 | 值 |
| --- | --- |
| 路由 Route | `--` package（服务进程内；自己读包、自己原子写回） |
| 注册 Registered | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 Annotations | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 Required | `operation`；`apply` 另需 `projectPath` + `preset` |
| 类位置 | `EditorTools.SubtitleStyle.cs` 的 `public static partial class EditorTools` |
| 入口 | `SubtitleStyleTools()`、`IsSubtitleStyleTool(name)`、`CallSubtitleStyleAsync(arguments)` |
| 磁盘副作用 | `list` 只读；`apply` 原子写回（`save:false` 只校验不写） |

> `idempotentHint=false` 与"重复套用是 no-op"并不矛盾：注解说的是"别假设同一调用没有副作用"，而实现里
> 内容没变时 `updatedLayerCount=0`、`saved=false`，并且**不调用** `SaveAsync`（见 §62.6）。

### 62.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `operation` | string enum | 是（schema） | `list` | `list` \| `apply` | `list` 只回目录，可选附上工程的文本层；`apply` 改写 `projectPath` 指向的包。schema 把它列为必填，但读取端缺省按 `list` 处理（§81.3 第 52 条）。 |
| `projectPath` | string | `apply` 必填；`list` 可选 | — | 含 `manifest.json` 的绝对目录 | `apply` 缺它直接 `-32602`；`list` 给了它才回 `textLayers`。 |
| `preset` | string | `apply` 必填 | — | 5 个 id、短名或显示名 | 忽略大小写；下划线与空格都按连字符处理（§62.2）。 |
| `targetLayerIds` | string[] | 否 | 省略或空数组 = 全部文本层 | 图层 UUID 数组 | 不是文本层的 id **被忽略**（不报错）；元素不是 UUID 则整体拒绝。 |
| `save` | boolean | 否 | `true` | — | `false` = 套用 + 校验但不写盘。 |

### 62.2 五个皮肤的确切数值 / The five skins

数值来自 `SubtitleStylePresetLibrary.Presets`，颜色是 0–1 的 sRGB 通道。

| id（短名） | 显示名 | 分类 | 字体 `fontName` | `sizeFraction` | `tracking` | 填充 `fill` | 描边 `stroke`（宽度比例 / 颜色 / 不透明度） | 投影 `shadow`（角度° / 距离 / 模糊 / 颜色 / 不透明度） | 外发光 `glow`（尺寸比例 / 颜色 / 不透明度） |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `netflix-crisp`（`netflix`） | Netflix Crisp | Streaming | `Segoe UI` | 0.052 | 0.6 | (1, 1, 1) | — | 90 / 0.06 / 0.12 / (0, 0, 0) / 0.55 | — |
| `anime-gold`（`anime`） | Anime Gold | Anime | `Arial Black` | 0.060 | 1.2 | (1, 0.82, 0.13) | 0.10 / (0.05, 0.05, 0.06) / 1.0（外） | 90 / 0.04 / 0.02 / (0, 0, 0) / 0.75 | — |
| `tiktok-pop`（`tiktok`） | TikTok Pop | Social | `Impact` | 0.070 | 0.5 | (0.99, 0.99, 0.99) | 0.14 / (0.02, 0.02, 0.03) / 1.0（外） | — | 0.55 / (0.95, 0.98, 0.25) / 0.55 |
| `documentary-serif`（`documentary`） | Documentary Serif | Documentary | `Georgia` | 0.043 | 0.4 | (0.95, 0.93, 0.89) | 0.03 / (0.03, 0.03, 0.03) / 0.55（外） | 90 / 0.05 / 0.18 / (0, 0, 0) / 0.65 | — |
| `cyberpunk-neon`（`cyberpunk`） | Cyberpunk Neon | Cyberpunk | `Segoe UI Semibold` | 0.056 | 2.4 | (0.33, 0.95, 1.0) | 0.04 / (1, 0.18, 0.72) / 0.85（外） | 90 / 0.05 / 0.20 / (0, 0, 0) / 0.60 | 0.85 / (0.30, 0.92, 1.0) / 0.85 |

`sizeFraction` 乘的是**画布高度**：1080p 上 `0.052` → 56 px，`0.070` → 76 px；4K 上同比例翻倍。
描边/投影/发光的尺寸再乘一次**实际字号**，因此同一套皮肤在 720p 粗剪和 4K 母版上看起来一致。

### 62.3 `list`：先拿目录和图层 id / Catalogue first

```json
{ "tool": "editor_subtitle_style", "arguments": { "operation": "list" } }
```

```json
{
  "tool": "editor_subtitle_style",
  "arguments": {
    "operation": "list",
    "projectPath": "C:\\work\\mv\\mv.comp"
  }
}
```

第二种写法会在 `presets` 之外再回 `textLayerCount` 与 `textLayers[]`（每项 `layerId`、`name`、`isVisible`、
`content`（**截到 120 字符**）、`fontName`、`fontSize`、`hasEffects`）。工程没有文本层时 `note` 直接说
"an apply would change nothing"。

### 62.4 `apply`：套皮肤 / Restyle

```json
{
  "tool": "editor_subtitle_style",
  "arguments": {
    "operation": "apply",
    "projectPath": "C:\\work\\mv\\mv.comp",
    "preset": "netflix-crisp",
    "save": true
  }
}
```

只改两句台词：

```json
{
  "tool": "editor_subtitle_style",
  "arguments": {
    "operation": "apply",
    "projectPath": "C:\\work\\mv\\mv.comp",
    "preset": "cyberpunk",
    "targetLayerIds": ["6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41", "0B8E2D71-3A44-4F55-9C10-7D6E5B4A3C22"],
    "save": false
  }
}
```

`save:false` 是零副作用试跑：皮肤真的套上、manifest 真的校验，但一个字节都不写。想确认"这句台词会被改成
多大字"就看回执的 `fontSize`。

### 62.5 返回字段 / Reply

**`list`：** `tool`、`operation`、`presetCount`、`presets[]`（每项 `id`、`displayName`、`category`、
`description`、`skin{fontName, sizeFraction, tracking, fill{red,green,blue}, stroke|null, shadow|null, glow|null}`）；
给 `projectPath` 时另加 `projectPath`、`canvas{width,height}`、`textLayerCount`、`textLayers[]`、`note`。

**`apply`：** `tool`、`operation`、`projectPath`、`presetId`、`displayName`、`category`、`fontName`、`fontSize`、
`updatedLayerCount`、`layerIds[]`、`canvas{width,height}`、`saved`（**= `save && updatedLayerCount > 0`**）、`note`。

`skin` 里的 `stroke`、`shadow`、`glow` 在该皮肤没有这一项时是 **`null`**，不是空对象。`fill` 的三个通道按
0.0001 取整。

### 62.6 行为与拒绝 / Behavior and refusals

- **只写六件事**：`FontName`、`FontSize`、`Tracking`、填充 R/G/B、`Leading`(=0)、三个 effect。`Alignment`、
  `BoxSize`、`Content`、时间线片段、关键帧、蒙版全部原样。
- **同类替换**：套 `netflix-crisp`（无描边）会**清掉**上一套皮肤的描边；但 `LayerEffects` 里的颜色叠加、
  内阴影、内发光不是皮肤管的三种，保持原值。
- **锁定图层被跳过**：像素被锁保护时该层保持旧皮肤，`layerIds` 里不会出现它。
- **失败即无副作用**：所有拒绝都发生在 `PrepareAutomation` 的克隆上，包不会被写坏。
- **拒绝条件**：`apply` 缺 `projectPath`；`preset` 名字不认识；`targetLayerIds` 不是数组或元素不是 UUID；
  `save` 不是布尔；目录不是工程；包读不出来或校验不过（`-32000`）；另一个写者动了包（`-32000` 摘要冲突）。
- **`list` 也会拒绝**：给了 `projectPath` 但那不是工程目录。

### 62.7 典型组合 / Typical combinations

- **平台交付**：`editor_subtitle_style apply preset:"netflix"` → `editor_color_accessibility
  operation:"audit_contrast"` 验一遍对比度 → `editor_export_video_hq`。
- **短视频三连**：`editor_import_lyrics`（先有文本层）→ `editor_subtitle_style apply preset:"tiktok"` →
  `editor_kinetic_title_v2`（标题另做）。
- **风格化 MV**：`editor_subtitle_style apply preset:"cyberpunk"` → `editor_neon_stroke` 给同一批图层加外沿 →
  `editor_atmosphere_backdrop backdrop:"cyberpunkGridHorizon"`。
- **纪录片**：`editor_subtitle_style apply preset:"documentary"` → `editor_smart_caption
  operation:"lowerThird"` 做下三分之一。
- **只改一句**：先 `list` 拿 `layerId` → `apply` 只带这一句 → `save:false` 看 `fontSize` → 再 `save:true`。

---

## §63 `editor_project_manifest_sheet` — 交付清单 / Production delivery sheet

**中文速查.** 把一个已保存的 `.comp` 包**量成一张交付清单**：画布与时间线、按种类（栅格/文本/形状/分组/
调整层/网页场景）与"真的出不出画"统计的图层、用到哪些字体、每张栅格资产的尺寸/解码字节/SHA-256 资产台账
（外加一个**台账摘要**）、视频与音频素材、时间线覆盖率，以及 0–100 的交付就绪分和扣分理由的逐条句子。
回执既是结构化 JSON（客户端可以继续做机器处理），`includeMarkdown` 打开时同一份内容还以 Markdown 文档形式
放在 `markdown` 里（制片直接归档）。**只读**：包被扫描，从不写入；媒体文件只按名字/时长/大小列出，不做哈希。

**English.** Measure a saved project into its production delivery sheet: canvas and timeline, layers counted by kind
and by what actually shows, the typefaces in use, the raster asset ledger with each asset's dimensions, decoded
bytes and SHA-256 plus a digest of the ledger itself, the media sources, timeline coverage, and a 0–100 readiness
score with one sentence per deduction. Read-only; the same content is also rendered as a Markdown document a
producer files.

| 项 | 值 |
| --- | --- |
| 路由 Route | `--` package（服务进程内；**只读**，不写任何文件） |
| 注册 Registered | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 Annotations | `readOnlyHint=true`、`destructiveHint=false`、`idempotentHint=true`、`openWorldHint=false` |
| 必填 Required | `projectPath` |
| 类位置 | `EditorTools.ProjectAudit.cs` 的 `public static partial class EditorTools` |
| 入口 | `ProjectManifestSheetTools()`、`IsProjectManifestSheetTool(name)`、`CallProjectManifestSheetAsync(arguments)` |
| 幂等 | 同一个未变工程连续两次调用，`assets.ledgerSha256` 完全一致 |

### 63.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `projectPath` | string | **是** | — | 含 `manifest.json` 的绝对目录 | 只读该包；`Path.GetFullPath` 归一化后回显。 |
| `projectName` | string | 否 | 包目录名 | 一行，最长 **200** 字符 | 清单上的工程名。`.comp` manifest 本身没有标题字段，所以默认取文件夹名；超长**截断**并加 `…`（不是拒绝）。 |
| `includeMarkdown` | boolean | 否 | `true` | — | `true` 时额外回 `markdown`（完整交付文档）与 `markdownFormat:"markdown"`；结构化字段两种取值完全一样。 |

### 63.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_project_manifest_sheet",
  "arguments": { "projectPath": "C:\\work\\mv\\mv.comp" }
}
```

### 63.3 只要 JSON、叫得准一点 / JSON only, named properly

```json
{
  "tool": "editor_project_manifest_sheet",
  "arguments": {
    "projectPath": "C:\\work\\mv\\mv.comp",
    "projectName": "MV — Final Cut v7",
    "includeMarkdown": false
  }
}
```

`includeMarkdown:false` 用来省掉那段 Markdown（长片清单能到几十 KB），结构化字段一个不少。

### 63.4 返回字段 / Reply

| 字段 | 含义（中 / en） |
| --- | --- |
| `tool`、`projectPath`、`projectName`、`documentId`、`formatVersion` | 身份 |
| `canvas` | `width`、`height`、`pixels`（宽×高，long）、`megapixels`（两位小数）、`aspectRatio`（互质，如 `16:9`）、`colorSpace`（缺省 `sRGB`）、`resolutionDpi`（缺省 72） |
| `timeline` | `present`、`framesPerSecond`、`durationFrames`、`durationSeconds`、`loop`、`trackCount`、`keyframeCount` |
| `layers` | `total`、`visible`（自己可见且在可见分组里）、`hidden`、`byKind[]`（六种 kind 恒在：`raster`/`text`/`shape`/`group`/`adjustment`/`webScene`，每项 `kind`、`label`、`count`、`visible`、`hidden`） |
| `fonts[]` | `name`、`layerCount`；按名字排序，**空数组**表示没有文本 |
| `assets` | `total`、`imageCount`、`maskCount`、`byteCount`（解码字节：图像 4 B/像素、蒙版 1 B/像素）、`orphanCount`、`missingCount`、`ledgerSha256`、`entries[]`、`missing[]` |
| `assets.entries[]` | `layerId`、`layerName`、`kind`（`image`\|`mask`）、`kindLabel`、`fileName`、`width`、`height`、`byteCount`、`sha256`（**大写十六进制**，对"尺寸 + 解码像素"求的摘要，不是 PNG 字节）、`sha256Prefix`（前 16 位）、`referenced` |
| `assets.missing[]` | `layerId`、`layerName`、`kind`、`kindLabel`、`fileName`（图层点名了但包里没有的栅格） |
| `media` | `count`、`unresolvedCount`、`sources[]`（`assetId`、`name`、`extension`、`fileName`、`streams`（`video + audio` / `video` / `audio`）、`hasVideo`、`hasAudio`、`width`、`height`、`durationSeconds`、`clipCount`、`resolved`） |
| `coverage` | `hasTimeline`、`coveredFrames`（至少一个可见图层在场的帧数）、`durationFrames`、`uncoveredFrames`、`ratio`（0–1）、`percent`（整数） |
| `readiness` | `score`（0–100）、`maximum`（100）、`level`（`ready` \| `needsReview` \| `notReady`）、`label`（`Ready` / `Needs review` / `Not ready`）、`description`（一句话）、`notes[]`（每条扣分一句人话） |
| `markdown`、`markdownFormat` | `includeMarkdown:true` 时才有 |
| `note` | 固定说明：PNG 被解码只为指纹，没写盘，媒体不做哈希，同一工程两次调用台账摘要相同 |

### 63.5 就绪分怎么扣 / How the score is built

`score = clamp(100 − 扣分, 0, 100)`；`≥90` → `Ready`，`≥70` → `NeedsReview`，其余 `NotReady`。

| 扣分项 | 每条 | 上限 |
| --- | --- | --- |
| 工程里一个图层都没有 | 100 | — |
| 有图层但一个都不可见 | 50 | — |
| 图层点名了但包里没有的栅格 | 20 | 40 |
| 包里有但没有任何图层引用的栅格 | 2 | 10 |
| 没有名字的图层 | 2 | 10 |
| manifest 引用了但包旁没有文件的媒体源 | 15 | 30 |
| 时间线上"什么都没显示"的帧 | 按未覆盖比例 × 20 | 20（最少 1） |

### 63.6 拒绝条件 / Refusals

- `projectPath` 缺失或空白 → `-32602`（"Pass projectPath…"）。
- 目录里没有 `manifest.json` → `-32602`（"… is not a Compositor project folder"）。
- 包读不出来或 manifest 校验不过 → `-32000`。
- `projectName` 不是字符串、`includeMarkdown` 不是布尔 → `-32602`。
- 本工具**没有** `open_project` 回落：`projectPath` 永远要显式给。

### 63.7 典型组合 / Typical combinations

- **交付前一次过**：`editor_project_manifest_sheet`（看 `readiness.level`）→ `editor_audit_project_health
  autoFix:true`（清理结构问题）→ `editor_project_manifest_sheet` 再量一次 → `editor_export_video_hq`
  → 清单归档。
- **查缺素材**：清单的 `assets.missing` 与 `media.unresolvedCount` 直接就是"少哪个文件、被哪一层引用"，
  比肉眼翻工程快。
- **去重与瘦身**：`assets.orphanCount` / `byteCount` → `editor_asset_cleanup operation:"audit"` →
  `operation:"prune_orphans"`。
- **字幕 QC 的前置**：清单确认有多少文本层、用了哪些字体 → `editor_subtitle_style` →
  `editor_color_accessibility`。
- **版本对比**：同一工程两次导出前后各跑一次，比 `assets.ledgerSha256` 与 `readiness.score`。

---

## §64 `editor_color_accessibility` — 色觉与对比度质检 / Color accessibility

**中文速查.** 两件事：`audit_contrast` 把每个文本层**下面真正压着的画面**合成出来，量出字形背后的实际背景色，
给出精确的 WCAG 2.1 对比度（1–21）、AA（4.5:1）/ AAA（7:1）/ 大字 AA（3:1）判定，并判断这一行算不算"大字"
（≥18 pt，或 ≥14 pt 粗体）——**只读，一个字节都不写**。`simulate_layer` 把四种生理色觉缺陷之一
（protanopia 红盲 / deuteranopia 绿盲 / tritanopia 蓝盲 / achromatopsia 全色盲）烘成一个**新栅格层**，
精确盖在源图层上，`severity` 0–1 连续可调（0 = 原图，1 = 完整矩阵），在**线性光**下对**预乘 RGBA** 运算、
alpha 不变、中性灰保持中性，然后按摘要守卫原子写回。

**English.** Two operations. `audit_contrast` composites what really sits under every text layer and scores the
background behind the glyphs, returning the exact WCAG 2.1 ratio with AA, AAA and large-text verdicts and whether
the line counts as large text — read-only. `simulate_layer` bakes one of four color-vision deficiencies into a new
raster layer placed exactly over the source, in linear light, keeping alpha and neutral gray, then saves atomically
with the digest guard.

| 项 | 值 |
| --- | --- |
| 路由 Route | `--` package（服务进程内；自己读包、`simulate_layer` 自己原子写回） |
| 注册 Registered | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 Annotations | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 Required | `operation`、`projectPath`；`simulate_layer` 另需 `layerId` |
| 类位置 | `EditorTools.ColorBlindness.cs` 的 `public static partial class EditorTools` |
| 入口 | `ColorAccessibilityTools()`、`IsColorAccessibilityTool(name)`、`CallColorAccessibilityAsync(arguments)` |
| 磁盘副作用 | `audit_contrast` 只读；`simulate_layer` 写回（`save:false` 只校验） |

> `readOnlyHint=false` 是给 `simulate_layer` 的；`audit_contrast` 自己**不写盘**，客户端别按注解把审计也拦掉
> （§81.3 第 49 条）。

### 64.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `operation` | string enum | 是 | `audit_contrast` | `audit_contrast` \| `simulate_layer` | 缺省按审计处理（读取端兜底）。 |
| `projectPath` | string | **是** | — | 含 `manifest.json` 的绝对目录 | 两个操作都必填，**不**回落到 `open_project`。 |
| `mode` | string enum | 否 | `protanopia` | `protanopia` \| `deuteranopia` \| `tritanopia` \| `achromatopsia` | 仅 `simulate_layer`：烘哪种缺陷。忽略大小写与首尾空格。 |
| `severity` | number | 否 | `1` | **0 – 1** | 仅 `simulate_layer`：缺陷强度；0 是**逐字节原图**，1 是完整发表矩阵。 |
| `layerId` | string | `simulate_layer` **是** | — | 源栅格图层 UUID | 分组、调整层、无解码像素的图层被拒；schema 没把它标必填（§81.3 第 49 条）。 |
| `fallbackBackground` | string | 否 | 不透明白 | `#RRGGBB` 或 `#RRGGBBAA` | 仅 `audit_contrast`：文本下面**量不到背景**时（唯一内容、无法合成、无字形像素）用这块板计分。 |
| `save` | boolean | 否 | `true` | — | 仅 `simulate_layer`：`false` 建层 + 校验但不写盘。 |

### 64.2 `audit_contrast`：最小调用

```json
{
  "tool": "editor_color_accessibility",
  "arguments": {
    "operation": "audit_contrast",
    "projectPath": "C:\\work\\mv\\mv.comp"
  }
}
```

换一块深色兜底板（透明工程上尤其有用）：

```json
{
  "tool": "editor_color_accessibility",
  "arguments": {
    "operation": "audit_contrast",
    "projectPath": "C:\\work\\mv\\mv.comp",
    "fallbackBackground": "#101014"
  }
}
```

### 64.3 `simulate_layer`：烘一张色盲模拟层

```json
{
  "tool": "editor_color_accessibility",
  "arguments": {
    "operation": "simulate_layer",
    "projectPath": "C:\\work\\mv\\mv.comp",
    "mode": "deuteranopia",
    "severity": 0.85,
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "save": true
  }
}
```

新层叫 `ColorVision Deuteranopia 85%`（前缀 `ColorVision` + 显示名 + 百分比），变换/位置与源层完全一致，
`Opacity=1`、`BlendMode=Normal`、可见——也就是一条"盖住原图"的对照层，关掉它就回到原画面。

### 64.4 返回字段 / Reply

**`audit_contrast`：** `tool`、`operation`、`projectPath`、`canvas{width,height}`、`fallbackBackground`、
`textLayerCount`、`passCount`、`failCount`、`aaPassCount`、`aaaPassCount`、`allPass`、`findings[]`、`note`；
有数据时另加 `minimumRatio`（最差比值）与 `worstLayerId`。

`findings[]` 每项：`layerId`、`name`、`content`（**截到 160 字符**）、`isVisible`、`fontSize`（图层像素）、
`fontSizePoints`（按文档分辨率折算，缺省 72 ppi）、`isLargeText`、`isBold`、`foreground`、`background`
（**大写的 `#RRGGBB` 有效不透明色**）、`contrastRatio`（三位小数）、`roundedRatio`（两位小数）、`passesAA`、
`passesAAA`、`passesLargeTextAA`、`level`（`AAA`/`AA`/`Fail`）、`largeTextLevel`（同上）、`requirement`
（`AA` 或 `largeTextAA`）、`requirementLevel`、`passesRequirement`、`colorCount`（这一行用到几种不透明颜色，
含逐字 run）、`hasMeasuredBackdrop`（`false` = 背景来自 `fallbackBackground`）。

**`simulate_layer` 成功：** `tool`、`operation`、`projectPath`、`created`（`true`）、`sourceLayerId`、`layerId`、
`layerName`、`mode`（规范名）、`severity`、`width`、`height`、`pixelCount`、`saved`、`note`。

**`simulate_layer` 被拒但没抛错：** `created:false`、`sourceLayerId`、`mode`、`severity`、`saved:false`、`reason`
——这一支只发生在"图层不存在 / 是分组或调整层 / 没有解码像素 / 文档预算或图层上限不允许再加一张表面"，
**什么都没改**。

### 64.5 WCAG 阈值与大字判定 / Thresholds and large text

| 常量 | 值 | 用途 |
| --- | --- | --- |
| `WcagAaNormalTextMinimum` | 4.5 | 正常字号 AA |
| `WcagAaaNormalTextMinimum` | 7 | 正常字号 AAA |
| `WcagAaLargeTextMinimum` | 3 | 大字 AA |
| `WcagAaaLargeTextMinimum` | 4.5 | 大字 AAA |
| `WcagLargeTextPoints` | 18 | ≥18 pt 即大字 |
| `WcagLargeTextBoldPoints` | 14 | ≥14 pt **且粗体**也算大字 |

对比度按 WCAG 相对亮度公式计算，所以结果恒在 **1–21**：同色 1:1、纯黑压纯白 21:1。半透明前景先合成到背景上、
半透明背景先合成到白上，`foreground`/`background` 回的是**合成后的不透明色**，可以直接当色板用。

### 64.6 拒绝条件 / Refusals

- `operation` 不认识；缺 `projectPath`；目录不是工程；包读不出来/校验不过。
- `mode` 不是四个名字之一；`severity` 非有限或不在 0–1。
- `simulate_layer` 缺 `layerId`，或 `layerId` 不是 UUID。
- `fallbackBackground` 不是 6/8 位十六进制（`#` 可省）。
- `save` 不是布尔；另一个写者动了包（`-32000` 摘要冲突）。

### 64.7 典型组合 / Typical combinations

- **字幕可读性门禁**：`editor_subtitle_style apply` → `editor_color_accessibility operation:"audit_contrast"`
  → 有 `failCount` 就换皮肤或换 `fallbackBackground` 再量。
- **无障碍交付**：`audit_contrast` → `editor_project_manifest_sheet` 把 `readiness` 与质检结论一起归档 →
  `editor_export_video_hq`。
- **色盲友好版**：`simulate_layer mode:"deuteranopia"` → `editor_preview` 看新层 → 确认后
  `editor_layer_visibility` 隐藏它，或直接留在工程里当对照。
- **设计评审**：`simulate_layer` 四种 mode 各来一张（每张一个新层），一次性看四种观众看到的世界。

---

## §65 `editor_image_enhance` — 锐化 / 降噪 / 局部对比 / Image enhancement

**中文速查.** 给 `open_project` 打开的那份工程里**一个栅格图层**做"调色前的最后一步像素处理"：锐化、降噪或
拉开局部对比，并把结果写成该图层的**新资产**，**一次 Undo**。三种模式：`unsharp`（反遮罩锐化——把"原图减去
模糊副本"的差值按 `amount` 加回去，并用 `threshold` 设一个死区，所以能立起边缘而不放大颗粒，`radiusPx` 决定
"多宽的细节算边缘"）、`denoise`（固定 3×3 中值滤波，**没有任何旋钮**：孤立白点、热像素、尘点被九个邻居投票
投掉，真正的边缘因为九样本里有六个在同侧而保留）、`clarity`（局部对比：用一块**很宽**的模糊做差、再乘一个
中间调权重，把脸、石头、布料的纹理"打开"而不是描边，同时不把高光和阴影推出光晕）。三种模式都**逐字节保留
alpha**，所以抠像边缘、软蒙版、半透明图层的位置一个像素都不动——变的只有颜色怎么长。

**English.** Enhance the pixels of one raster layer of the open project — unsharp-mask sharpening, a fixed 3×3
median denoise, or mid-tone-weighted local contrast — and publish the result as that layer's new asset in one
undoable step. Alpha is copied through untouched, the layer keeps its id, name, placement, mask, effects and
keyframes, and the reply counts how many pixels actually moved.

| 项 | 值 |
| --- | --- |
| 路由 Route | **内存文档**（`CallImageEnhanceAsync(EditorDocument, JsonObject, ICollection<string>?)`）——不读盘不写盘，宿主 load → 校验 → 摘要守卫原子保存 |
| 注册 Registered | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 Annotations | `readOnlyHint=false`、**`destructiveHint=true`**、`idempotentHint=false`、`openWorldHint=false` |
| 必填 Required | `layerId` |
| 类位置 | `EditorTools.ImageEnhance.cs` 的 `public static partial class EditorTools` |
| 入口 | `ImageEnhanceTools()`、`IsImageEnhanceTool(name)`、`CallImageEnhanceAsync(document, arguments, rewritten)`、`EnhanceLayer(document, arguments, rewritten)`、`ImageEnhanceRequestedSave(arguments)` |
| 磁盘副作用 | 无（宿主负责写盘）；回执里的 `saved` 只是 `save` 的回显 |

> 需要先用 `open_project` 打开工程，且**没有** `projectPath` 参数。第三个参数 `rewrittenAssets` 的语义与
> §58 的 `editor_mask_morphology` 一样：只有 `changed:true` 时才会把该图层的 PNG 名加进去。
> `destructiveHint=true` 因为它替换像素（一次 Undo 可回）。

### 65.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `layerId` | string | **是** | — | 工程内栅格图层 UUID | 要处理的图层。分组、调整层、可编辑文本、形状、网页场景、无存像素、锁定像素或透明度编辑的图层都被拒。 |
| `mode` | string enum | 否 | `unsharp` | `unsharp` \| `denoise` \| `clarity` | 三种模式；`denoise` **忽略**另外三个旋钮。 |
| `amount` | number | 否 | `1`（unsharp）/ `0.35`（clarity） | unsharp **0–5**；clarity **0–3** | unsharp 的锐化量（0 = 原图）；clarity 的局部对比强度。`denoise` 忽略。 |
| `radiusPx` | integer | 否 | `1`（unsharp）/ `3`（clarity） | **1 – 64** | 模糊半径（像素）：小半径抓边缘、大半径抓纹理。`denoise` 忽略。 |
| `threshold` | integer | 否 | `4` | **0 – 255** | **仅 unsharp**：差值不超过这么多级就不锐化，压住颗粒与压缩糊。`denoise`/`clarity` 忽略。 |
| `save` | boolean | 否 | `true` | — | `false` 只处理并回报数字，不写盘。 |

范围是**拒绝**而不是夹紧：`amount` 给 `-0.1`、`radiusPx` 给 `0` 或 `65`、`threshold` 给 `256` 都会得到
`-32602`，message 里写明该模式可用的区间。

### 65.2 三种模式怎么选 / Pick the mode

| 想要 | 用 | 典型参数 |
| --- | --- | --- |
| 立起轮廓、让金属和眼睛更"实" | `unsharp` | `amount:1.2, radiusPx:1, threshold:4` |
| 压掉孤立尘点/热像素/传感器噪点 | `denoise` | 无旋钮：`{"mode":"denoise"}` |
| 打开皮肤、石头、布料的纹理而不描边 | `clarity` | `amount:0.45, radiusPx:8` |
| 只要极轻的锐化，不要光晕 | `unsharp` 小半径 + 高阈值 | `amount:0.7, radiusPx:1, threshold:12` |

### 65.3 最小可运行调用 / Minimal calls

```json
{
  "tool": "editor_image_enhance",
  "arguments": { "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41" }
}
```

```json
{
  "tool": "editor_image_enhance",
  "arguments": {
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "mode": "denoise"
  }
}
```

```json
{
  "tool": "editor_image_enhance",
  "arguments": {
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "mode": "clarity",
    "amount": 0.45,
    "radiusPx": 8,
    "save": false
  }
}
```

`save:false` 适合先读 `stats.changedShare`：一张平墙 `changedPixels` 会是 0（也就不会新增历史步骤），
说明这一层根本没有可锐化的结构。

### 65.4 返回字段 / Reply

`tool`、`layerId`、`layerName`、`mode`（库的规范名）、`dials`（**只回该模式真的读过的旋钮**：
`denoise` 是 `null`，`clarity` 是 `{strength, radiusPx}`，`unsharp` 是 `{amount, radiusPx, threshold}`）、
`surface{width,height}`（图层自己的像素网格，从不重采样）、`changed`、`stats{changedPixels, totalPixels,
changedShare}`、`saved`（`save` 的回显）、`note`。

`changedPixels` 为 0 = 这个滤镜没找到要动的东西（干净板、纯色、平墙），**没有**新增历史步骤；
`changedShare` 是它的占比，用来看"这一刀动了画面多少"。

### 65.5 拒绝条件 / Refusals

- 没有打开的工程（先 `open_project`）；`layerId` 缺失、不是 UUID、或工程里没有该图层。
- 图层不能被处理：分组、调整层、可编辑文本、形状、网页场景、没有存像素、锁定像素或透明度编辑，
  或文档正处于文本草稿——一律拒绝并**什么都不写**。
- `mode` 不是三个名字之一；`amount`/`radiusPx`/`threshold` 非有限或越出该模式的区间；`save` 不是布尔。

### 65.6 典型组合 / Typical combinations

- **照片过一遍再调色**：`editor_image_enhance mode:"denoise"` → `editor_image_enhance mode:"clarity"` →
  `editor_apply_film_lut preset:"Kodak2383"`。
- **截图/素材去噪**：`editor_image_enhance denoise` → `editor_mask_morphology feather radiusPx:1` →
  `editor_layer_align align:"center"`。
- **抠像前**：`editor_chroma_key` → `editor_image_enhance mode:"unsharp" radiusPx:2 threshold:8`
  （只锐化主体内部，边缘交给 `editor_mask_morphology`）。
- **只改一层**：`editor_smart_crop apply_framing` → `editor_image_enhance clarity` → `editor_snapshot_diff
  capture_baseline` 留证。

---

## §66 `editor_timeline_notes` — 审片批注 / Review notes on the timeline

**中文速查.** 把导演批注挂在**时间线帧**上：一条批注 = 稳定 id + 帧号 + 四个分类之一（`Review` / `Vfx` /
`Audio` / `Todo`，大小写无关，存规范拼写）+ 一行标题 + 可选正文 + 可选负责人 + 已解决状态。
`add` 落在指定帧、`resolve` 翻状态、`list` 按"帧号 → 标题"排序返回、`export_csv` / `export_markdown` 把同一份
清单导成 RFC 4180 表格或审片单。所有操作都回：能看见的批注、未解决/已解决计数、用到的分类、时间线帧率，
以及每条批注的**时间码**——一次调用同时回答"评审说了什么"和"它落在第几秒"。批注存在 manifest 里一条
**隐藏、无资产**的批注层（名字 `Review Notes`，effects 键 `compositorReviewNotes`，版本 1），所以**工程格式
没有变**，存盘/重开就往返；`add`/`resolve` 各是一次 Undo，`list` 与导出只读。

**English.** Hang review annotations on timeline frames: `add`, `resolve`, `list`, and export the list as an
RFC 4180 CSV cut sheet or a Markdown review sheet. The notes live in one hidden, asset-free marker layer inside the
manifest, so the project format is unchanged; `add` and `resolve` are one Undo each.

| 项 | 值 |
| --- | --- |
| 路由 Route | **内存文档**（`CallTimelineNotesAsync(EditorDocument, JsonObject)`）——`add`/`resolve` 改内存，宿主保存；导出按 `outputPath` 写文件 |
| 注册 Registered | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 Annotations | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 Required | `operation`（`add` 另需 `frame` + `category` + `title`；`resolve` 另需 `noteId`） |
| 类位置 | `EditorTools.TimelineNotes.cs` 的 `public static partial class EditorTools` |
| 入口 | `TimelineNoteTools()`、`IsTimelineNoteTool(name)`、`CallTimelineNotesAsync(document, arguments)`、`TimelineNotesWritesTheProject(arguments)` |
| 磁盘副作用 | 只有 `export_csv`/`export_markdown` 给了 `outputPath` 才写；其它一律不碰磁盘 |

> 需要先用 `open_project` 打开工程，**没有** `projectPath` 参数。宿主用 `TimelineNotesWritesTheProject(arguments)`
> 判断这次调用要不要保存：只有 `add` 与 `resolve` 返回 `true`。

### 66.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `operation` | string enum | **是** | — | `list` \| `add` \| `resolve` \| `export_csv` \| `export_markdown` | 一次只做一个。**大小写敏感**（`StringComparer.Ordinal`）。 |
| `frame` | integer | `add` **是** | — | 0 – 216000 | 批注挂的时间线帧。 |
| `category` | string | `add` **是**；`list`/导出可选 | — | `Review` \| `Vfx` \| `Audio` \| `Todo` | `add` 时大小写无关、存规范拼写；`list`/导出时作为**过滤**条件，不认识的名字直接拒。 |
| `title` | string | `add` **是** | — | 最长 **500** 字符 | 审片单打印的一行摘要。 |
| `body` | string | 否 | 空串 | 最长 **8000** 字符 | 更长的意见；空白当空串存。 |
| `owner` | string | 否 | 空串 | 最长 **200** 字符 | 负责人；空白当空串存。 |
| `noteId` | string | `resolve` **是** | — | `list` 回的 UUID | 按原样传，大小写不敏感（`Guid` 解析）。 |
| `resolved` | boolean | 否 | `true` | — | `resolve`：`true` 标记已处理，`false` 重新打开。 |
| `startFrame` | integer | 否 | 0 | 任意整数 | `list`/导出：保留的**起始帧（含）**。 |
| `endFrame` | integer | 否 | 时间线末尾 | 任意整数 | `list`/导出：保留的**结束帧（含）**；小于 `startFrame` 被拒。 |
| `fps` | number | 导出操作**实质必填** | 工程时间线的帧率 | **> 0 且 ≤ 1000** | 回执时间码与导出表按它计数；支持 `23.976` 这种小数。工程没有时间线帧率时必须显式给。 |
| `outputPath` | string | 否 | — | **绝对路径**，扩展名受限 | `export_csv` 必须 `.csv`；`export_markdown` 必须 `.md` 或 `.markdown`。目录会被创建，同名文件**被替换**。省略则表格只在回执里。 |

### 66.2 最小可运行调用 / Minimal calls

```json
{ "tool": "editor_timeline_notes", "arguments": { "operation": "list" } }
```

```json
{
  "tool": "editor_timeline_notes",
  "arguments": {
    "operation": "add",
    "frame": 108,
    "category": "vfx",
    "title": "Add anamorphic streak on the practical light",
    "body": "Streak should start at the window and die by the left third.",
    "owner": "VFX",
    "fps": 24
  }
}
```

`category:"vfx"` 会存成 `Vfx`；`fps:24` 让回执带 `00:00:04:12` 这样的时间码。

### 66.3 过滤、翻状态与导出 / Filter, resolve, export

```json
{
  "tool": "editor_timeline_notes",
  "arguments": {
    "operation": "list",
    "category": "Todo",
    "startFrame": 0,
    "endFrame": 240,
    "fps": 24
  }
}
```

```json
{
  "tool": "editor_timeline_notes",
  "arguments": {
    "operation": "resolve",
    "noteId": "9A0C2B11-4F3D-4C86-8E27-1B5A6D3F0C42",
    "resolved": true
  }
}
```

```json
{
  "tool": "editor_timeline_notes",
  "arguments": {
    "operation": "export_csv",
    "fps": 24,
    "outputPath": "C:\\work\\review\\notes.csv"
  }
}
```

```json
{
  "tool": "editor_timeline_notes",
  "arguments": {
    "operation": "export_markdown",
    "fps": 23.976,
    "outputPath": "C:\\work\\review\\notes.md"
  }
}
```

一个工程最多 **256** 条批注；写满后 `add` 抛 `InvalidOperationException`，服务端按 `-32603` 回（§81.3 第 55 条）。

### 66.4 导出格式 / Export formats

**CSV**（`Id,Frame,Timecode,Category,Status,Owner,Title,Body`，CRLF 行尾，UTF-8 **无 BOM**，只给需要的字段
加引号）：第一行是表头，之后每条一行，`Status` 是 `Open`/`Resolved`。

**Markdown**：`# Review notes` 标题，随后 `- **Frame rate:** …`、`- **Notes:**`、`- **Open:**`、
`- **Resolved:**`、`- **Categories:**`、`- **Span:** frames a-b (tc to tc)`，再一张
`| Frame | Timecode | Category | Status | Owner | Title | Note |` 表格；标题/正文里的竖线与换行会被转义，
空清单也会印一句"没有批注"。

时间码格式固定 **`HH:MM:SS:FF`**（非丢帧）；小数帧率按四舍五入后的整数帧/秒计帧位（23.976 → 24 帧位）。

### 66.5 返回字段 / Reply

`tool`、`operation`、`timeline{durationFrames, framesPerSecond}`（无时间线时两者是 `null`）、`fps`、`filter`
（`{category, startFrame, endFrame}`，非列表操作是 `null`；`category` 回了规范拼写）、`noteCount`、`openCount`、
`resolvedCount`、`notes[]`、`added`、`resolved`、`categories`（`Review`/`Vfx`/`Audio`/`Todo` 四个键，值是在
**过滤后**那批里的条数）、`storage{layer, key, version}`、`csv`、`markdown`、`outputPath`、`fileSizeBytes`、`note`。

`notes[]` 每项：`id`（**大写 UUID**）、`frame`、`timecode`（有帧率时才有）、`category`、`status`
（`Open`/`Resolved`）、`resolved`、`owner`、`title`、`body`。`added` 只在 `add` 时非 `null`；`resolved` 只在
`resolve` 时非 `null`（**没有该 id 时是 `false` 且什么都不写**）。

### 66.6 拒绝条件 / Refusals

- `operation` 缺失或不认识；`add` 缺 `frame`/`category`/`title`；分类名不在四个里。
- `title` > 500、`body` > 8000、`owner` > 200 字符。
- `resolve` 缺 `noteId` 或不是 UUID；`fps` 非有限、≤ 0 或 > 1000。
- `startFrame > endFrame`；`outputPath` 不是绝对路径或扩展名不对（`-32602`）。
- 批注层被锁、或文档有打开的文本草稿；批注表已满 256 条（这两类是 `InvalidOperationException`）。
- 没有打开的工程（先 `open_project`）。

### 66.7 典型组合 / Typical combinations

- **审片闭环**：`editor_export_contact_sheet` 出接触表 → 审片时 `editor_timeline_notes add` 逐条记 →
  `export_csv` 交给剪辑 → 改完 `resolve`。
- **VFX 清单**：`add category:"Vfx"` → `export_markdown` 贴进工单 → `editor_scene_transition` /
  `editor_neon_stroke` 逐条落地 → `resolve`。
- **声音返工**：`add category:"Audio" frame:…` → `editor_audio_eq` / `editor_audio_ducking` 处理 →
  `resolve` → `export_csv` 归档。
- **交付前清零**：`list` 看 `openCount`，不为 0 就别导出；`editor_project_manifest_sheet` 的
  `readiness.notes` 可与此清单并列归档。

---

## §67 `editor_smart_crop` — 主体检测与构图 / Subject detection and composition framing

**中文速查.** 先"看见"主体在哪，再把它放到古典构图点上，**不动一个像素**。`detect_bounds` 扫描图层解码后的
栅格，返回**闭区间**主体框、质心、像素宽高、覆盖率，以及这个框和质心**当前在画布上的位置**；有透明度的图层按
alpha matte 量（alpha > 16 才算主体），整幅不透明的照片则按"与边框环平均亮度的亮度显著性"量。`apply_framing`
量完主体后**等比**缩放图层，使主体框高度 = `targetHeightFraction` × 画布高度（默认 0.72），再平移使主体质心
**精确落在**所选构图点上：`center-hero`（画布中心）、`rule-of-thirds-left`/`-right`（上三分之一线的左/右交点）、
`golden-left`/`-right`（上方黄金分割力点）。请求的比例是**上限**：缩放会被"整个主体留在画布内"的安全约束夹住，
回执用 `appliedHeightFraction` 与 `clamped` 告诉你夹没夹。旋转、翻转、采样方式保留；联动蒙版跟着走，独立蒙版
留在文档空间。每次成功调用 = **一次 Undo**。

**English.** Measure a raster layer's effective subject, then frame it on a classical composition point in one
atomic manifest write and one Undo, without touching pixels. `detect_bounds` is a pure read; `apply_framing` scales
uniformly and translates so the subject centroid lands exactly on the chosen anchor, capping the scale so the whole
subject stays inside the canvas.

| 项 | 值 |
| --- | --- |
| 路由 Route | **内存文档**（`CallSmartCropAsync(EditorDocument, JsonObject)`）——不读盘不写盘，宿主校验并保存 |
| 注册 Registered | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 Annotations | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 Required | `operation`、`layerId` |
| 类位置 | `EditorTools.SmartCrop.cs` 的 `public static partial class EditorTools` |
| 入口 | `SmartCropTools()`、`IsSmartCropTool(name)`、`CallSmartCropAsync(document, arguments)`、`ApplySmartCrop(document, arguments)` |
| 磁盘副作用 | 无（宿主负责写盘）；`detect_bounds` 连内存文档都不改 |

> 需要先用 `open_project` 打开工程，**没有** `projectPath` 参数。`apply_framing` 改了图层的 transform，
> 所以回执之后要 `get_project_state` 重读，并保存工程才留得住构图。

### 67.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `operation` | string enum | **是** | — | `detect_bounds` \| `apply_framing` | 只测量，或测量后重构图。大小写敏感。 |
| `layerId` | string | **是** | — | 栅格图层 UUID | 分组、调整层、没有栅格像素的图层被拒；先 `get_project_state` 拿 id。 |
| `compositionMode` | string enum | 否 | `rule-of-thirds-right` | 五个模式（见 §67.2） | 仅 `apply_framing`。 |
| `targetHeightFraction` | number | 否 | `0.72` | **> 0 且 ≤ 1** | 仅 `apply_framing`：主体框应占画布高度的比例；安全约束可能把它压小。 |

### 67.2 五个构图点 / The five anchors

| `compositionMode` | 归一化锚点 (x, y) | 含义 |
| --- | --- | --- |
| `center-hero` | (0.5, 0.5) | 画布正中的英雄位置 |
| `rule-of-thirds-left` | (1/3, 1/3) | 上三分线的左交点 |
| `rule-of-thirds-right` | (2/3, 1/3) | 上三分线的右交点（**默认**） |
| `golden-left` | (0.381966, 0.381966) | 上方黄金分割力点（左） |
| `golden-right` | (0.618034, 0.381966) | 上方黄金分割力点（右） |

黄金分割用 `1 − 1/φ ≈ 0.381966` 与 `1/φ ≈ 0.618034`（φ 是黄金比）。

### 67.3 `detect_bounds`：先看主体在哪

```json
{
  "tool": "editor_smart_crop",
  "arguments": {
    "operation": "detect_bounds",
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41"
  }
}
```

回执的 `documentBounds` 是**画布坐标**下的主体框与质心，`image` 是图层自己的像素网格，`subject` 是像素坐标
下的闭区间框——把两边对起来，就能判断"主体现在偏到哪儿去了"。

### 67.4 `apply_framing`：放到三分线上

```json
{
  "tool": "editor_smart_crop",
  "arguments": {
    "operation": "apply_framing",
    "layerId": "6F1C4A52-8C0B-4C6E-9F18-2D5B7E3A9C41",
    "compositionMode": "rule-of-thirds-right",
    "targetHeightFraction": 0.72
  }
}
```

```json
{
  "tool": "editor_smart_crop",
  "arguments": {
    "operation": "apply_framing",
    "layerId": "0B8E2D71-3A44-4F55-9C10-7D6E5B4A3C22",
    "compositionMode": "center-hero",
    "targetHeightFraction": 0.9
  }
}
```

`targetHeightFraction:0.9` 想让主体占九成高度，但安全约束可能把它夹到 0.7 左右——看 `clamped:true` 和
`appliedHeightFraction` 的实际值。

### 67.5 返回字段 / Reply

**`detect_bounds`：** `tool`、`operation`、`layerId`、`layerName`、`image{width,height}`、
`subject{hasSubject, minX, minY, maxX, maxY, width, height, centerX, centerY, coverageRatio}`、`empty`
（= `!hasSubject`）、`documentBounds{left, top, right, bottom, centerX, centerY}`（**仅当有主体**）、`note`。

**`apply_framing`：** `tool`、`operation`、`layerId`、`layerName`、`compositionMode`、`canvas{width,height}`、
`subject{…}`（量到的主体）、`scale`（等比缩放倍数）、`targetHeightFraction`（请求值）、`appliedHeightFraction`
（实际值）、`clamped`、`anchor{x,y}`（归一化构图点）、`subjectCenter{x,y}`（重构图后的主体质心，画布坐标）、
`transform{originX, originY, width, height}`（新的摆放）、`changed`、`note`。

### 67.6 拒绝条件 / Refusals

- `operation` 缺失或不认识；`layerId` 缺失、不是 UUID、或工程里没有该图层。
- 图层是分组、调整层、没有存像素/没有解码栅格。
- **量不出主体**：整幅透明、或整幅亮度完全均匀的不透明图（`detect_bounds` 会回 `empty:true` 而不是拒绝，
  `apply_framing` 则直接拒）。
- 摆放带**旋转或翻转**（先摆正再重构图）；图层被锁定位置；`targetHeightFraction` 不在 `(0, 1]`；
  构图后坐标越过工程支持的摆放边界。

### 67.7 典型组合 / Typical combinations

- **社媒裁切**：`editor_smart_crop apply_framing compositionMode:"center-hero"` → `editor_reframe_aspect_ratio
  preset:"9:16"` → `editor_social_export_preset operation:"audit"`。
- **对话构图**：左人物放三分线左、右人物放三分线右（两层各调一次 `apply_framing`）→ `editor_split_screen
  action:"twoWay"`。
- **贴纸/产品图**：`editor_trim_layer` 去透明边 → `editor_smart_crop apply_framing
  targetHeightFraction:0.6` → `editor_vector_badge` 加标注。
- **先量后动**：`detect_bounds` 读 `subject.coverageRatio` 与 `documentBounds` → 决定要不要重构图 →
  `apply_framing` → `get_project_state` 确认 → 保存。
- **封面**：`editor_smart_crop` → `editor_thumbnail_poster template:"magazineCover"`。

---

## §68 `editor_audio_eq` — 母带 EQ 与限幅 / Mastering EQ and limiting

**中文速查.** 一段音频做完之前的两刀：**具名均衡**（五个 RBJ Audio EQ Cookbook 双二阶搭出来的固定形状）和
**软膝砖墙限幅器**（保证没有样本能越过 ceiling）。作用于本地 `.wav`，不需要编辑器、不需要打开工程，三个
文件操作各只写**一个**新文件到 `outputPath`。输出 16-bit PCM RIFF/WAVE（输入吃 8/16/24/32-bit PCM 与 32-bit
float，单声道保持单声道），每一级都在**文件自己的采样率**上设计；同一组参数永远得到同样的字节。
`preset` 是默认操作：一次过套一个形状，可选在同一趟里**串上限幅**（`limitCeilingDbfs`）——这是唯一合理的
顺序，因为限幅器必须先看见被抬起来的频段才知道该压多少。`limiter` 只跑限幅；`filter` 用**一个** cookbook
双二阶做手工频段；`response` 只读：按 dB 报出某预设在一组频点上的预测响应，**不读盘、不写盘**。

**English.** Mastering EQ and a soft-knee brick-wall limiter for a local WAV: five named shapes, an optional
limiter chained after the EQ, a single manual biquad, and a read-only predicted response. Writes 16-bit PCM
RIFF/WAVE at the source's own rate and width, in one move, deterministically.

| 项 | 值 |
| --- | --- |
| 路由 Route | `--` package（服务进程内；**连包都不读**，只处理 WAV） |
| 注册 Registered | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 Annotations | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=true`、`openWorldHint=false` |
| 必填 Required | `operation`；`preset`/`limiter`/`filter` 另需 `inputPath` + `outputPath` |
| 类位置 | `EditorTools.AudioEq.cs` 的 `public static partial class EditorTools` |
| 入口 | `AudioEqTools()`、`IsAudioEqTool(name)`、`CallAudioEqAsync(arguments)` |
| 磁盘副作用 | `preset`/`limiter`/`filter` 写一个 WAV；`response` 什么都不写 |

> 不需要 `open_project`，也**没有** `projectPath`。输出目录会自动创建，同名文件**一次性替换**（播放器永远
> 看不到半个文件）。

### 68.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `operation` | string enum | 是 | `preset` | `preset` \| `limiter` \| `filter` \| `response` | 四个操作；大小写不敏感（`Trim()` + 小写）。 |
| `outputPath` | string | 三个文件操作**是** | — | 可写路径 | 要写的 `.wav`；`response` 不使用。 |
| `inputPath` | string | 三个文件操作**是** | — | 存在的 `.wav` | 8/16/24/32-bit PCM 或 32-bit float，单/双声道，8–192 kHz；源速率与声道数保留。 |
| `preset` | string enum | 否 | `voice-clarity` | 五个预设（见 §68.2） | `preset`/`response` 用；忽略大小写与首尾空格。 |
| `kind` | string enum | 否 | `peakingEq` | `highPass` \| `lowPass` \| `peakingEq` \| `lowShelf` \| `highShelf` | `filter`：设计哪种 cookbook 形状；还接受 `peak`、`lp`、`hp` 等简写（§81.3 第 53 条）。 |
| `frequencyHz` | number | 否 | `1000` | **> 0 且 ≤ 98% Nyquist** | `filter`：拐点/中心/搁架中点。48 kHz 下上限 23,520 Hz。 |
| `q` | number | 否 | `0.7071067811865476` | **0.1 – 16** | `filter`：共振（两个搁架里是搁架斜率，1 是标准）。0.7071 = Butterworth。 |
| `gainDb` | number | 否 | `0` | **−24 – 24** | `filter`：频段/搁架增益。`highPass`/`lowPass` 忽略；0 让峰值/搁架形状变成精确直通。 |
| `limitCeilingDbfs` | number | 否 | —（不串限幅） | **−24 – 0** | `preset`：在同一趟里于 EQ **之后**再跑限幅，这就是 ceiling。不给 = 纯线性 EQ，可能过 0 dBFS。 |
| `ceilingDbfs` | number | 否 | `-0.5` | **−24 – 0** | `limiter`：要守住的 ceiling。−0.5 给有损编码的采样间峰值留一成 dB。 |
| `driveGain` | number | 否 | `1` | **0.0625 – 64** | `limiter`：进 ceiling 之前的线性增益；1 不动，4 = 推 12 dB 进膝。 |
| `sampleRate` | integer | 否 | `48000` | **8000 – 192000** | `response`：按哪个采样率评估预设（预设按 48 kHz 写；高于该率上限的级会被移到上限而不是丢掉）。 |
| `frequenciesHz` | number[] | 否 | 40 Hz → 98% Nyquist 的 **10** 个对数点 | **1 – 32** 个元素 | `response`：要读的频点，0 Hz 到 Nyquist。 |

### 68.2 五个预设的确切级联 / The five preset cascades

数值来自 `AudioEqAndLimiterLibrary.Stages(preset)`（按处理顺序）。

| `preset` | 级（kind @ Hz, Q, gain） | 听感 / 用处 |
| --- | --- | --- |
| `voice-clarity` | `highPass` @ 85, Q 0.7071, 0 dB → `peakingEq` @ 400, Q 1, **−2.5 dB** → `peakingEq` @ 2800, Q 1, **+4.5 dB** → `highShelf` @ 9500, Q 1, **+3 dB** | 手机/相机录的人声往前站，但**不会更响**；先切掉 85 Hz 的隆隆声与喷麦。 |
| `bass-punch` | `lowShelf` @ 110, Q 1, **+5.5 dB** → `peakingEq` @ 55, Q 1.2, **+4 dB** → `peakingEq` @ 250, Q 1.1, **−2 dB** | 低频读作"冲击"而不是"糊"；250 Hz 的泥被让开。 |
| `radio-telephone` | `highPass` @ 420, Q 0.7071, 0 → `peakingEq` @ 1700, Q 1.2, **+7 dB** → `lowPass` @ 3000, Q 0.7071, 0 | 手持电话通过的那条 420 Hz–3 kHz 带。 |
| `air-sparkle` | `highPass` @ 30, Q 0.7071, 0 → `highShelf` @ 8000, Q 1, **+5 dB** → `peakingEq` @ 12000, Q 0.9, **+3 dB** | 只抬顶、不碰中频；两级叠出约 7 dB 的空气感。 |
| `de-rumble` | `highPass` @ 38, Q 0.5412, 0 → `highPass` @ 38, Q 1.3066, 0 | 两个 Butterworth 级联 = 四阶高通，**24 dB/倍频程**，空调嗡声、麦克风手持声、桌面撞击。 |

级频率**高于 98% Nyquist** 时会被移到上限，而不是被丢掉：8 kHz 的手机录音上，12 kHz 的 sparkle 峰值仍然
代表"顶端的亮度"。限幅器的膝在 ceiling 下方 **6 dB**，膝以上沿 `tanh` 弯曲，最后再硬夹一次，所以
"没有样本越过 ceiling"是逐样本成立的，不依赖曲线的渐近性。

### 68.3 最小可运行调用 / Minimal calls

```json
{
  "tool": "editor_audio_eq",
  "arguments": {
    "operation": "preset",
    "inputPath": "C:\\work\\audio\\vo_raw.wav",
    "outputPath": "C:\\work\\audio\\vo_master.wav"
  }
}
```

```json
{
  "tool": "editor_audio_eq",
  "arguments": {
    "operation": "preset",
    "preset": "bass-punch",
    "inputPath": "C:\\work\\audio\\mix.wav",
    "outputPath": "C:\\work\\audio\\mix_punch_limited.wav",
    "limitCeilingDbfs": -0.5
  }
}
```

第二个例子是**推荐写法**：`bass-punch` 是提升型预设，线性处理会把峰值推过 0 dBFS，串上限幅才交付得出去。

### 68.4 手工频段与响应曲线 / One biquad and a response read

```json
{
  "tool": "editor_audio_eq",
  "arguments": {
    "operation": "filter",
    "kind": "peakingEq",
    "frequencyHz": 3200,
    "q": 1.4,
    "gainDb": -4,
    "inputPath": "C:\\work\\audio\\vo_raw.wav",
    "outputPath": "C:\\work\\audio\\vo_deharsh.wav"
  }
}
```

```json
{
  "tool": "editor_audio_eq",
  "arguments": {
    "operation": "response",
    "preset": "voice-clarity",
    "sampleRate": 48000,
    "frequenciesHz": [60, 120, 250, 400, 1000, 2800, 6000, 9500, 12000, 16000]
  }
}
```

`response` 用级联自身的传递函数算，所以它报的就是**规格**：负数是切、正数是提。拿它挑预设比看名字靠谱。

### 68.5 返回字段 / Reply

**`preset` / `limiter`：** `tool`、`operation`、`outputPath`、`sampleRate`、`channels`、`bitsPerSample`（恒
`16`）、`frames`、`durationSeconds`、`peak`（线性）、`peakDbfs`、`fileSizeBytes`、`preset`（只有 `preset`
操作有；`limiter` 不回这个键）、`inputPath`、`limiter`（详见下）、`note`（`preset` 另有 `stages[]` 描述该预设
在文件速率下的实际形状）。

**`limiter` 子对象：** `samples`、`limitedSamples`、`limited`、`peakBefore`、`peakBeforeDbfs`、`drivenPeak`、
`drivenPeakDbfs`、`peakAfter`、`peakAfterDbfs`、`peakReductionDb`、`ceilingDbfs`、`ceilingLinear`、`driveGain`、
`driveDbfs`。没有串限幅时是 `null`。

**`filter`：** `tool`、`operation`、`outputPath`、`inputPath`、`kind`、`frequencyHz`、`q`、`gainDb`、
`responseDbAtCenter`（该节在中心频率的实测增益）、`sampleRate`、`channels`、`bitsPerSample`、`frames`、
`durationSeconds`、`peak`、`peakDbfs`、`fileSizeBytes`、`note`。

**`response`：** `tool`、`operation`、`preset`、`sampleRate`、`stages[]`（`kind`、`frequencyHz`、`q`、`gainDb`）、
`response[]`（每项 `frequencyHz`、`gainDb`、`gainLinear`）、`note`。

### 68.6 拒绝条件 / Refusals

- `operation` 不认识；`inputPath`/`outputPath` 缺失或空白。
- 输入不是读取端接受的 WAV 布局、或文件不存在——工具层把 `InvalidDataException` 改写成 `-32602`，
  所以"路径写错"与"文件坏了"落在同一个错误码（§81.3 第 53 条）。
- `preset` 名字不在五个里；`kind` 不认识。
- `frequencyHz` ≤ 0 或超过 98% Nyquist；`q` 不在 0.1–16；`gainDb` 不在 −24–24。
- `ceilingDbfs`/`limitCeilingDbfs` 不在 −24–0；`driveGain` 不在 0.0625–64。
- `response` 的 `sampleRate` 不是整数或不在 8000–192000；`frequenciesHz` 为空或超过 32 个。

### 68.7 典型组合 / Typical combinations

- **人声一条龙**：`editor_audio_eq preset:"voice-clarity" limitCeilingDbfs:-0.5` →
  `editor_audio_ducking operation:"duck"`（人声压 BGM）→ `editor_export_video_hq audioPath:…`。
- **短视频混音**：`editor_audio_eq preset:"bass-punch"` → `editor_audio_eq operation:"filter"
  kind:"highShelf" frequencyHz:10000 gainDb:1.5` → `editor_audio_waveform operation:"loudness"` 验峰值。
- **电话音效**：`editor_audio_eq preset:"radio-telephone"` → `editor_synth_sfx` 叠一层无线电噪声。
- **房间隆隆声**：`editor_audio_eq preset:"de-rumble"` → `editor_audio_waveform operation:"envelope"` 看低频
  是否真的掉了。
- **挑预设**：`editor_audio_eq operation:"response"` 比五条的曲线 → 选定再跑 `preset`。

---

## §69 `editor_project_backup` — 里程碑备份与回滚 / Milestone backups and restore

**中文速查.** 在动手改之前给已保存的 `.comp` 拍一张**完整里程碑**，之后可以列出来、也可以整包回滚。`create`
把整包（`manifest.json`、每个图层的 PNG 与蒙版、媒体、文件夹里的其它文件）复制进
`backupRootDir` 下一个以 `yyyyMMdd-HHmmss-fff_label` 命名的时间戳文件夹，**把副本重新加载一遍验证**，
然后按 `maxRetainedBackups` 删掉**本工程**最旧的备份（别的工程的备份一根汗毛都不动）。`list` 按**从新到旧**
列出全部里程碑，每个都真的加载校验一次，所以坏掉的副本显示为 `isValid:false` 而不是悄悄消失。`restore` 先
验证选定备份，在**同级 staging 文件夹**里造好替代品、再验证一次，最后才换到 `targetPath`；换成功后才删旧目标，
失败则目标**原封不动**。不上传、不联网、不需要编辑器。

**English.** Snapshot a saved package as a complete milestone, list every milestone newest first (each one re-loaded
and validated), and roll one back by staging a verified replacement beside the destination and swapping it in only
after it validates. Retention counts only the same project's backups; the default root is
`%LOCALAPPDATA%\Compositor\Backups` and must stay outside the project folder.

| 项 | 值 |
| --- | --- |
| 路由 Route | `--` package（服务进程内；纯本地文件操作，不读内容也不需要编辑器） |
| 注册 Registered | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 Annotations | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 Required | `operation`；`create` 另需 `projectPath`，`restore` 另需 `backupPath` + `targetPath` |
| 类位置 | `EditorTools.ProjectBackup.cs` 的 `public static partial class EditorTools` |
| 入口 | `ProjectBackupTools()`、`IsProjectBackupTool(name)`、`CallProjectBackupAsync(arguments)` |
| 磁盘副作用 | `create` 新增一个文件夹并可能删旧备份；`list` 只读；`restore` **替换** `targetPath` |

> `create` 拍的是**磁盘上的**包，所以调用前先在 app 里保存；正在保存中的包会因为"加载不过"而让整次调用失败，
> 半成品会被清理掉、什么都不留。

### 69.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `operation` | string enum | **是** | — | `create` \| `list` \| `restore` | 大小写不敏感（`Trim()` + 小写）。 |
| `projectPath` | string | `create` **是** | — | 含 `manifest.json` 的绝对目录 | 要拍快照的包；相对路径被拒。 |
| `backupRootDir` | string | 否 | `%LOCALAPPDATA%\Compositor\Backups` | 绝对目录，**必须在工程目录之外** | 里程碑根目录；不存在时自动创建；`list` 指向不存在的目录返回空清单。 |
| `label` | string | 否 | 空 → `manual` | 最长 **120** 字符 | 里程碑名（如 `"Before the grade"`）：**原样**存进 `.backup.json`，文件夹名只保留字母、数字与单个连字符；空白视为未给。 |
| `maxRetainedBackups` | integer | 否 | `10` | **1 – 1000** | 保留的本工程备份数（含新建这份）；超出的**最旧**备份先删，不碰别的工程。 |
| `backupPath` | string | `restore` **是** | — | `list` 回的 `backupPath` 原值 | 要回滚的备份目录；替换目标前先验证它。 |
| `targetPath` | string | `restore` **是** | — | 绝对 `.comp` 目录 | 回滚到哪；不存在就创建、存在就替换。**不得**等于备份目录或包含它。 |

### 69.2 `create`：先备份，再动手

```json
{
  "tool": "editor_project_backup",
  "arguments": {
    "operation": "create",
    "projectPath": "C:\\work\\mv\\mv.comp",
    "label": "Before the grade"
  }
}
```

```json
{
  "tool": "editor_project_backup",
  "arguments": {
    "operation": "create",
    "projectPath": "C:\\work\\mv\\mv.comp",
    "backupRootDir": "D:\\backups\\compositor",
    "label": "pre-vfx-pass",
    "maxRetainedBackups": 25
  }
}
```

`create` 是"改大动作之前的一键保险"：调色、批量渲染、整片重定时之前各拍一张，之后随时能回到那一刻。

### 69.3 `list`：看清有哪些里程碑

```json
{
  "tool": "editor_project_backup",
  "arguments": { "operation": "list" }
}
```

```json
{
  "tool": "editor_project_backup",
  "arguments": { "operation": "list", "backupRootDir": "D:\\backups\\compositor" }
}
```

`count` 是清单长度、`validCount` 是其中**能回滚**的数量；`isValid:false` 的那条真的损坏了，`restore` 会拒绝它。

### 69.4 `restore`：整包回滚

```json
{
  "tool": "editor_project_backup",
  "arguments": {
    "operation": "restore",
    "backupPath": "C:\\Users\\me\\AppData\\Local\\Compositor\\Backups\\20261205-162501-118_pre-vfx-pass",
    "targetPath": "C:\\work\\mv\\mv.comp"
  }
}
```

回滚完要在 app 里**重新打开**工程（或 `open_project`）才能看到恢复后的状态；编辑器里未保存的改动不在保护范围内。

### 69.5 返回字段 / Reply

**`create`：** `tool`、`operation`、`backup{backupPath, label, createdUtc（ISO 8601，UTC）, totalBytes, layerCount,
isValid}`、`backupRootDir`、`maxRetainedBackups`、`note`。

**`list`：** `tool`、`operation`、`backupRootDir`、`count`、`validCount`、`backups[]`（同一套 entry 字段）、`note`。

**`restore`：** `tool`、`operation`、`targetPath`、`backupPath`、`restored{…}`（同一套 entry 字段）、`note`。

文件夹名形如 **`20261205-162501-118_pre-vfx-pass`**：UTC 时间戳（毫秒）+ 清洗过的标签；标签为空时是 `manual`。
同名已被占用时会追加 `-2`、`-3` 这样的数字后缀，所以同一毫秒的两次备份也不会互相覆盖。

### 69.6 拒绝条件 / Refusals

- `operation` 缺失或不认识；路径是相对路径（`-32602`）。
- `projectPath` 不是工程目录（没有 `manifest.json`）。
- `backupRootDir` 落在工程目录**内部**（会把备份塞进自己包里）。
- `create` 的包正在保存/读不出来，或复制出来的副本加载校验不过——失败会清理半成品，不保留坏备份。
- `restore` 的 `targetPath` 等于备份目录、或在备份目录里/包含备份目录（互相覆盖）。
- `restore` 的备份 `isValid:false`（损坏），或目标不可写（`-32000`）。
- `label` 超过 120 字符；`maxRetainedBackups` 不是整数或不在 1–1000。

### 69.7 典型组合 / Typical combinations

- **危险操作前**：`editor_project_backup create label:"before-grade"` → `editor_apply_film_lut` /
  `editor_apply_style_bundle` / `editor_reframe_aspect_ratio` → 不满意就 `restore`。
- **批量渲染前**：`create` → `editor_batch_render action:"run"` → 失败时 `list` 确认哪一版是好的 → `restore`。
- **交付存档**：`editor_project_manifest_sheet`（台账摘要）→ `editor_project_backup create
  label:"delivered-v1"` → `editor_export_video_hq`。
- **多机/多盘**：`backupRootDir` 指到另一块盘（必须在工程目录之外），`maxRetainedBackups` 按盘容量设。
- **审片回滚**：`timeline_notes` 记录"这一版被否" → `restore` 回上一个里程碑 → `list` 核对时间戳。

---

## §70 `editor_audio_speed` — 变速 / 倒放 / 循环 / 去静音 / Cue time shaping

**中文速查.** 一个本地 cue 需要的四种**时间手术**：变速（`speed`）、逐帧精确倒放（`reverse`）、无缝循环
（`loop`）、掐掉首尾静音（`trim_silence`）。作用于本地 `.wav`，不需要编辑器、不需要打开工程，每次只写**一个**
新文件到 `outputPath`，结果确定性（同输入同参数永远同样字节）。`speed` 用 `speedRatio`（0.25–4）重采样：
大于 1 更快更短、小于 1 更慢更长，**各声道读同一个源位置**，所以立体声不会漂移或左右互换；
`interpolation` 用 `cubic`（Catmull-Rom，持续音更顺，瞬态可能过冲）或 `linear`（更"实"）。`reverse` 逐帧倒放
**不交换左右声道**——这是把正放的镲、吸气、冲击倒成"吸进来"的方法。`loop` 平铺 `repeatCount` 次，每个接缝用
**等增益**权重交叉淡化 `crossfadeSec`，长度 = `frames × repeatCount − seam × (repeatCount − 1)`，`0` 就是硬接。
`trim_silence` 只去**首尾**静音（内部停顿保留），整条全静音会被**拒绝**而不是写一个空文件。

**English.** Four time moves on a local WAV — resample speed, frame-accurate reverse, crossfaded loop, and head/tail
silence trim — each a deterministic single pass that writes one 16-bit PCM RIFF/WAVE at the source's own rate and
channel width.

| 项 | 值 |
| --- | --- |
| 路由 Route | `--` package（服务进程内；**连包都不读**，只处理 WAV） |
| 注册 Registered | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 Annotations | `readOnlyHint=false`、`destructiveHint=false`、**`idempotentHint=true`**、`openWorldHint=false` |
| 必填 Required | `outputPath`、`inputPath`（两者都在 `required` 里，和 `operation` 无关） |
| 类位置 | `EditorTools.AudioSpeed.cs` 的 `public static partial class EditorTools` |
| 入口 | `AudioSpeedTools()`、`IsAudioSpeedTool(name)`、`CallAudioSpeedAsync(arguments)` |
| 磁盘副作用 | 写一个 WAV（目录自动创建，同名文件一次性替换） |

> `required` 是 `["outputPath","inputPath"]`，**不含 `operation`**：缺 `operation` 按 `speed` 处理。
> 这和 §68 的 `editor_audio_eq`（`required` 只有 `operation`）正好相反。

### 70.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `operation` | string enum | 否（schema 未列必填） | `speed` | `speed` \| `reverse` \| `loop` \| `trim_silence` | 大小写不敏感。 |
| `outputPath` | string | **是** | — | 可写路径 | 要写的 `.wav`；文件夹自动创建，同名文件被替换。 |
| `inputPath` | string | **是** | — | 存在的 `.wav` | 8/16/24/32-bit PCM 或 32-bit float，单/双声道，8–192 kHz；源速率与声道数保留。 |
| `speedRatio` | number | 否 | `1` | **0.25 – 4** | `speed`：播放速率。2 = 长度减半，0.5 = 加倍；长度 = `round(frames / speedRatio)`。其他操作忽略。 |
| `interpolation` | string enum | 否 | `cubic` | `cubic` \| `linear` | `speed`：帧间读取核。忽略大小写。 |
| `repeatCount` | integer | 否 | `2` | **1 – 1000** | `loop`：平铺几份；1 = 原样。整数读取器接受 `2.0`，拒绝 `2.5`。 |
| `crossfadeSec` | number | 否 | `0.02` | **0 – 10** | `loop`：每个接缝重叠多少秒；`0` = 直接拼接。 |
| `silenceThresholdDb` | number | 否 | `-46.02` | **−120 – 0** | `trim_silence`：某帧最响声道低于它就判静音（默认 = 线性 0.005）。 |

`speedRatio`、`repeatCount`、`crossfadeSec` 里与该操作无关的几个传了也不报错，只是不起作用。

### 70.2 四种操作 / The four operations

| 操作 | 一句话 | 注意 |
| --- | --- | --- |
| `speed` | 把 cue 拉快/拉慢，长度按 `round(frames / speedRatio)` 变 | 变慢时如果尾巴超过源，会**重复最后一帧**而不是补静音；变快会丢掉中间帧 |
| `reverse` | 逐帧倒放，左右声道不交换 | 长度、声道数、采样率都不变 |
| `loop` | 平铺 + 等增益交叉淡化接缝 | 相关素材的循环电平保持稳定，不会一接就"泵" |
| `trim_silence` | 只掐首尾静音，内部停顿保留 | 整条全静音被拒（不会写空文件） |

### 70.3 最小可运行调用 / Minimal calls

```json
{
  "tool": "editor_audio_speed",
  "arguments": {
    "outputPath": "C:\\work\\audio\\riser_slow.wav",
    "inputPath": "C:\\work\\audio\\riser.wav",
    "operation": "speed",
    "speedRatio": 0.6
  }
}
```

```json
{
  "tool": "editor_audio_speed",
  "arguments": {
    "outputPath": "C:\\work\\audio\\reverse_cymbal.wav",
    "inputPath": "C:\\work\\audio\\cymbal.wav",
    "operation": "reverse"
  }
}
```

```json
{
  "tool": "editor_audio_speed",
  "arguments": {
    "outputPath": "C:\\work\\audio\\bed_loop.wav",
    "inputPath": "C:\\work\\audio\\hit_2s.wav",
    "operation": "loop",
    "repeatCount": 8,
    "crossfadeSec": 0.05
  }
}
```

```json
{
  "tool": "editor_audio_speed",
  "arguments": {
    "outputPath": "C:\\work\\audio\\vo_trimmed.wav",
    "inputPath": "C:\\work\\audio\\vo_raw.wav",
    "operation": "trim_silence",
    "silenceThresholdDb": -50
  }
}
```

### 70.4 返回字段 / Reply

公共字段：`tool`、`operation`、`outputPath`、`inputPath`、`sampleRate`、`channels`、`bitsPerSample`（恒 `16`）、
`sourceFrames`、`sourceDurationSeconds`、`frames`、`durationSeconds`、`peak`、`peakDbfs`、`fileSizeBytes`、`note`。

| 操作 | 额外字段 |
| --- | --- |
| `speed` | `speedRatio`（四位小数）、`interpolation`（`cubic`/`linear`） |
| `reverse` | 无 |
| `loop` | `repeatCount`、`crossfadeSeconds`、`seamFrames`（实际交叉淡化帧数） |
| `trim_silence` | `silenceThresholdDbfs`、`silenceThresholdLinear`、`trimmedFrames`、`trimmedSeconds` |

`sourceFrames` 与 `frames` 并排出现，是为了让"变速/循环/去静音把长度改了多少"一眼可见。

### 70.5 拒绝条件 / Refusals

- `operation` 不认识；`inputPath`/`outputPath` 缺失或空白。
- 输入不是读取端接受的 WAV 布局、或文件不存在——`InvalidDataException` 被改写成 `-32602`
  （"路径写错"与"文件坏了"同码，与 §68 的 `editor_audio_eq` 一样）。
- `interpolation` 不是 `cubic`/`linear`；`repeatCount` 不是整数（`2.5` 会被拒）。
- `speedRatio`/`crossfadeSec`/`silenceThresholdDb` 非有限或越界（由库层校验，仍是 `-32602`）。
- `trim_silence` 的 cue 从到到尾都静音——拒绝，不写空文件。

### 70.6 典型组合 / Typical combinations

- **预告片 riser**：`editor_audio_speed speed speedRatio:0.6` → `editor_audio_eq preset:"air-sparkle"` →
  `editor_export_video_hq audioPath:…`。
- **反吸冲击**：`editor_synth_sfx` 出金属撞击 → `editor_audio_speed reverse` → 对齐切点帧。
- **两秒素材变铺底**：`editor_audio_speed loop repeatCount:16 crossfadeSec:0.05` →
  `editor_audio_ducking operation:"duck"`（人声压住它）。
- **口播去头尾**：`editor_audio_speed trim_silence silenceThresholdDb:-50` →
  `editor_audio_eq preset:"voice-clarity" limitCeilingDbfs:-0.5`。
- **卡点变速**：`editor_time_remap` 管画面节奏，`editor_audio_speed` 管音乐长度，两边对齐同一组帧号。

---

## §71 `editor_film_frame` — 电影画框与取景器 / Cinema frames and viewfinder HUD

**中文速查.** 四种"高频"画框/取景外观，每种都做成**普通可编辑图层**、每次调用**一次 Undo**，而且全部严格裁在
`[startFrame, endFrame)` 之内——窗口外的一帧画面和调用前完全一样。`cinema_letterbox`：2.39:1 宽银幕黑边，
从头两帧**合死**开始，在 `openFrames` 帧内**开**到宽银幕窗口，所以镜头是"拉开"而不是"切进"宽银幕；
画布本来就这么宽或更宽时**什么都不写**。`film_strip_35mm`：胶片基色边框 + 内侧一道更亮的压边 + 左右两列
**等距打孔**的齿孔，孔是**真的透出画面**。`polaroid_photo`：暖白拍立得相纸 + 更宽的下摆，可选在**下摆里**排
一行可编辑字幕。`camera_viewfinder`：四角括号 + 中心十字 + 可选红色 REC 点 + 旁边的标签文本。所有几何都按
**画布**解算（黑边高度由比例算、边框按短边比例、齿孔间距由孔数算），所以同一个调用在代理和交付母版上读起来一样。

**English.** Frame an open document with one of four high-frequency cinema looks — 2.39:1 scope letterbox with an
opening, perforated 35 mm border, instant-photo paper matte with a caption, and a camera REC finder HUD — authored
as ordinary editable layers, clipped strictly inside the window, published as exactly one Undo.

| 项 | 值 |
| --- | --- |
| 路由 Route | **内存文档**（`CallFilmFrameAsync(EditorDocument, JsonObject)`）——不读盘不写盘，宿主校验并保存 |
| 注册 Registered | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 Annotations | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 Required | `action`、`startFrame`、`endFrame`；`camera_viewfinder` 另需 `labelText` |
| 类位置 | `EditorTools.FilmFrame.cs` 的 `public static partial class EditorTools` |
| 入口 | `FilmFrameTools()`、`IsFilmFrameTool(name)`、`CallFilmFrameAsync(document, arguments)`、`ApplyFilmFrame(document, arguments)` |
| 磁盘副作用 | 无（宿主负责写盘）；回执里**没有** `saved`/`projectPath` |

> 需要先用 `open_project` 打开工程，**没有** `projectPath` 参数。`action` 区分大小写（`StringComparer.Ordinal`）。

### 71.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `action` | string enum | **是** | — | `cinema_letterbox` \| `film_strip_35mm` \| `polaroid_photo` \| `camera_viewfinder` | 四种外观之一，**大小写敏感**。 |
| `startFrame` | integer | **是** | — | **0 – 215999** | 外观出现的第一帧（含）。 |
| `endFrame` | integer | **是** | — | **2 – 216000** 且 `endFrame − startFrame ≥ 2` | 外观结束于**这一帧之前**（不含）；`endFrame` 这一帧本身不动。 |
| `targetAspect` | number | 否 | `2.39` | **1.0 – 4.0** | `cinema_letterbox`：遮到的宽银幕比例（2.35、1.85 也行）；画布已够宽则无需黑边。 |
| `animateOpen` | boolean | 否 | `true` | — | `cinema_letterbox`：`true` = 从合死开窗并保持到结尾；`false` = 静态黑边、不打关键帧。 |
| `openFrames` | integer | 否 | `18` | **1 – 240** | `cinema_letterbox`：开窗用多少帧，会被夹进片段长度内（很短的片段就是"立刻打开"）。 |
| `sprocketCount` | integer | 否 | `8` | **2 – 24** | `film_strip_35mm`：每侧齿孔数，沿画布高度等距排布。 |
| `frameColor` | number[3] | 否 | 暖近黑 | 每通道 **0 – 1** | `film_strip_35mm`：片基色 `[r, g, b]`（schema 写 `minItems/maxItems: 3`，读取端也接受 4 通道，第 4 个当 alpha）。 |
| `captionText` | string | 否 | — | 最长 **200** 字符 | `polaroid_photo`：写在下摆上的那行字；空白 = 只印相纸。**最小字号也排不下**时整次调用被拒。 |
| `borderFrac` | number | 否 | `0.06` | **0.01 – 0.25** | `polaroid_photo`：相纸边框占**短边**的比例，下摆是它的 **3.6 倍**。 |
| `labelText` | string | `camera_viewfinder` **是** | — | 1 – **24** 字符 | 取景器上那行标签，如 `REC` / `STBY`。 |
| `showRecDot` | boolean | 否 | `true` | — | `camera_viewfinder`：画不画红点；不画时标签移到括号内缩位置。 |

### 71.2 四种外观 / The four looks

| `action` | 生成什么 | 关键几何 |
| --- | --- | --- |
| `cinema_letterbox` | 上下两条**全不透明**黑边（`barTop` / `barBottom`） | 黑边高度由 `targetAspect` 与画布比例算出；`activeHeight = 画布高 − 2 × barHeight`；`animateOpen` 时打关键帧 |
| `film_strip_35mm` | 一个 `filmFrame` 图层：片基边框 + 内侧亮线 + 左右齿孔（孔真的透出画面） | 齿孔间距由 `sprocketCount` 等分；`frameColor` 只定片基色，透明度由图层不透明度给 |
| `polaroid_photo` | `paperFrame` + 可选 `caption` 文本层 | 边框 = `borderFrac` × 短边；下摆 = 边框 × 3.6 |
| `camera_viewfinder` | `hud` + `label` 文本层 | 四角括号、中心十字、可选红点；标签随红点位置移动 |

### 71.3 最小可运行调用 / Minimal calls

```json
{
  "tool": "editor_film_frame",
  "arguments": {
    "action": "cinema_letterbox",
    "startFrame": 0,
    "endFrame": 180
  }
}
```

```json
{
  "tool": "editor_film_frame",
  "arguments": {
    "action": "film_strip_35mm",
    "startFrame": 24,
    "endFrame": 96,
    "sprocketCount": 10,
    "frameColor": [0.09, 0.07, 0.06]
  }
}
```

```json
{
  "tool": "editor_film_frame",
  "arguments": {
    "action": "polaroid_photo",
    "startFrame": 120,
    "endFrame": 240,
    "captionText": "Kyoto, 06:12",
    "borderFrac": 0.08
  }
}
```

```json
{
  "tool": "editor_film_frame",
  "arguments": {
    "action": "camera_viewfinder",
    "startFrame": 0,
    "endFrame": 60,
    "labelText": "REC",
    "showRecDot": true
  }
}
```

静态宽银幕（不打开）：`{"action":"cinema_letterbox","startFrame":0,"endFrame":180,"animateOpen":false}`。

### 71.4 返回字段 / Reply

`tool`、`action`、`style`（库的外观名）、`window{startFrame, endFrame, frames, lastFrame}`、`canvas{width, height,
aspect}`、`layerCount`、`keyframeCount`、`layers[{role, id, name, box{x, y, width, height}}]`、`activeLayerId`、`note`；
按 action 另加一个几何块：

| action | 额外块 |
| --- | --- |
| `cinema_letterbox` | `letterbox{barHeight, targetAspect, activeHeight, animated}` |
| `film_strip_35mm` | `filmStrip{borderWidth, window{x,y,width,height}, sprocketCount, sprocketPitch}` |
| `polaroid_photo` | `polaroid{borderWidth, bottomBorder, window{x,y,width,height}, captioned}` |
| `camera_viewfinder` | `viewfinder{margin, stroke, armLength, recDot{shown, x, y, radius}}` |

几何数值统一保留两位小数。`layerCount` 为 0 只发生在一种情况：画布本来就已经是请求的宽高比或更宽，
`note` 会明说"什么都没写、也没有历史步骤"。

### 71.5 拒绝条件 / Refusals

- `action` 缺失或不是四个之一；`startFrame` 不在 0–215999；`endFrame` 不在 2–216000 或窗口不足 2 帧。
- `camera_viewfinder` 缺 `labelText`，或标签超过 24 字符；`captionText` 超过 200 字符。
- `targetAspect` 不在 1–4、`openFrames` 不在 1–240、`sprocketCount` 不在 2–24、`borderFrac` 不在 0.01–0.25。
- `frameColor` 不是 3（或 4）个 0–1 的数。
- 画布太小（短边 < 16、窗口 < 2、边框 < 3 像素）；字排不进下摆/取景器；图层或像素预算放不下；文档被锁。
- 所有拒绝都**什么都不写**，失败不会留下半个图层。

### 71.6 典型组合 / Typical combinations

- **宽银幕开场**：`editor_film_frame cinema_letterbox animateOpen:true openFrames:24` →
  `editor_cinema_flow cinema_scope_finish`（同一段宽银幕收尾）。
- **胶片回忆段**：`editor_analog_damage action:"film_grain_35mm"` → `editor_film_frame film_strip_35mm`。
- **拍立得卡片**：`editor_smart_crop apply_framing compositionMode:"center-hero"` →
  `editor_film_frame polaroid_photo captionText:"…"`。
- **伪纪录片**：`editor_film_frame camera_viewfinder labelText:"REC"` + `editor_camera_shake handheld`。
- **封面**：`editor_thumbnail_poster` → `editor_film_frame film_strip_35mm sprocketCount:12`。

---

## §72 `editor_audit_project_health` — 项目体检 / Project health audit

**中文速查.** 给打开的 `.comp` 打 0–100 健康分并列出所有发现；`autoFix:true` 时把**安全可修**的问题一次性
原子修好（不可达关键帧、不可能片段、越界调整层裁到所属镜头、空轨删除、无人依赖的死层删除），像素/特效/
可见时序一律不动。

**English.** Grade a package 0–100 with every finding listed; `autoFix:true` repairs only the safe ones in
one atomic save, leaving pixels, effects and visible timing untouched.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package |
| 注册 | ⚠️ 否 |
| 注解 | `false` / `false` / `false` / `false` |
| 必填 | 无 |

### 72.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `autoFix` | boolean | 否 | `false` | — | 修可安全修的问题并原子保存；`false` 时纯只读。 |

### 72.2 最小可运行调用 / Minimal call

```json
{ "tool": "editor_audit_project_health", "arguments": {} }
```

### 72.3 六个问题码 / The six issue codes

| `code` | 严重级 | 可自动修 | 含义（中 / en） |
| --- | --- | --- | --- |
| `UNCLIPPED_ADJUSTMENT_BLEED` | warning | 是 | 多镜头时间线上没有片段范围的模糊/调整层，效果会溢到所有镜头。 |
| `INVISIBLE_OR_ZERO_OPACITY_LAYER` | info/warning | 是（无人依赖时删） | 隐藏或 0 不透明度，任何帧都不出画。 |
| `OUT_OF_RANGE_KEYFRAMES` | error | 是 | 关键帧落在 `DurationFrames`（或源相对片段的自身上限）之外，含负帧。 |
| `OUT_OF_RANGE_CLIP` | error | 是 | 片段窗口在 0 之前开始、超过时间线或为空。 |
| `OVERSIZED_SURFACE_MEMORY` | warning | 否 | 图层表面 > 6 倍画布面积，渲染/导出可能吃爆内存。 |
| `EMPTY_ANIMATION_TRACK` | info | 是 | 轨道记录里什么都没有：无关键帧、无片段、无媒体、无网格。 |

### 72.4 返回字段 / Reply

| 字段 | 含义 |
| --- | --- |
| `tool`、`projectPath`、`autoFix` | 回显 |
| `fixedCount` | 实际修复条数（0 = 没有可安全修的） |
| `saved` | 是否发生过写盘 |
| `before` | 体检报告对象（见下） |
| `after` | 修复后的报告；未修复时为 `null` |
| `note` | 人类可读结论（含分数变化 `score -> score`） |

**报告对象字段：**

| 字段 | 含义 |
| --- | --- |
| `score` | 0–100（`MaxScore=100`，按发现扣分后夹取） |
| `grade` | `healthy`（≥90）/ `fair`（≥70）/ `poor` |
| `layerCount`、`keyframeCount` | 规模 |
| `estimatedMemoryBytes` | 估算解码内存（每图像素 4 字节 + 每蒙版像素 1 字节） |
| `issueCount`、`errorCount`、`warningCount`、`autoFixableCount` | 计数 |
| `issues[]` | 每项：`severity`（`error`/`warning`/`info`）、`code`、`layerId`、`layerName`、`message`、`autoFixable` |

### 72.5 修复语义 / Repair semantics

- `autoFix:true` 且 `before.AutoFixableCount > 0` 才动手；`fixedCount == 0` 时不写盘。
- 修复后仍会跑一次 `ProjectValidator.Validate`；校验不过就不写。
- 需要"编辑决策"的发现（例如超尺寸表面）只报告，不擅自动。

### 72.6 典型用法 / Typical usage

```json
{ "tool": "editor_audit_project_health", "arguments": { "autoFix": true } }
```

- **导出前的质检门**：先 `autoFix:false` 看 `before.issueCount`，再决定修不修，最后导出。
- **接手陌生工程**：先体检，再按 `code` 分类处理。

---

## §73 `editor_export_video_hq` — 成片导出 / Whole-timeline MP4 export

**中文速查.** 一次调用把已保存的 `.comp` 时间线渲染进 ffmpeg，输出 H.264/AAC MP4：并行批量渲染 + 流式喂给
ffmpeg（长片内存有界）、优先硬件编码（NVENC / AMF / QSV）失败自动回落 libx264、60fps 用**真子帧插值**而不是
重复帧、AE 快门角运动模糊（默认 140°）在每个片段边界断刀、可选本地 WAV/MP3/AAC 以 stream copy 混入。

**English.** Render a saved package straight into ffmpeg in one call: bounded memory, hardware encode with
a libx264 fallback, true 60 fps sub-frames, shutter-angle motion blur that never crosses a cut, and an
optional soundtrack muxed over a stream copy.

| 项 | 值 |
| --- | --- |
| 路由 | `--` package（服务进程内；**不需要**编辑器） |
| 注册 | ✅ 是 |
| 注解 | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 | `outputPath` |
| 前置 | `open_project` 或显式 `projectPath`；工程必须含时间线；画布每边 ≥2 像素；本机有 ffmpeg |

### 73.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `projectPath` | string | 否 | 已 `open_project` 的包 | 绝对 `.comp` 目录，含 `manifest.json` | 只读该包。Defaults to the opened project. |
| `outputPath` | string | 是 | — | 绝对路径，扩展名 `.mp4` | 目标文件；所在文件夹会自动创建；**已存在的同名文件会被替换**。 |
| `fps` | integer | 否 | `30` | 1–120 | 输出帧率；60 会计算半帧（真 60fps），不是重复帧。 |
| `shutterAngleDeg` | number | 否 | `140` | 0–360 | AE 快门角；`0` 只出锐利帧（无运动模糊）。 |
| `motionBlurSamples` | integer | 否 | `3` | 1–16 | 每输出帧平均的子帧数；快门区间跨切点的帧按锐利渲染。 |
| `audioPath` | string | 否 | — | 绝对路径且文件存在（WAV/MP3/AAC） | 以 stream copy 混入，不重编码视频。 |
| `crf` | integer | 否 | `17` | 0–51 | 质量；libx264 叫 CRF、NVENC 叫 CQ、AMF 叫 QP、QSV 是 global quality。 |
| `hardwareEncoder` | string enum | 否 | `"auto"` | `auto` \| `none` \| `nvenc` \| `amf` \| `qsv` | `auto` 依次探测 NVENC/AMF/QSV 取第一个能编此画布的；`none` 强制 libx264；指定项失败会静默回落 libx264。 |
| `maxThreads` | integer | 否 | `4` | 1–64 | 渲染并行度，同时是 libx264 的线程数。 |
| `batchSize` | integer | 否 | `8` | 1–64 | 一次渲染并流出的帧数，限制内存峰值。 |
| `ffmpegPath` | string | 否 | PATH → imageio_ffmpeg 常见安装位置 | 存在的可执行文件 | 显式指定 ffmpeg；给了不存在的路径会报错而不是回退。 |

### 73.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_export_video_hq",
  "arguments": { "outputPath": "C:\\work\\out\\final.mp4" }
}
```

### 73.3 60fps 硬件加速 + 混音 / 60 fps, hardware, with music

```json
{
  "tool": "editor_export_video_hq",
  "arguments": {
    "outputPath": "C:\\work\\out\\final_60fps.mp4",
    "fps": 60,
    "hardwareEncoder": "auto",
    "crf": 17,
    "shutterAngleDeg": 140,
    "motionBlurSamples": 3,
    "maxThreads": 8,
    "batchSize": 12,
    "audioPath": "C:\\work\\audio\\bgm.wav"
  }
}
```

### 73.4 返回字段 / Reply

| 字段 | 含义（中 / en） |
| --- | --- |
| `outputPath`、`projectPath` | 成品与源包 |
| `frames` | 编码帧数 = `round(时间线帧数 × 输出fps / 源fps)`，最小 1 |
| `fps` | 输出帧率 |
| `width`、`height` | 画面尺寸 |
| `durationSeconds` | 成品时长（秒） |
| `elapsedSeconds` | 墙钟耗时 |
| `fileSizeBytes`、`fileSizeMegabytes` | 成品大小 |
| `audioMuxed` | 是否混入了音轨 |
| `cutFrames` | 被运动模糊保护的切点数量 |
| `encoderUsed` | **实际**跑起来的编码器：`h264_nvenc` / `h264_amf` / `h264_qsv` / `libx264` |
| `effectiveFps` | 实际渲染效率 |
| `shutterAngleDeg`、`motionBlurSamples` | 回显 |

### 73.5 拒绝条件 / Refusals

- `outputPath` 为空、不是绝对路径、扩展名不是 `.mp4`。
- `projectPath` 指向的目录缺 `manifest.json`。
- 工程没有时间线（先在 `editor_timeline` 设置时长/帧率）、画布某边 < 2 像素。
- `fps`/`shutterAngleDeg`/`motionBlurSamples`/`crf`/`maxThreads`/`batchSize` 越界、`hardwareEncoder` 不认识。
- `audioPath` 非绝对或文件不存在。
- 找不到 ffmpeg（PATH 与 imageio_ffmpeg 都没有）。

### 73.6 与 `editor_media` 的 `export` 的区别 / Versus the live media export

| | `editor_export_video_hq` | `editor_media` `operation:"export"` |
| --- | --- | --- |
| 作用对象 | 离线 `.comp` 包 | 正在运行的编辑器里的文档 |
| 是否需要编辑器 | 否 | 是 |
| 硬件编码 | 有（nvenc/amf/qsv） | 不选硬件编码器 |
| 60fps 子帧插值 | 有 | 无此保证 |
| 快门运动模糊 | 有 | 无 |
| 音轨 | `audioPath` 外部混入 | 用时间线里的音频片段 |
| 进度 | 同步返回最终结果（stderr 打进度） | 立即返回 `requestId`，轮询 `editor_state.mediaExport` |

---

> **第 28–29 波扫描说明 / Waves 28–29 scan note.** 这一版在 16:45 那次扫描之后，又把第 28–29 波落地的
> `EditorTools.MotionEcho.cs` → `editor_motion_echo`（16:51）收进 **§74**；它同样**尚未接入 `Program.cs`**（见 §2）。
> 为了让 §6–§74 与工具文件继续一一对应，§74 之后的章节号整体后移一位：原来的"端到端五步链"起现在是
> §76–§82（§75 是 live 的 `editor_cinema_flow`）。复核方式与其余工具相同，见 §81.1。

## §74 `editor_motion_echo` — 残影与拖尾 / Echo and afterimage trails

**中文速查.** 一次调用把**一个会动的图层**变成 AE 式残影：`timeEcho` 是经典 Echo——N 份延迟、逐份变淡的副本，
片段的**时间窗和每一条关键帧**一起整体后移，所以整摞副本重放的是同一条运动的"稍晚一点点"，读起来是一条平滑的
运动拖影；`chromaticGhost` 是赛博 / AMV 版——晚 `frameDelay` 帧的红副本与晚 `2 × frameDelay` 帧的青副本，红只留红通道、青只留绿+蓝，
运动过的地方就朝外长出彩色描边；`zoomBurst` 是冲击波——N 圈以同一中心放大、逐圈变暗的环，共用源片段，既不延迟
也不位移。三种 trail 都只写**普通图层字段与时间线本来就播的动画轨**，所以每一份残影都能继续逐帧编辑；整摞副本是
**一个** automation 步骤，编辑器里一次 Undo 全撤。源图层的片段、关键帧、摆放和像素一个都不动，时间线总时长
**永远不被改写**。`save:false` 只算 + 校验，不落盘。

**English.** One call turns one moving layer of a saved `.comp` package into an After Effects class echo /
afterimage trail: a delayed fading echo stack, a red/cyan chromatic ghost pair, or an expanding zoom burst —
without a running editor. Only ordinary layer fields and the animation tracks the timeline already plays are
written, the whole stack is one atomic edit, and the source layer's clip, keys, placement and pixels stay
untouched.

| 项 | 值 |
| --- | --- |
| 路由 Route | `--` package（自己读包、自己原子写回；**不**回落到 `open_project` 打开的包） |
| 注册 Registered | ⚠️ 否（`Program.cs` 未接入；见 §2） |
| 注解 Annotations | `readOnlyHint=false`、`destructiveHint=false`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 Required | `action`、`projectPath`、`layerId` |
| 额外约束 | schema 写死 `additionalProperties: false`——多传一个未知键就超出契约 |
| 类位置 | `EditorTools.MotionEcho.cs` 的 `public static partial class EditorTools` |
| 入口 | `MotionEchoTools()`、`IsMotionEchoTool(name)`、`CallMotionEchoAsync(arguments)` |
| 磁盘副作用 | `save=true` 时原子写包（带摘要守卫）；`save=false` 什么都不写 |

> `action` 区分大小写（`StringComparer.Ordinal`）。`projectPath` 必须是含 `manifest.json` 的**包目录本身**，
> 不是工程的父目录。所有参数都在**运行期**逐个校验，schema 里的 `enum`/`minimum`/`maximum` 只是声明。

### 74.1 参数表 / Parameters

| 参数 Field | 类型 Type | 必填 Req | 默认 Default | 范围 Range | 说明（中 / en） |
| --- | --- | --- | --- | --- | --- |
| `action` | string enum | **是** | — | `timeEcho` \| `chromaticGhost` \| `zoomBurst` | 三种残影之一，**大小写敏感**。Which trail. |
| `projectPath` | string | **是** | — | 含 `manifest.json` 的绝对目录 | 要加残影的包。Package folder to trail. |
| `layerId` | string (uuid) | **是** | — | `get_project_state` 里的图层 UUID | 被复制的运动图层。The moving layer. |
| `echoCount` | integer | 否 | `4` | **1 – 24** | `timeEcho`：加几份副本。Echo copies. |
| `frameDelay` | integer | 否 | `2` | **1 – 60** | `timeEcho`：第 i 份晚 `i × frameDelay` 帧；`chromaticGhost`：红晚 1 份、青晚 2 份。 |
| `decayFactor` | number | 否 | `0.65` | **0.05 – 1** | `timeEcho`：每份保留上一份不透明度的比例；1 = 一样亮的一摞。 |
| `opacity` | number | 否 | `0.45` | **0.01 – 1** | `chromaticGhost`：每份分离色副本的不透明度。 |
| `copyCount` | integer | 否 | `4` | **1 – 24** | `zoomBurst`：加几圈冲击环。Rings. |
| `scaleStep` | number | 否 | `0.08` | **0.01 – 2** | `zoomBurst`：第 i 圈是源尺寸的 `1 + i × scaleStep` 倍。 |
| `startOpacity` | number | 否 | `0.5` | **0.01 – 1** | `zoomBurst`：最内圈的不透明度，外圈每圈乘 `0.82`。 |
| `save` | boolean | 否 | `true` | — | `false` = 只在 detached draft 里算完并校验，不写盘。Dry run. |

**每个字段只对它的 action 生效**：`echoCount`/`decayFactor` 只被 `timeEcho` 读，`opacity` 只被
`chromaticGhost` 读，`copyCount`/`scaleStep`/`startOpacity` 只被 `zoomBurst` 读，`frameDelay` 被
`timeEcho` 与 `chromaticGhost` 共读。传了不相关字段**不报错也不起作用**，所以别用"没报错"判断它生效了。

### 74.2 三种 trail / The three trails

| `action` | 生成什么 | 关键规则 |
| --- | --- | --- |
| `timeEcho` | `echoCount` 份副本，名为 `{源名} echo 1…N` | 第 i 份的窗口与**每一条关键帧**整体后移 `i × frameDelay` 帧；不透明度 = 源图层不透明度 × `decayFactor^i` |
| `chromaticGhost` | 两份，名为 `{源名} chroma red`（晚 `frameDelay`）与 `{源名} chroma cyan`（晚 `2 × frameDelay`） | 各按 `opacity`；红只留红通道（G/B 归零），青只留绿+蓝（R 归零）；像素是**克隆出来的新表面**，源图层的图像不被改 |
| `zoomBurst` | `copyCount` 圈，名为 `{源名} burst 1…N` | **不延迟**（共用源片段）；第 i 圈以源图层中心放大 `1 + i × scaleStep` 倍，不透明度 = `startOpacity × 0.82^(i-1)` |

通道分离在**预乘 alpha** 下进行：把某个通道清零只会把它的值压向 0，所以分离后的像素仍然自洽（这也是库里
`TintGhost` 先克隆表面再改通道的原因——就地改会把源图层一起染掉）。

### 74.3 最小可运行调用 / Minimal calls

```json
{
  "tool": "editor_motion_echo",
  "arguments": {
    "action": "timeEcho",
    "projectPath": "C:\\work\\amv.comp",
    "layerId": "6F0F5A4E-3C2B-4E8F-9A57-1D2C3B4A5E6F"
  }
}
```

```json
{
  "tool": "editor_motion_echo",
  "arguments": {
    "action": "chromaticGhost",
    "projectPath": "C:\\work\\amv.comp",
    "layerId": "6F0F5A4E-3C2B-4E8F-9A57-1D2C3B4A5E6F",
    "frameDelay": 2,
    "opacity": 0.5
  }
}
```

```json
{
  "tool": "editor_motion_echo",
  "arguments": {
    "action": "zoomBurst",
    "projectPath": "C:\\work\\amv.comp",
    "layerId": "6F0F5A4E-3C2B-4E8F-9A57-1D2C3B4A5E6F",
    "copyCount": 6,
    "scaleStep": 0.12,
    "startOpacity": 0.6
  }
}
```

试跑（先看会生成什么再落盘）：`{"action":"timeEcho","projectPath":"C:\\work\\amv.comp","layerId":"…","save":false}`。

### 74.4 返回字段 / Reply

| 字段 | 含义（中 / en） |
| --- | --- |
| `tool` | 恒为 `"editor_motion_echo"` |
| `action` | 回显传入的 action |
| `projectPath` | 回显的包路径 |
| `sourceLayerId`、`sourceLayerName` | 被复制的源图层（小写 UUID 与名字） |
| `sourceWindow` | 源片段窗口 `{inFrame, outFrame}`（源图层没有轨道时是整条时间线） |
| `ghostCount` | 本次新增的残影图层数 |
| `ghosts[]` | 每份残影：`layerId`、`name`、`opacity`、`inFrame`、`outFrame`、`offsetFrames`、`width`、`height` |
| `layerCount` | 写完后的工程总图层数 |
| `timeline` | `{exists, durationFrames, framesPerSecond, loop, trackCount}`；没有时间线时是 `{exists:false}` |
| `saved` | `save` 参数的回显——`false` 表示这次只算了草稿 |
| `note` | 固定文案：写盘成功说明"整个 trail 是一个 automation 步骤，一次 Undo 全撤"；`save:false` 说明什么都没写 |

`offsetFrames` = 该份残影的 `inFrame` 减去源图层的 `inFrame`：`timeEcho` 是 `i × frameDelay`，
`chromaticGhost` 是 `frameDelay` 与 `2 × frameDelay`，`zoomBurst` 恒为 `0`。

### 74.5 内部规则（写死，不用猜）/ Fixed behavior

- 顺序：复制源图层 → 改名 → 写不透明度 →（`zoomBurst` 缩放摆放）→（`chromaticGhost` 分离通道）→
  延迟窗口与关键帧。任何一步被拒都整次不提交，所以不会留下"半个 trail"。
- 延迟：`inFrame += delay`，`outFrame = min(outFrame + delay, 时间线总帧数)`；被推出时间线末尾的关键帧
  **直接丢掉**（它们本来就不在成片里）。时间线总帧数不变。
- 原生媒体片段（轨道的 `ContentOffsetFrames` 不为空）**不移动关键帧**，只滑片段窗口，并把
  `FadeInFrames`/`FadeOutFrames` 夹进新窗口长度内——片段窗口本身已经重放了同一段素材。
- 工程原本没有时间线时，先建一条默认时间线：**120 帧 @ 24 fps、`loop: true`**，延迟的片段才有地方落。
- 预算（全部在写入前算清）：图层数 + 副本数 ≤ `Limits.MaxLayers`（10000）；关键帧总数 + 源轨键数 × 副本数
  ≤ `ProjectTimeline.MaxKeyframes`（40000）；像素预算 `Limits.DocumentPixelBudget`；每个缩放后的环都必须仍是
  合法的 `LayerTransform`（以自身中心放大）。
- 起名：`{源名} echo 1`／`{源名} burst 1`／`{源名} chroma red|cyan`；重名时追加 ` 2`、` 3`…，
  所以同一个 trail 跑两次不会出现两个同名图层。
- 摘要守卫：读包前先 `ProjectStore.ComputeDigest`，写回时带 `expectedDiskDigest`；别的写入者改过盘就拒绝
  覆盖（`-32000`，见 §3.5 与 §79）。

### 74.6 拒绝条件 / Refusals

- `action` 缺失或不是三个之一；`projectPath` 不是含 `manifest.json` 的目录；`layerId` 不是 GUID 或找不到该图层。
- 源图层不合格：文件夹/分组、调整层、web scene、没有像素（`imageFile` 为空）、摆放无效、被锁定（结构锁或位置锁任一）。
- 参数越界：`echoCount`/`copyCount` 不在 1–24、`frameDelay` 不在 1–60、`decayFactor` 不在 0.05–1、
  `opacity`/`startOpacity` 不在 0.01–1、`scaleStep` 不在 0.01–2。
- **最晚的那份会落在镜头之外**（`源 inFrame + 最长延迟 ≥ 时间线总帧数`）：宁可拒绝，也不静默裁掉。
- 预算不够：图层数、关键帧数、像素预算，或缩放后的环放不进合法摆设。
- `chromaticGhost` 时源图层没有可分离的图像表面（`snapshot.Images` 里没有它）。
- 摘要守卫发现磁盘被别的写入者改过（`-32000`），或包本身读不出/校验不过。
- 所有拒绝都**什么都不写**：预算与几何在真正改动前就全部算清，然后在一个 automation draft 里一次写完；
  任何一份不合法就整体不提交，不会留下"半个 trail"。

### 74.7 典型组合 / Typical combinations

- **打击拖影**：`editor_camera_shake`（冲击镜头打底）→ `editor_motion_echo timeEcho echoCount:6 frameDelay:2 decayFactor:.6`。
- **赛博 / AMV**：`editor_motion_echo chromaticGhost opacity:.5` → `editor_neon_stroke` 再补一层霓虹外光。
- **冲击波**：`editor_motion_echo zoomBurst copyCount:6 scaleStep:.12 startOpacity:.6` →
  `editor_optical_flare`（光条压在扩散环上）。
- **速度冲刺**：`editor_motion_path`（弧线飞行）→ `editor_motion_echo timeEcho frameDelay:1`（每帧一份）。
- **先试跑**：`save:false` 看 `ghosts[].offsetFrames` 与 `layerCount`，确认延迟没撞到镜头末尾再落盘。

---

## §75 `editor_cinema_flow` — 导演编排 / CinemaFlow director actions

**中文速查.** 一次调用落一个 AE 级电影动作（一个 Undo，**不做电视广告式全屏白闪**）。18 个 `action`；
每个 action 只读自己的字段。**关键：schema 里的字段名是"复用槽位"**——同一个 `halfFrames` 在不同 action 里
可能是"切点半宽"、"转场时长"、"射线数"或"条纹数"。§75.3 是逐 action 的精确对照表，照它写就不会错。

**English.** One CinemaFlow primitive per call on the live document, one Undo, no TV-ad white flash. The
18 actions share field *slots*; §75.3 maps each slot to its real meaning and code default per action.

| 项 | 值 |
| --- | --- |
| 路由 Route | `live`（命名管道；需要编辑器在跑） |
| 注册 Registered | ✅ 是 |
| 注解 Annotations | `readOnlyHint=false`、`destructiveHint=true`、`idempotentHint=false`、`openWorldHint=false` |
| 必填 Required | `action` + 该 action 需要的图层/帧字段 |
| 隐式参数 | `appPid`（可选）、`documentToken`、`revision`（改动型必填） |

### 75.1 参数表 / Parameters（schema 全集）

| 参数 Field | 类型 Type | 说明（中 / en） |
| --- | --- | --- |
| `action` | string enum | 18 个动作之一（严格小写）。 |
| `text` | string | `title_3d_perspective` 的标题文字。 |
| `layerId` | string | 主图层 UUID（多数 action 必填）。 |
| `targetLayerId` | string | 第二图层 UUID（入场层 / 前景窗框 / 变形目标）。 |
| `startFrame` | integer | 起始帧（含）。 |
| `endFrame` | integer | 结束帧（多数 action 是**不含**；见 §75.3）。 |
| `cutFrame` | integer | 切点中心帧（部分 action 当作"引爆/淹没"帧）。 |
| `peakFrame` | integer | 眼睛高光的峰值帧。 |
| `halfFrames` | integer | 切点/峰值半宽——**也被复用为时长、射线数、条纹数**。 |
| `flowMode` | string enum | `zoom_in` \| `zoom_out` \| `whip_left` \| `whip_right` \| `dolly_rise`。 |
| `intensity` | number | 流强度（schema 描述 0.2–2.0）——**也被复用为条宽比例**。 |
| `addTransitionBlur` | boolean | 在 `endFrame` 加 5 帧干净光学变焦模糊。 |
| `zoomIn` | boolean | `true` 推近匹配剪辑，`false` 拉远。 |
| `moveLeft` | boolean | `true` 左向甩镜/扫过，`false` 右向。 |
| `sweepPx` | number | 视差扫过像素——**也被复用为"右眼 X"**。 |
| `depthRatio` | number | 前景相对背景的视差倍数 1.2–4.0——**也被复用为"右眼 Y"**。 |
| `letterboxPx` | integer | 上下宽银幕黑边高度（像素）。 |
| `grainAmount` | number | 35mm 颗粒量（schema 描述 0–50）。 |
| `bloomStrength` | number | 克制的高光泛光（schema 描述 0–2）。 |
| `eyeX`、`eyeY` | number | 归一化眼部坐标 0–1——**也复用为地平线、分割线 X**。 |
| `radiusPx` | number | 眼部高光半径（像素）。 |
| `pumpScale` | number | 节拍微泵缩放。 |
| `tiltDeg` | number | 交替荷兰角——**也复用为条倾角**。 |
| `beatFrames` | array of integer | 节拍帧列表（非空）。 |

### 75.2 最小可运行调用 / Minimal call

```json
{
  "tool": "editor_cinema_flow",
  "arguments": {
    "action": "speed_graph_flow",
    "layerId": "6f1c2d34-8a90-4b1e-9c77-2c5b1e9a0f11",
    "startFrame": 0,
    "endFrame": 45,
    "flowMode": "zoom_in",
    "intensity": 1.0,
    "addTransitionBlur": true,
    "appPid": 12345,
    "documentToken": "<token from the latest editor_state>",
    "revision": 42
  }
}
```

### 75.3 18 个 action 的精确字段与代码默认值 / Per-action fields and code defaults

这张表来自 `EditorAutomation.CinemaFlow.cs` 的 `ApplyCinemaFlow`——是**实现**，不是描述。

| # | `action` | 必填字段 | 其它字段（代码默认） | 复用说明（中 / en） |
| --- | --- | --- | --- | --- |
| 1 | `speed_graph_flow` | `layerId` | `startFrame`=0、`endFrame`=start+45、`flowMode`=`"zoom_in"`、`intensity`=1.0、`addTransitionBlur`=true | 经典 AE 速度图推拉/甩镜。 |
| 2 | `match_cut_zoom` | `layerId`、`targetLayerId` | `cutFrame`=30、`halfFrames`=8、`zoomIn`=true | `layerId` 出镜、`targetLayerId` 入镜；`cutFrame` 是切点。 |
| 3 | `match_cut_whip_pan` | `layerId`、`targetLayerId` | `cutFrame`=30、`halfFrames`=7、`moveLeft`=true | 同上，改为甩镜横移。 |
| 4 | `parallax_window` | `layerId`、`targetLayerId` | `startFrame`=0、`endFrame`=start+45、`sweepPx`=260、`depthRatio`=2.2 | `layerId`=背景、`targetLayerId`=前景窗框。 |
| 5 | `cinema_scope_finish` | — | `startFrame`=0、`endFrame`=可省略（`null` 表示到时间线末）、`letterboxPx`=68、`grainAmount`=14、`bloomStrength`=0.60 | 宽银幕收尾套装。 |
| 6 | `crimson_eye_glint` | — | `eyeX`=0.5、`eyeY`=0.45、`peakFrame`=15、`halfFrames`=6、`radiusPx`=180 | 猩红眼部高光。 |
| 7 | `beat_pulse_chain` | `layerId`、`beatFrames`（非空） | `pumpScale`=1.12、`tiltDeg`=2.5 | 按给定节拍帧做缩放泵+荷兰角。 |
| 8 | `star_void_detonation` | — | `startFrame`=0、`cutFrame`=start+24（引爆帧）、`endFrame`=start+44 | 星空虚空爆裂。 |
| 9 | `foreground_sweep_wipe` | — | `cutFrame`=44、`halfFrames`=10（这是**时长**）、`moveLeft`=true（左→右） | 前景扫过擦除。 |
| 10 | `pop_cutout_impact` | `layerId` | `startFrame`=82、`endFrame`=104 | 打击弹出。 |
| 11 | `silhouette_color_flip` | `layerId` | `startFrame`=104、`cutFrame`=152（翻转帧）、`endFrame`=181 | 剪影换色。 |
| 12 | `perspective_sunburst_floor` | — | `startFrame`=0、`endFrame`=start+45、`eyeY`=0.24（**地平线**）、`halfFrames`=14（这是**射线数**） | 透视放射地板。 |
| 13 | `slanted_crimson_bars` | — | `startFrame`=0、`endFrame`=start+45、`intensity`=0.13（这是**条宽比例**）、`tiltDeg`=-4.5（**斜度**，可为负） | 斜向猩红条。 |
| 14 | `crimson_stripe_backdrop` | — | `startFrame`=0、`endFrame`=start+30、`halfFrames`=5（这是**条纹数**）、`tiltDeg`=-13.0（**角度**） | 猩红条纹背景板。 |
| 15 | `crimson_silhouette_flood` | — | `startFrame`=0、`cutFrame`=start+30（淹没帧）、`endFrame`=flood+30 | 剪影被猩红淹没。 |
| 16 | `title_3d_perspective` | — | `text`=`"THE BOYS"`、`startFrame`=0、`endFrame`=start+30 | 3D 透视标题卡。 |
| 17 | `jagged_lightning_split` | — | `startFrame`=0、`endFrame`=start+30、`eyeX`=0.34（**分割线 X**） | 锯齿闪电分割。 |
| 18 | `dual_laser_eyes` | — | `eyeX`=0.46、`eyeY`=0.36、`sweepPx`=0.54（**右眼 X**）、`depthRatio`=`eyeY`（**右眼 Y**，默认同左眼高度）、`startFrame`=0、`endFrame`=start+24、`radiusPx`=115 | 双眼激光。 |

> **为什么必须看这张表**：schema 的 `halfFrames` 描述是"Half-span frames around cut/peak"，
> 但 #9 用它当转场**时长**、#12 当**射线数**、#14 当**条纹数**；`sweepPx` 描述是"Parallax sweep in
> pixels"，但 #18 拿它当**右眼 X**（0–1）；`intensity` 描述是"Flow intensity 0.2..2.0"，但 #13 用它当
> **条宽比例**（默认 0.13，本来就不在 0.2–2.0 里）。`IntArg`/`DoubleArg` 只做类型读取、不做范围校验，
> 真正校验发生在各 `*Library`/`*PresetLibrary` 里。
>
> **English:** the schema descriptions describe slot #1's use. For #9/#12/#13/#14/#18 the same slot means
> something else entirely (a duration, a count, a fraction, or a coordinate). Values outside the advertised
> range are legal when the action reinterprets the slot.

### 75.4 批量与别名 / Batch and aliases

`EditorAutomation.ApplyCommand` 也认 `editor_cinema_flow`，所以它**可以**放进 `editor_batch.commands`
（整批仍是一个 Undo）。但两点注意：

- `editor_batch` 的**工具描述没有**把 cinema_flow 列进支持列表——想稳就单独调用。
- `as:"别名"` 只对**返回了图层**的 action 有效；#8 `star_void_detonation` 与 #18 `dual_laser_eyes`
  返回 `null`，给它们起别名会让整批失败。

### 75.5 返回 / Reply

成功时返回编辑器状态（`editor_state` 形状），失败返回 `isError:true` 的文本结果，message 形如
`Could not apply match_cut_zoom.` 或 `editor_cinema_flow requires a valid UUID for 'layerId'.`

### 75.6 拒绝条件 / Refusals

- 缺 `action`、`action` 不认识（`Unknown editor_cinema_flow action '…'.`）。
- 该 action 需要 UUID 但 `layerId`/`targetLayerId` 不是合法 UUID。
- `beat_pulse_chain` 的 `beatFrames` 缺失或为空。
- 目标图层/范围不被对应 PresetLibrary 接受（例如区间越界、图层类型不支持）。
- live 层：`documentToken`/`revision` 过期 → 拒绝并提示重读 `editor_state`。

---

## §76 端到端五步链 / The 5-step director chain

**场景 / Scenario.** 手上只有三样东西：`storyboard.json`（分镜）、`bgm.wav`（BGM）、`lyrics.srt`（歌词）。
要产出：**自动卡点 + 漫画特效 + 60fps 硬件加速**的成片 MP4。

### 76.0 先认清能力边界 / Know the boundary first

| 你以为有 | 实际有没有 | 怎么办 |
| --- | --- | --- |
| MCP 能分析 WAV 得到 BPM | ❌ **没有**。服务端没有音频分析工具；`AudioBeatDetector`/`AudioBeatSyncLibrary` 只存在于 app 与 Core，未通过 MCP 暴露 | 在 app 的 Beat Ruler 里分析一次，或让 agent 自带工具/耳朵定 BPM，然后填 `beatsPerMinute` |
| "自动卡点"= 自动对 WAV | ⚠️ 半自动：`editor_assemble_storyboard` 的 `beatsPerMinute` + `beatOffsetFrames` + `shots[].beatSync` 会按 BPM 网格加节拍强调；BPM 与首拍帧要你给 | 给出准确 BPM；第一拍不在 0 帧时填 `beatOffsetFrames` |
| MCP 能新建空工程 | ❌ **没有**。`open_project` 要求目录里已有 `manifest.json` | 先在 app 里新建工程并保存，或复制一个空白 `.comp` |
| MCP 能合成音效 | ✅ **有**，但只合成（`editor_synth_sfx`），不做节拍检测 | 用它在已知拍点上放冲击音，BPM 仍要外部给 |

**卡点帧公式（可直接算）/ Beat grid:**
`frame(b) = round(beatOffsetFrames + b × (fps × 60 / beatsPerMinute))`

例：`fps=60`、`bpm=128`、`beatOffsetFrames=0` → 每拍 28.125 帧 → 节拍帧
`0, 28, 56, 84, 112, 141, 169, 197 …`

帧 → 毫秒（给 `editor_synth_sfx` 用）：`ms = 帧 / fps × 1000`。

### 76.1 Step 1 — 打开工程 / Open the package

```json
{ "tool": "open_project", "arguments": { "path": "C:\\work\\mv\\mv.comp" } }
```

中文：`path` 是 `.comp` **目录**（里面有 `manifest.json`），不是单独的 json 文件。
English: pass the `.comp` folder, and keep `projectPath` implicit for the rest of the chain.

### 76.2 Step 2 — 铺分镜 + 卡点网格 / Lay the shots on the beat grid

3 个镜头 × (48 + 60 + 72) = **180 帧** = 3.0 s @60fps；128 BPM 的节拍落在 0/28/56/84/112/141/169 帧。

```json
{
  "tool": "editor_assemble_storyboard",
  "arguments": {
    "width": 1920,
    "height": 1080,
    "fps": 60,
    "beatsPerMinute": 128,
    "beatOffsetFrames": 0,
    "addFilmGrain": true,
    "shots": [
      { "name": "OPEN", "imagePath": "C:\\work\\plates\\open.png",  "durationFrames": 48,
        "motionStyle": "dolly_rise", "motionIntensity": 1.15,
        "transitionIn": "flash",     "overlayVfx": "sunburst",  "beatSync": true },
      { "name": "HERO", "imagePath": "C:\\work\\plates\\hero.png",  "fallbackColor": "#120A10",
        "durationFrames": 60, "motionStyle": "zoom_in", "motionIntensity": 1.4,
        "transitionIn": "chromatic_split", "overlayVfx": "dual_laser", "beatSync": true },
      { "name": "WIDE", "imagePath": "C:\\work\\plates\\wide.png",  "durationFrames": 72,
        "motionStyle": "whip_left", "motionIntensity": 0.9,
        "transitionIn": "sweep_wipe", "overlayVfx": "slanted_bars", "beatSync": false }
    ],
    "save": true
  }
}
```

中文：先 `save:false` 试一次看 `totalFrames` / `layerCount`，确认后改 `true` 再跑一遍同样的 payload
（该工具是增量的，试跑不会留下任何东西）。

### 76.3 Step 3 — 漫画特效压在指定镜头 / Comic overlay on one shot

给 HERO 镜头（帧 48–107）加日式集中线，中心略偏人物头部：

```json
{
  "tool": "editor_manga_overlay",
  "arguments": {
    "effect": "radialSpeedLines",
    "startFrame": 48,
    "endFrame": 108,
    "centerX": 0.52,
    "centerY": 0.38,
    "lineCount": 96,
    "innerClearRadius": 0.30,
    "color": { "red": 0.97, "green": 0.97, "blue": 1.0 },
    "save": true
  }
}
```

可选叠加（同一帧的打击切 + 统一色调）：

```json
{
  "tool": "editor_glitch_transition",
  "arguments": { "action": "whip_zoom_flash", "cutFrame": 108, "durationFrames": 10,
                 "accentColor": [1.0, 0.18, 0.12], "save": true }
}
```

```json
{
  "tool": "editor_synth_sfx",
  "arguments": {
    "operation": "timeline",
    "outputPath": "C:\\work\\audio\\sfx_track.wav",
    "totalDurationSec": 3.0,
    "events": [
      { "kind": "subBassDrop",    "atMilliseconds": 0,    "gain": 1.0, "seed": 11 },
      { "kind": "metallicImpact", "atMilliseconds": 800,  "gain": 0.9, "seed": 13 },
      { "kind": "whipWhoosh",     "atMilliseconds": 1800, "gain": 0.8, "seed": 12 }
    ]
  }
}
```

### 76.4 Step 4 — 歌词按 BGM 对齐 / Align the lyrics

```json
{
  "tool": "editor_import_lyrics",
  "arguments": {
    "filePath": "C:\\work\\lyrics\\lyrics.srt",
    "style": "CinemaBilingual",
    "offsetSeconds": 0.0,
    "save": true
  }
}
```

中文：`offsetSeconds` 就是"歌词整体相对画面第一帧早/晚多少秒"。先 `save:false` 看回显
`firstFrame`/`lastFrame` 是否落在 0–180 帧里；超出会**自动加长时间线**（不是报错）。
English: negative offsets clip at frame 0 instead of dropping the cue; the timeline only grows.

### 76.5 Step 5 — 60fps 硬件加速导出 / Export 60 fps with the soundtrack

```json
{
  "tool": "editor_export_video_hq",
  "arguments": {
    "outputPath": "C:\\work\\out\\mv_final_60fps.mp4",
    "fps": 60,
    "hardwareEncoder": "auto",
    "crf": 17,
    "shutterAngleDeg": 140,
    "motionBlurSamples": 3,
    "maxThreads": 8,
    "batchSize": 12,
    "audioPath": "C:\\work\\audio\\bgm.wav"
  }
}
```

中文：看回执里的 `encoderUsed` 才知道到底用了哪种硬件编码（`auto` 可能回落 `libx264`）；
`frames` 应为 `round(时间线帧数 × 60 / 时间线fps)`。English: `encoderUsed` names the encoder that
really ran; a fallback is a success, not an error.

> 想同时带 BGM 与音效，就把两条 WAV 在外部混成一条，再作为 `audioPath` 传入；
> `editor_export_video_hq` 只接受**一个**音轨文件。

### 76.6 可选 Step 6 — 导出前质检 / Optional QC gate

```json
{ "tool": "editor_audit_project_health", "arguments": { "autoFix": false } }
```

`before.issueCount == 0` 或只剩不可自动修的问题（如 `OVERSIZED_SURFACE_MEMORY`）时再导出；
需要清理时用 `{"autoFix": true}`。

### 76.7 五步全景 / The whole chain at a glance

```text
open_project(path)
  └─ editor_assemble_storyboard(width, height, fps:60, beatsPerMinute, shots[], addFilmGrain)
       └─ editor_manga_overlay(effect, startFrame, endFrame, …)      ← 也可换成 motion_graphics / optical_flare
            └─ editor_glitch_transition(action, cutFrame)             ← 打击切（可选，可多条）
       └─ [editor_apply_film_lut(projectPath, layerId, preset)]       ← 统一色调（可选）
       └─ editor_synth_sfx(operation:"timeline", events[])            ← 程序化音效（可选）
       └─ editor_import_lyrics(filePath|srtText, style, offsetSeconds)
            └─ [editor_audit_project_health]                          ← 可选质检
                 └─ editor_export_video_hq(outputPath, fps:60, hardwareEncoder:"auto", audioPath)
```

顺序理由：分镜工具会把画布/时长/帧率**改写**成自己的值，所以它必须在歌词之前；歌词只会"加长"时间线，
所以它在中间；调色与音效都是"附加一轮"，最后导出读的是最终落盘状态。

---

## §77 另两条成品链 / Two more finished chains

### 77.1 AMV 打击切（live 编辑器内）/ AMV impact cut (live)

前提：编辑器已打开目标文档；先 `editor_state` 拿 `documentToken` + `revision`。

```text
1. editor_state                                  → token / revision / 图层 UUID
2. editor_cinema_flow  action:"speed_graph_flow"  → 0–45 帧推镜（AE 速度图）
3. editor_glitch_transition  action:"rgb_chromatic_split", cutFrame:48
4. editor_camera_shake       preset:"impactTrauma", impactFrame:48, durationFrames:16
5. editor_cinema_flow  action:"cinema_scope_finish", letterboxPx:68, grainAmount:14, bloomStrength:0.6
6. editor_state                                  → 每次改动后重读，下一步用新 revision
```

```json
{
  "tool": "editor_cinema_flow",
  "arguments": {
    "action": "beat_pulse_chain",
    "layerId": "6f1c2d34-8a90-4b1e-9c77-2c5b1e9a0f11",
    "beatFrames": [48, 76, 104, 132],
    "pumpScale": 1.12,
    "tiltDeg": 2.5,
    "appPid": 12345,
    "documentToken": "<token>",
    "revision": 43
  }
}
```

中文：`beatFrames` 用 §76.0 的公式算，或直接在 app 的 Beat Ruler 里读。live 工具不能像 package 工具
那样"试跑"，但每次改动都是一步 Undo，错了就 `editor_history {"action":"undo"}`。

### 77.2 纪录片标注镜头 / Documentary callout shot

```text
1. editor_motion_graphics  action:"lower_third", title, subtitle, startFrame, endFrame
2. editor_motion_graphics  action:"callout_pointer", text, targetX, targetY, startFrame, endFrame
3. editor_motion_graphics  action:"camera_rec_hud", label:"LIVE", startFrame, endFrame
4. editor_optical_flare    action:"anamorphic_streak", xFrac:.62, yFrac:.30, startFrame, endFrame
5. editor_synth_sfx        operation:"clip", kind:"whipWhoosh"        ← 可选换场音
6. editor_export_video_hq  outputPath, fps:30, crf:18, hardwareEncoder:"auto"
```

对应 live 版也可用 `editor_cinema_flow` 的 `parallax_window` + `crimson_eye_glint` 做更"电影"的版本。

---

## §78 组合配方速查 / Combo recipes

| 想要的效果 | 中文做法 | English recipe |
| --- | --- | --- |
| 卡点 MV 骨架 | `assemble_storyboard`（BPM+beatSync）→ `glitch_transition` 每个切点 → `export_video_hq fps:60` | Beat-grid storyboard, transition per cut, 60 fps export |
| 漫画爆点 | `manga_overlay radialSpeedLines`（中心对准脸）+ `camera_shake impactTrauma`（同一帧） | Burst + impact on the same frame |
| 印刷质感 | `manga_overlay halftoneDotScreen`（`opacity:0.35`）→ `motion_graphics lower_third` | Halftone base, lower third on top |
| 分格叙事 | `manga_overlay comicPanelGrid layout:"3-strip"` 覆盖整个镜头 | Comic panel grid across a shot |
| 宽银幕感 | `optical_flare anamorphic_streak`（`streakWidthFrac:1.2`）+ `cinema_flow cinema_scope_finish` | Anamorphic streak plus scope bars |
| 相机真实感 | `camera_shake handheld`（`frequencyHz:3.5`）+ `breathingDrift` 分段 | Handheld in impact sections, breathing elsewhere |
| 动画抽格 | `time_remap stutterHold holdStep:3` → `time_remap overshootElastic intensity:0.5` | On-threes cadence then elastic settle |
| 甩镜转场 | `glitch_transition whip_zoom_flash` + `cinema_flow match_cut_whip_pan` | Whip flash plus a matching whip pan |
| 光效点睛 | `optical_flare hex_bokeh_flare ghostCount:8`（光源在画面的亮部） | Bokeh ghosts from the practical light |
| 电影色调 | `apply_film_lut preset:"Kodak2383" strength:0.85` 压在最上层 | One print-stock look over everything |
| 打击音效 | `synth_sfx timeline` 在切点毫秒放 `subBassDrop` + `metallicImpact` | Cue-sheet hits exactly on the cuts |
| 歌词 MV | `assemble_storyboard` → `import_lyrics`（`CinemaBilingual`）→ `export_video_hq audioPath` | Storyboard, bilingual lyrics, muxed export |
| 交付前体检 | `audit_project_health autoFix:false` → 需要才 `autoFix:true` → 导出 | Audit, repair if needed, export |
| 冷启动新片 | app 新建工程 → `open_project` → 后续 package 工具 | Create in the app, then the package chain |
| 审片质检 | `export_contact_sheet sampleMode:"cuts"` 看每个镜头首帧 → `export_video_hq` | Contact sheet gate before the export |
| 片尾收尾 | `credits_endcard credits`（演职员表）→ `credits_endcard endcard` | Credit roll, then a platform end card |
| 试看水印 | `credits_endcard watermark corner:"bottom-right"` | Corner watermark for review copies |
| 频谱可视化 | `audio_visualizer style:"CircularRing"` 压在 `atmosphere backdrop:"hyperspaceStarfield"` 上 | Spectrum ring over a starfield |
| 赛博夜场 | `atmosphere_backdrop cyberpunkGridHorizon horizonFrac:0.6` → `glitch_transition` | Cyberpunk plate under a glitch cut |
| 开镜 | `mask_reveal irisCircle`（12 帧）→ 主体镜头 | Iris reveal on the opening shot |
| 收镜 | `mask_reveal splitCurtain reverseClose:true` 对齐切点 | Curtain close onto the cut |
| 人声混音 | `synth_sfx` 出音效 → `mix_audio_tracks`（人声 `isDuckingTrigger:true`） | VO over a ducked music bed |
| 一键电影感 | `apply_style_bundle bundle:"cyberpunk_neon"` → `perspective_showcase orbitCarousel` | One suite plus a 3D carousel |
| 呼吸与摆动 | `apply_expression pendulum` 叠在 `camera_shake breathingDrift` 上 | Damped swing plus a breathing drift |
| 卡点脉冲 | `apply_expression pulseToBpm bpm:128`（与 `assemble_storyboard` 同 BPM） | BPM punch on the beat |
| 弹性甩出 | `apply_bezier_curve preset:"snappyWhip"`（位置）→ `apply_expression wiggle` 收尾 | Whip ease then settle |
| 标注贴纸 | `vector_badge directionalArrow` + `vector_badge neonPillBadge` | Arrow callout plus a neon label |
| 平台字幕交付 | `subtitle_style apply preset:"netflix"` → `color_accessibility audit_contrast` → `project_manifest_sheet` | Platform skin, WCAG gate, delivery sheet |
| 短视频弹幕感 | `subtitle_style apply preset:"tiktok"` + `neon_stroke effect:"outerGlow"` | Social skin plus a glow rim |
| 色盲友好版 | `color_accessibility simulate_layer mode:"deuteranopia"` → `preview` 确认 → 交付对照层 | Bake a deficiency preview and keep it as a reference layer |
| 社媒构图 | `smart_crop apply_framing compositionMode:"center-hero"` → `reframe_aspect_ratio preset:"9:16"` | Subject-centered hero crop into a vertical frame |
| 照片过一遍 | `image_enhance denoise` → `image_enhance clarity` → `apply_film_lut` | Denoise, open texture, then grade |
| 人声母带 | `audio_eq preset:"voice-clarity" limitCeilingDbfs:-0.5` → `audio_ducking` → `export_video_hq` | EQ, limit, duck under the music, export |
| 交付归档 | `project_manifest_sheet`（`readiness` + `assets.ledgerSha256`）→ `export_video_hq` | Delivery sheet and ledger digest beside the master |
| 审片意见闭环 | `timeline_notes add` 逐条记 → `export_csv` 给剪辑 → 改完 `resolve` | Notes, cut sheet, resolve loop |
| 运动拖影 | `motion_echo timeEcho echoCount:6 frameDelay:2` 压在打击镜头上 | Delayed fading echo stack on a hit |
| 赛博残影 | `motion_echo chromaticGhost opacity:0.5` → `neon_stroke outerGlow` | Red/cyan fringe plus a glow rim |
| 冲击波 | `motion_echo zoomBurst copyCount:6 scaleStep:0.12` + `optical_flare anamorphic_streak` | Expanding rings under a streak |

---

## §79 拒绝条件与恢复 / Refusals and recovery

### 79.1 症状 → 原因 → 恢复 / Symptom to fix

| 症状 / Symptom | 最可能的原因 | 恢复动作 |
| --- | --- | --- |
| `Unknown editor tool 'editor_…'`（-32602） | 工具尚未注册（§2），或拼错 | 看 `tools/list`；注册见 §2 |
| `No project is open. Call open_project first.` | package 工具没先打开包 | 先 `open_project`（`editor_apply_film_lut` 例外：它要 `projectPath`） |
| `… is not a Compositor project folder (no manifest.json)` | 传了错的目录层级 | 传含 `manifest.json` 的目录 |
| `'-32000 Something else wrote the project…'` | 摘要守卫发现磁盘被改 | 重新 `open_project`/`get_project_state`，基于新状态重发 |
| `'-32602 … must be an integer.'` | 传了 `48.5` 或字符串 | 传整数值（`48`；`48.0` 会被接受） |
| `stale edits are refused`（live） | `revision` 过期 | 重新 `editor_state` 再发 |
| `Supply exactly one of preset or cubePath.` | `editor_apply_film_lut` 两个都给了/都没给 | 二选一 |
| `The .cube file is not a valid 3D LUT: …` | `.cube` 没有 `LUT_3D_SIZE` 或尺寸越界 | 换文件或用 `preset` |
| `Pass kind: …` / `Pass events: …` | `editor_synth_sfx` 的 `operation` 与参数不匹配 | `clip` 给 `kind`，`timeline` 给 `events` |
| `Pass outputPath (the contact sheet .png), sequenceDir (one .png per timeline frame), or both.` | 接触表两个输出都没给 | 至少给 `outputPath` 或 `sequenceDir` |
| `'{x}' is not an operation; use mix or crossfade.` | `editor_mix_audio_tracks` 的 `operation` 写错 | 用 `mix` 或 `crossfade` |
| `wiggle needs endFrame …` / `wiggle needs amplitude …` | `editor_apply_expression` 的条件必填没给 | `wiggle` 补 `endFrame` + 正数 `amplitude` + `property` |
| `… is not a Compositor project folder (no manifest.json)` | 新 package 工具都显式要 `projectPath` | 传含 `manifest.json` 的目录，别指望回落 `open_project` |
| `ffmpeg was not found` | PATH 与 imageio_ffmpeg 都没有 | 装 ffmpeg，或传 `ffmpegPath` |
| `This project has no timeline` | 没设置时长/帧率 | `editor_timeline` 设 `durationFrames`/`framesPerSecond` |
| `'shots[2].imagePath' has no file at '…'` | 路径不存在/转义错 | 用绝对路径，JSON 里反斜杠写成 `\\` |
| `'-32602 'accentColor' must be three sRGB channels from 0 to 1.'` | 给了 4 通道或 0–255 | 给 3 个 0–1 浮点 |
| 效果"没出现" | 片段在窗口外 / 图层被遮挡 / `save:false` | 检查回执 `window`/`saved`，`editor_preview` 看画面 |
| `Pass projectPath: the absolute .comp folder to restyle.` | `editor_subtitle_style` 的 `apply` 没给 `projectPath` | `list` 可以不带；`apply` 必须带 |
| `'{x}' names no subtitle style preset; use …` | `preset` 拼错（短名与 id 都认，但不认别的语言） | 用 `netflix`/`anime`/`tiktok`/`documentary`/`cyberpunk` 或完整 id |
| `severity must be a finite number from 0 through 1.` | `editor_color_accessibility` 的 `severity` 越界 | 给 0–1；0 = 原图、1 = 完整矩阵 |
| `fallbackBackground must be #RRGGBB or #RRGGBBAA` | 颜色写法不对 | 给 6 或 8 位十六进制，`#` 可省 |
| `'{x}' is not an image enhancement; use unsharp, denoise, clarity.` | `editor_image_enhance` 的 `mode` 拼错 | 三选一，忽略大小写 |
| `'…' must be a finite number from 0 through 5 for unsharp.` | `amount` 用了 clarity 的区间（0–3）或越界 | 按模式给：unsharp 0–5、clarity 0–3 |
| `'…' cannot be enhanced and nothing was written: …` | 图层不是带像素的未锁栅格，或文档有文本草稿 | 换栅格层；先结束文本编辑 |
| `Pass fps: the rate the sheet's timecodes are counted at.` | 工程没有时间线帧率，导出批注时又没给 `fps` | 显式给 `fps`（> 0 且 ≤ 1000） |
| `'outputPath' must end in .csv for export_csv` | 批注导出的扩展名与操作不匹配 | `export_csv`→`.csv`；`export_markdown`→`.md`/`.markdown` |
| `The review list is full: 256 notes is the most one project holds.` | 批注超过 256 条（`-32603`，不是参数错） | 先 `resolve`/删旧批注，或换一份工程 |
| `Pass layerId: the UUID of a raster layer.` | `editor_smart_crop` 没给或给错 `layerId` | 从 `get_project_state` 取栅格层 UUID |
| `The framing request was refused and nothing was written. …` | 主体量不出、摆放带旋转/翻转、位置锁定、或比例不在 (0, 1] | 先摆正、解锁，或先 `detect_bounds` 确认有主体 |
| `'{x}' is not an EQ preset; use voice-clarity, …` | `editor_audio_eq` 的 `preset` 拼错 | 五个预设名之一，忽略大小写 |
| `A sample rate must be 8000–192000 Hz.` | `response` 的 `sampleRate` 越界 | 给整数采样率 |
| `'{x}' is not a filter kind; use highPass, …` | `kind` 拼错 | 五个 kind 之一（`hp`/`lp`/`peak` 也认） |
| `'{x}' is not a motion echo action; use timeEcho, chromaticGhost, zoomBurst.` | `editor_motion_echo` 的 `action` 拼错或大小写不对 | 三个之一，**大小写敏感** |
| `The time echo of "…" was refused and nothing was written: …` | 源图层不合格、参数越界、预算不够，或最晚的残影会落在镜头之外 | 按 message 改参数；先 `get_project_state` 确认是带像素的未锁图层 |

### 79.2 拒绝时的四条铁律 / Four rules for refusals

1. **不要盲目重试同一 payload**：参数错要按 message 改，状态错要先重读。
2. **先试跑**：`save:false` 的 package 工具零副作用，先确认 `window` / `layerCount`。
3. **改完必重读**：live 每次改动后 `editor_state`；package 改完 `open_project` 或 `get_project_state`。
4. **一次一件事**：一个 batch/一次调用只做一组相关改动，出错时定位成本最低。

---

## §80 附录 A：参数指纹 / Parameter fingerprints

给机器 diff 用的紧凑表。`*` = 必填。可直接与源码里的 `properties` 键名对照。

```text
editor_assemble_storyboard: width*, height*, fps, addFilmGrain, beatsPerMinute, beatOffsetFrames, shots*[{ name, imagePath, fallbackColor, durationFrames*, motionStyle, motionIntensity, transitionIn, overlayVfx, beatSync }], save
editor_import_lyrics: srtText | filePath (oneOf, 必填数组为空), style, offsetSeconds, save
editor_time_remap: layerId*, curve*, intensity, holdStep, save
editor_camera_shake: preset*, layerId*, startFrame, endFrame, impactFrame, durationFrames, amplitudePx, rotationDeg, frequencyHz, peakAmplitudePx, peakRotationDeg, decayRate, scalePulse, seed, save
editor_glitch_transition: action*, cutFrame*, durationFrames, maxShiftPx, accentColor, isCrimson, save
editor_manga_overlay: effect*, startFrame*, endFrame*, centerX, centerY, lineCount, innerClearRadius, angleDeg, density, dotSpacing, opacity, layout, gutter, slantDeg, color{red*,green*,blue*}, save
editor_optical_flare: action*, startFrame*, endFrame*, xFrac, yFrac, sourceXFrac, sourceYFrac, ghostCount, fromLeft, intensity, streakWidthFrac, startXFrac, endXFrac, coneWidthFrac, color, save
editor_motion_graphics: action*, startFrame*, endFrame*, title, subtitle, alignRight, label, text, targetX, targetY, topLine, bottomLine, accentColor, save
editor_apply_film_lut: projectPath*, layerId*, (preset | cubePath) oneOf, strength, save
editor_synth_sfx: operation*, outputPath, kind, durationSec, gain, seed, sampleRate, totalDurationSec, events[{ kind*, atSeconds, atMilliseconds, durationSec, gain, seed }]
editor_motion_shape: shape*, startFrame, endFrame, durationFrames, centerX, centerY, maxRadiusFrac, strokePx, radiusFrac, yFrac, heightPx, points, color
editor_export_contact_sheet: projectPath*, outputPath, sequenceDir, startFrame, endFrame, columns, rows, cellWidth, cellHeight, sampleCount, stampFrameBadge, sampleMode, maxSide
editor_credits_endcard: operation*, startFrame*, endFrame*, title, entries[{ role, name }], text, corner, opacity, headline, callToAction, accentColor[3|4]
editor_audio_visualizer: projectPath*, wavPath*, style, startFrame, endFrame, bandCount, color{ red*, green*, blue*, alpha }, save
editor_atmosphere_backdrop: projectPath*, backdrop*, startFrame*, endFrame*, horizonFrac, accentColor{ red*, green*, blue* }, starCount, seed, color{ red*, green*, blue* }, opacity, topColor{ red*, green*, blue* }, bottomColor{ red*, green*, blue* }, animateShift, save
editor_mask_reveal: projectPath*, kind*, startFrame, durationFrames, reverseClose, matteColor{ red*, green*, blue*, alpha }, save
editor_mix_audio_tracks: outputPath*, operation, tracks[{ wavPath*, startOffsetSec, gain, isDuckingTrigger }], fadeInSec, fadeOutSec, normalizePeak, duckGainDb, duckThresholdDb, duckAttackSec, duckReleaseSec, firstWavPath, secondWavPath, overlapSec, curve
editor_apply_style_bundle: projectPath*, bundle*, startFrame, endFrame, addCinemaLetterbox, intensity, save
editor_perspective_showcase: effect*, projectPath*, layerId, layerIds, backLayerId, startFrame, endFrame, flipStartFrame, durationFrames, maxTiltX, maxTiltY, perspective, radiusPx, save
editor_apply_expression: projectPath*, layerId*, expression*, property, startFrame, endFrame, durationFrames, frequencyHz, amplitude, seed, pingPong, dropHeightPx, elasticity, initialAngleDeg, damping, bpm, pulseScale, save
editor_apply_bezier_curve: projectPath*, layerId*, property*, startFrame*, endFrame*, startValue*, endValue*, (preset | x1+y1+x2+y2) oneOf, save
editor_vector_badge: kind*, centerX, centerY, size, startFrame, endFrame, durationFrames, fillColor[3|4], strokeColor[3|4]
editor_retime_timeline: projectPath*, operation*, targetFps, speedMultiplier, save
editor_analog_damage: action*, startFrame*, endFrame*, targetLayerId, scratchCount, dustCount, lineSpacingPx, bandCount, intensity, opacity, maxOffsetPx, seed, save   [无 projectPath]
editor_reframe_aspect_ratio: projectPath*, (preset | width*+height*) oneOf, fitMode, save
editor_weather_particles: projectPath*, preset*, startFrame*, endFrame*, intensity, seed(无 schema default), save
editor_choreograph_layers: action*, projectPath*, layerIds[1-64 uuid], layerId, startFrame, stepFrames, slideDurationFrames, slideOffsetPx, columns, durationFrames, paddingPx, framesPerLayer, save
editor_extract_palette: layerId, colorCount, applySwatchBar, startFrame, endFrame, durationFrames   [required 为空数组；无 projectPath、无 save]
editor_lens_optics: projectPath*, action*, layerId, k1, maxShiftPx, startFrame, endFrame, strength, softness, focusYFrac, bandHeightFrac, blurRadius, save
editor_export_edl: projectPath*, format, title, outputPath
editor_neon_stroke: projectPath*, effect*, targetLayerId*, strokeWidth, radius, intensity, offsetX, offsetY, opacity, color{red*,green*,blue*,alpha}, save
editor_split_screen: action*, projectPath*, leftOrTopLayerId, rightOrBottomLayerId, pipLayerId, layerIds[1-4 uuid], startFrame*, endFrame*, vertical, gutterPx, animateSlideIn, corner, widthFrac, marginPx, thicknessPx, color[3|4], save
editor_motion_path: action*, projectPath*, layerId*, startFrame, endFrame, startX, startY, controlX, controlY, endX, endY, centerX, centerY, radiusX, radiusY, widthPx, heightPx, loops, orientAlongPath, save
editor_kinetic_title_v2: effect*, text*, startFrame, endFrame, yFrac, showCursor, decodeFrames, holdFrames, jitterPx, framesPerWord, seed, color[3|4], accentColor[3|4]   [无 projectPath、无 save]
editor_smart_caption: operation*, startFrame*, endFrame*, primaryText, secondaryText, safeMarginFrac, includeBackdropBar, subjectLayerId, captionText, paddingPx, tickerText, barHeightPx, barColor[3|4], words[1-16], highlightColor[3|4]   [无 projectPath、无 save]
editor_procedural_texture: projectPath*, texture*, startFrame*, endFrame*, baseColor{red*,green*,blue*}, streakIntensity, paperTint{red*,green*,blue*}, grainAmount, dotColor{red*,green*,blue*}, bgColor{red*,green*,blue*}, cellSizePx, dotRadiusRatio, majorGridPx, minorSubdivisions, lineColor{red*,green*,blue*}, seed, opacity, save
editor_project_template: operation*(schema default "list"), templateId, projectPath, title(<=200), save
editor_color_histogram: operation*, frame, maxAnalysisWidth, includeBins, binGroups, targetLayerId(auto_fix only)   [无 projectPath、无 save]
editor_snapshot_diff: operation*, projectPath, beforePath, afterPath, baselineId, format   [readOnlyHint=true、idempotentHint=true]
editor_batch_render: action*, projectPath, jobs[1-64]{ name, projectPath, outputPath*, format, startFrame, endFrame(0=整条时间线), resolutionScale, columns, rows, cellWidth, cellHeight, sampleCount, stampFrameBadge, sampleMode }, job
editor_audio_ducking: outputPath*, operation(默认 duck), bgmPath, voicePath, inputPath, firstPath, secondPath, duckThresholdDb, duckGainDb, duckAttackSec, duckReleaseSec, voiceOffsetSec, fadeInSec, fadeOutSec, crossfadeSec, normalizePeak, targetPeakDbfs   [无 projectPath；只写 WAV]
editor_watermark_branding: operation*, startFrame*, endFrame*, labelText, watermarkText, handleText, platformTag, projectVersion, reviewerNote, corner, opacity, fadeFrames, angleDeg, rows, cols   [无 projectPath、无 save]
editor_asset_cleanup: operation*(audit | prune_orphans | deduplicate)   [只有这一个参数；无 projectPath、无 save]
editor_thumbnail_poster: template*, headline, subHeadline, leftLabel, rightLabel, masthead, issueTag, featureTitle, badgeText, titleText, startFrame, endFrame, durationFrames, accentColor[3], leftColor[3], rightColor[3], frameColor[3]   [无 projectPath、无 save]
editor_srt_subtitle: operation*, content | path (oneOf, 两者都给 content 胜出), bottomMarginFrac, fontSizePx, outputPath   [无 projectPath、无 save]
editor_motion_curve: projectPath*, layerId*, preset*, startFrame*, endFrame*, fromOffsetX, fromOffsetY, stiffness, damping, fromScale, toScale, overshoot, deltaX, deltaY, pullbackRatio, fromDeg, toDeg, save
editor_chapter_markers: operation*, projectPath, chapters[{startFrame*, endFrame*, title}], fps, totalFrames, content, minChapterFrames, projectTitle, outputPath   [无 save；只读包，可选写一个文本文件]
editor_chroma_key: layerId*, preset(默认 green), keyColor, similarity, smoothness, despillStrength, save   [无 projectPath；只改内存文档]
editor_scene_transition: action*, projectPath*, outgoingLayerId*, incomingLayerId*, transitionStartFrame*, durationFrames(3-240, 按 action 默认 16/14/14/18), dipColor[3|4], direction, peakScale, save
editor_color_match: targetLayerId(省略=活动图层), referenceLayerId*, strength(默认 .85), save   [无 projectPath；只改内存文档]
editor_social_export_preset: operation*(list|audit|ffmpeg_args), presetId(默认 youtube_1080p60；别名 preset), projectPath(audit), input(ffmpeg_args；别名 inputPatternOrPipe), audioPath, outputPath, preferHardwareEncoder
editor_keyframe_tools: projectPath*, layerId*, operation*(simplify|quantize|reverse|stretch), tolerance(默认 .5), gridStepFrames(1-216000), offsetFrames(默认 0), startFrame, endFrame, timeScale(.125-8), anchorFrame(默认 0), save
editor_layer_align: operation*(align|distribute|grid), layerIds*[1-256 uuid], alignment, relativeToCanvas(默认 true), marginPx(默认 0), horizontal(默认 true), columns(1-256), paddingPx(默认 32), gutterPx(默认 16), scaleToFitCells(默认 true)   [无 projectPath、无 save]
editor_audio_waveform: wavPath*, operation(默认 envelope), bucketCount(1-20000, 默认 400), fps(1-240, 默认 60), thresholdDbfs(-120..0, 默认 -40), minSilenceSeconds(0-600, 默认 .35)   [只读，什么都不写]
editor_layer_proxy: operation*(audit|generate|generate_large), layerId(generate 必填), scaleFactor(默认 .5，须 0<f<1), minDimensionPx(默认 64，仅 generate), widthThresholdPx(默认 1920)   [无 projectPath、无 save；用 applied]
editor_mask_morphology: layerId*, operation*(erode|dilate|feather|choke|invert + 同义词), radiusPx(0-100, 默认 2), lowCut(默认 .2), highCut(默认 .8), save   [无 projectPath；只改内存文档]
editor_subtitle_style: operation*(list|apply, 默认 list), projectPath(apply 必填), preset(apply 必填：netflix-crisp|anime-gold|tiktok-pop|documentary-serif|cyberpunk-neon + 短名), targetLayerIds[uuid], save(默认 true)   [自己读包写包]
editor_project_manifest_sheet: projectPath*, projectName(<=200), includeMarkdown(默认 true)   [readOnlyHint=true、idempotentHint=true；只读包]
editor_color_accessibility: operation*(audit_contrast|simulate_layer), projectPath*, mode(默认 protanopia), severity(0-1, 默认 1), layerId(simulate 必填), fallbackBackground(#RRGGBB[AA], 默认白), save(默认 true)   [自己读包；simulate 写回]
editor_image_enhance: layerId*, mode(默认 unsharp), amount(unsharp 0-5 默认 1 / clarity 0-3 默认 .35), radiusPx(1-64, 默认 unsharp 1 / clarity 3), threshold(0-255, 默认 4, 仅 unsharp), save(默认 true)   [无 projectPath；只改内存文档]
editor_timeline_notes: operation*(list|add|resolve|export_csv|export_markdown), frame(0-216000, add 必填), category(Review|Vfx|Audio|Todo), title(<=500, add 必填), body(<=8000), owner(<=200), noteId(resolve 必填), resolved(默认 true), startFrame, endFrame, fps(>0..1000), outputPath   [无 projectPath；add/resolve 改内存文档]
editor_smart_crop: operation*(detect_bounds|apply_framing), layerId*, compositionMode(默认 rule-of-thirds-right), targetHeightFraction(>0..1, 默认 .72)   [无 projectPath、无 save；只改内存文档]
editor_audio_eq: operation*(preset|limiter|filter|response, 默认 preset), outputPath(三个文件操作必填), inputPath(同左), preset(默认 voice-clarity), kind(默认 peakingEq), frequencyHz(>0..98% Nyquist, 默认 1000), q(0.1-16, 默认 .7071), gainDb(-24..24, 默认 0), limitCeilingDbfs(-24..0), ceilingDbfs(-24..0, 默认 -.5), driveGain(.0625-64, 默认 1), sampleRate(8000-192000, 默认 48000), frequenciesHz[1-32]   [无 projectPath；只写 WAV]
editor_project_backup: operation*(create|list|restore), projectPath(create 必填), backupRootDir(create/list；默认 %LOCALAPPDATA%\Compositor\Backups), label(<=120, 默认 manual), maxRetainedBackups(1-1000, 默认 10), backupPath(restore 必填), targetPath(restore 必填)   [无 open_project 回落；restore 替换目标包]
editor_audio_speed: outputPath*, inputPath*, operation(默认 speed，**不在 required 里**), speedRatio(0.25-4, 默认 1), interpolation(默认 cubic), repeatCount(1-1000, 默认 2), crossfadeSec(0-10, 默认 .02), silenceThresholdDb(-120..0, 默认 -46.02)   [无 projectPath；只写 WAV]
editor_film_frame: action*(cinema_letterbox|film_strip_35mm|polaroid_photo|camera_viewfinder), startFrame*(0-215999), endFrame*(2-216000，且 endFrame-startFrame>=2), targetAspect(1-4, 默认 2.39), animateOpen(默认 true), openFrames(1-240, 默认 18), sprocketCount(2-24, 默认 8), frameColor[3|4](0-1), captionText(<=200), borderFrac(0.01-0.25, 默认 .06), labelText(1-24, camera_viewfinder 必填), showRecDot(默认 true)   [无 projectPath、无 save；只改内存文档]
editor_motion_echo: action*(timeEcho|chromaticGhost|zoomBurst，大小写敏感), projectPath*, layerId*, echoCount(1-24, 默认 4), frameDelay(1-60, 默认 2), decayFactor(0.05-1, 默认 .65), opacity(0.01-1, 默认 .45), copyCount(1-24, 默认 4), scaleStep(0.01-2, 默认 .08), startOpacity(0.01-1, 默认 .5), save(默认 true)   [自己读包写包；additionalProperties: false；每个字段只对它的 action 生效]
editor_audit_project_health: autoFix
editor_export_video_hq: projectPath, outputPath*, fps, shutterAngleDeg, motionBlurSamples, audioPath, crf, hardwareEncoder, maxThreads, batchSize, ffmpegPath
editor_cinema_flow*: action*, text, layerId, targetLayerId, startFrame, endFrame, cutFrame, peakFrame, halfFrames, flowMode, intensity, addTransitionBlur, zoomIn, moveLeft, sweepPx, depthRatio, letterboxPx, grainAmount, bloomStrength, eyeX, eyeY, radiusPx, pumpScale, tiltDeg, beatFrames  [+ appPid, documentToken, revision]
```

`editor_cinema_flow` 的枚举：

```text
action: speed_graph_flow | match_cut_zoom | match_cut_whip_pan | parallax_window | cinema_scope_finish |
        crimson_eye_glint | beat_pulse_chain | star_void_detonation | foreground_sweep_wipe |
        pop_cutout_impact | silhouette_color_flip | perspective_sunburst_floor | slanted_crimson_bars |
        crimson_stripe_backdrop | crimson_silhouette_flood | title_3d_perspective |
        jagged_lightning_split | dual_laser_eyes
flowMode: zoom_in | zoom_out | whip_left | whip_right | dolly_rise
```

回执字段指纹：

```text
storyboard:       tool, width, height, fps, totalFrames, layerCount, projectLayerCount, shots[{index,name,inFrame,outFrame,frames,plateLayerId,motionStyle,transitionIn,overlayVfx}], saved, projectPath
lyrics:           tool, format, style, cueCount, layerCount, keyframeCount, firstFrame, lastFrame, offsetSeconds, timeline{durationFrames,framesPerSecond}, layerIds, saved, projectPath, note
time_remap:       tool, layerId, layerName, curve, intensity, holdStep, window{firstFrame,lastFrame,frames}, properties, keyframeCount, saved, projectPath, note
camera_shake:     tool, preset, layerId, layerName, window{firstFrame,lastFrame,frames}, <preset 回显>, properties, keyframeCount, saved, projectPath, note
glitch:           tool, action, cutFrame, durationFrames, window{firstFrame,lastFrame,frames}, layers[{id,name,kind}], saved, projectPath
manga:            tool, effect, layerId, layerName, inFrame, outFrame, frames, layerCount, canvas{width,height}, saved, projectPath, note
flare:            tool, action, window{firstFrame,lastFrame,frames,closed}, layer{id,name,blendMode}, keyframeCount, saved, projectPath, note
motion_graphics:  tool, action, requestedWindow{firstFrame,lastFrame,frames}, window{firstFrame,lastFrame,frames}, layers[{id,name,kind}], captionCount, saved, projectPath
film_lut:         tool, projectPath, targetLayerId, targetLayerName, newLayerId, newLayerName, layerCount, lut{kind,preset,displayName,cubePath,samePixelsAsSource}, strength, saved, note
synth_sfx clip:   tool, operation, kind, outputPath, sampleRate, channels, bitsPerSample, frames, durationSeconds, gain, seed, peak, peakDbfs, rmsDbfs, fileSizeBytes, note
synth_sfx list:   tool, operation, kinds[{kind,defaultDurationSeconds}], sampleRate, defaultGain, defaultSeed, channels, bitsPerSample, maxClipSeconds, maxTrackSeconds, maxEvents, note
synth_sfx time:   tool, operation, outputPath, sampleRate, channels, bitsPerSample, frames, durationSeconds, events, firstEventSeconds, lastEventEndSeconds, peak, peakDbfs, rmsDbfs, fileSizeBytes, limiter, note
diagnostics:      tool, projectPath, autoFix, fixedCount, saved, before{score,grade,layerCount,keyframeCount,estimatedMemoryBytes,issueCount,errorCount,warningCount,autoFixableCount,issues[]}, after, note
contact_sheet:    tool, projectPath, canvas{width,height,durationFrames,framesPerSecond}, sheet{outputPath,width,height,columns,rows,cellWidth,cellHeight,sampleCount,sampledFrames,frames[],sampleMode,stampFrameBadge,fileSizeBytes}, sequence{outputDir,startFrame,endFrame,frames,firstFile,lastFile,maxSide,fileSizeBytes}, elapsedSeconds, note
credits:          tool, operation, layerCount, keyframeCount, firstFrame, lastFrame, window{startFrame,endFrame,frames}, timeline{durationFrames,framesPerSecond,loop}, layerIds, note
audio_visualizer: tool, projectPath, wavPath, style, bandCount, startFrame, endFrame, frameCount, peakLevel, layerCount, layerIds, timeline{durationFrames,framesPerSecond}, saved, note
atmosphere:       tool, backdrop, projectPath, layerIds, layerNames, createdLayerId, createdLayerName, inFrame, outFrame, frames, layerCount, canvas{width,height}, saved, note
mask_reveal:      tool, kind, reverseClose, window{startFrame,endFrame,frames}, matteColor{red,green,blue,alpha}, plates, firstPlateFrame, lastPlateFrame, layerIds, projectPath, saved, layerCount, timeline{durationFrames,framesPerSecond}, note
audio_mix mix:    tool, operation, outputPath, sampleRate, channels, bitsPerSample, frames, durationSeconds, fadeInSeconds, fadeOutSeconds, normalized, normalizationGain, peak, peakDbfs, rmsDbfs, ducking{gainDb,thresholdDb,attackSeconds,releaseSeconds,activeSeconds,active}, tracks[], fileSizeBytes, note
audio_mix fade:   tool, operation, outputPath, firstWavPath, secondWavPath, sampleRate, channels, bitsPerSample, frames, durationSeconds, overlapSeconds, curve, peak, peakDbfs, rmsDbfs, fileSizeBytes, note
style_bundle:     tool, projectPath, bundle{id,value,displayName,description}, suiteLayerId, suiteLayerName, frames{startFrame,endFrame}, letterbox{requested,barPixels}, intensity, createdLayers[{layerId,name,role,opacity,clip{inFrame,outFrame}}], layerCount, saved, note
perspective:      tool, projectPath, effect, startFrame, endFrame, frames, seamFrame, layers[{layerId,name,inFrame,outFrame,keys}], layerCount, timeline{durationFrames,framesPerSecond}, saved, note
expressions:      tool, projectPath, layerId, layerName, expression, properties[], window{firstFrame,lastFrame,frames}, keyframeCount, timeline{durationFrames,framesPerSecond}, saved, note
bezier_curve:     tool, projectPath, layerId, layerName, property, preset, controlPoints{x1,y1,x2,y2}, easedRange{minimum,maximum,overshoots}, window{startFrame,endFrame,frames,startValue,endValue}, keyframeCount, timeline{durationFrames,framesPerSecond}, saved, note
vector_badge:     tool, kind, layerId, layerName, window{startFrame,endFrame,frames}, surface{width,height,pixels}, properties[], keyframeCount, note
retime:           tool, operation, projectPath, sourceFramesPerSecond, targetFramesPerSecond, sourceDurationFrames, targetDurationFrames, sourceSeconds, targetSeconds, trackCount, keyframeCount, changed, saved, note, timeline{durationFrames,framesPerSecond,tracks}
analog_damage:    tool, action, window{firstFrame,lastFrame,frames}, targetLayerId, layers[{id,name,kind}], saved, projectPath
reframe:          tool, projectPath, canvas{from{width,height,aspectRatio},to{...}}, preset, fitMode, scale, offsetX, offsetY, layersReframed, maskPlacementsReframed, guidesReframed, keyframesReframed, layerCount, backdropLayerId, backdropLayerName, changed, saved, note
weather:          tool, preset, projectPath, layerId, layerName, kind, inFrame, outFrame, frames, intensity, addedLayerCount, layerCount, canvas{width,height}, settings{strength,presetIndex,count,emitterX,emitterY,spreadX,spreadY,speed,directionDeg,coneDeg,gravity,turbulence,size,lifeSeconds,glow,additive,colorStart[3],colorEnd[3],seed}, saved, note
choreography:     tool, action, projectPath, layerCount, timeline{exists,durationFrames,framesPerSecond,loop,trackCount}, layers[{layerId,layerName,inFrame,outFrame,positionXKeys,positionYKeys,rotationKeys,rotateYKeys}], saved, note
motion_echo:      tool, action, projectPath, sourceLayerId, sourceLayerName, sourceWindow{inFrame,outFrame}, ghostCount, ghosts[{layerId,name,opacity,inFrame,outFrame,offsetFrames,width,height}], layerCount, timeline{exists,durationFrames,framesPerSecond,loop,trackCount}, saved, note
palette:          tool, layerId, layerName, colorCount, swatchCount, swatches[{index,share,hex,color[3],rgb[3]}], complementaryAccent{hex,color,rgb}, triadicAccents[], recommendedTextColor{hex,color,rgb}, swatchBar{layerId,layerName,window{startFrame,endFrame,frames},surface{width,height}}|null, note
lens_optics:      tool, action, projectPath, canvas{width,height}, layerId, layerName, addedLayer, pixelsRewritten, changed, parameters{}, saved, note
edl:              tool, projectPath, format, title, canvas{width,height}, timeline{durationFrames,framesPerSecond}, eventCount, firstRecordIn, lastRecordOut, document, outputPath, fileSizeBytes, note
neon_stroke:      tool, effect, projectPath, targetLayerId, targetLayerName, createdLayerId, createdLayerName, stackIndex, targetIndex, belowTarget, surface{width,height,originX,originY,rotation}, settings{strokeWidth,radius,intensity,offsetX,offsetY,opacity,color{red,green,blue,alpha}}, layerCount, canvas{width,height}, saved, note
split_screen:     tool, action, projectPath, canvas{width,height}, vertical, startFrame, endFrame, timeline{exists,durationFrames,framesPerSecond,loop,trackCount}, layers[{layerId,layerName,visible,x,y,width,height,hasMask,inFrame,outFrame,positionXKeys,positionYKeys}], createdLayerIds[], saved, note
motion_path:      tool, action, projectPath, layerId, layerName, window{firstFrame,lastFrame,frames}, curve{action,firstFrame,lastFrame,start,control,end|center,radiusX,radiusY|widthPx,heightPx,loops,orientAlongPath}, timeline{durationFrames,framesPerSecond,loop,trackCount}, track{exists,inFrame,outFrame,positionXKeys,positionYKeys,rotationKeys,firstPose,lastPose,firstRotation,lastRotation}, saved, note
kinetic_title_v2: tool, effect, layerCount, keyframeCount, firstFrame, lastFrame, window{startFrame,endFrame,frames}, timeline{durationFrames,framesPerSecond,loop}, layerIds[], note
smart_caption:    tool, effect(回执键名如此，参数名是 operation), layerCount, keyframeCount, firstFrame, lastFrame, window{startFrame,endFrame,frames}, bounds{x,y,width,height}, timeline{durationFrames,framesPerSecond,loop}, layerIds[], note
procedural_texture: tool, texture, projectPath, layerIds, layerNames, createdLayerId, createdLayerName, inFrame, outFrame, frames, opacity, layerCount, canvas{width,height}, saved, note
project_template: tool, operation, projectPath, created, template{id,displayName,width,height,framesPerSecond,durationFrames,durationSeconds,aspect,description,segments[],safeArea{left,top,right,bottom,caption,guides[]}}, projectTitle, canvas{width,height,aspect}, timeline{durationFrames,framesPerSecond,durationSeconds,trackCount}, placeholders{backgroundLayerId,titleLayerId,safeAreaFolderId,segmentFolderId,guideCount,layerCount,imageCount}, segments[{name,layerId,inFrame,outFrame}], saved, note   |  list: tool, operation, count, templates[], note
color_histogram:  tool, operation, frame, analysis{width,height,pixels,meanLuma,crushedBlackPercent,blownHighlightPercent,dynamicRange,meanSaturation,exposureVerdict,recommendedExposureDelta,recommendedContrastDelta,blackPoint,whitePoint,needsCorrection}, bins{groups,red[],green[],blue[],luma[]}, note   |  auto_fix: changed, before{}, targetLayerId, createdLayers[], modifiedLayer, after{}, note
snapshot_diff:    tool, operation, hasChanges, totalChanges, keyframeChanges, effectChanges, beforeLayerCount, afterLayerCount, canvas{before,after,changed}, timeline{before,after,frameRateChanged,durationChanged}, documentChanges[{field,before,after}], addedLayers[], removedLayers[], modifiedLayers[{id,name,kind,changeCount,keyframeChanges,effectChanges,changes[{field,before,after}]}], summary, summaryFormat, beforePath, afterPath, note   |  capture_baseline: baselineId, projectPath, captured, layerCount, width, height, framesPerSecond, durationFrames, baselineCount, note   |  clear_baseline: baselineId, cleared, baselineCount
batch_render:     tool, action, enqueued, jobs[{jobId,name,format,projectPath,outputPath,startFrame,endFrame,wholeTimeline,resolutionScale,status}], valid, jobCount, invalidJobs, issueCount, removed, succeeded, dryRun, canceled, completed, failed, canceledJobs, frames, fileSizeBytes, elapsedSeconds, results[{jobId,name,format,status,outputPath,frames,fileSizeBytes,dryRun,elapsedSeconds,error}], queue{total,queued,running,completed,failed,canceled}, note
audio_ducking:    tool, operation, outputPath, sampleRate, channels, bitsPerSample, frames, durationSeconds, peak, peakDbfs, gainApplied, gainAppliedDb, fileSizeBytes, note   |  duck: bgmPath, voicePath, fadeInSeconds, fadeOutSeconds, normalized, ducking{thresholdDbfs,gainDb,attackSeconds,releaseSeconds,voiceOffsetSeconds,activeSeconds,active}   |  fade: inputPath, fadeInSeconds, fadeOutSeconds   |  crossfade: firstPath, secondPath, crossfadeSeconds   |  normalize: inputPath, targetPeakDbfs
watermark:        tool, operation, layerCount, keyframeCount, firstFrame, lastFrame, window{startFrame,endFrame,frames}, tileGrid{rows,columns,tiles}, timeline{durationFrames,framesPerSecond,loop}, layerIds[], note
asset_cleanup:    audit: tool, operation, summary, note, assetCount, estimatedMemoryBytes, missingAssetCount, orphanAssetCount, orphanBytes, duplicateGroupCount, duplicateAssetCount, foldableGroupCount, redundantDuplicateBytes, foldableDuplicateBytes, potentialSavingsBytes, clean, orphans[{layerId,kind,fileName,width,height,bytes,contentHash,opaque}], duplicateGroups[{kind,contentHash,canonicalLayerId,canonicalFileName,assetCount,canFold,status,reason,redundantBytes,foldableBytes,foldableLayerIds[],copies[]}]   |  prune_orphans/deduplicate: applied, removedAssetCount, removedLayerCount, redirectedReferenceCount, freedBytes, removedLayerIds[], note, summary, after{同一套测量}
thumbnail_poster: tool, template, window{startFrame,endFrame,frames}, canvas{width,height,aspect}, layerCount, keyframeCount, layers[{role,id,name,box{x,y,width,height}}], activeLayerId, note
srt_subtitle:     import: tool, operation, format, cueCount, layerCount, window{startFrame,endFrame,frames}, timeline{durationFrames,framesPerSecond,loop}, layerIds[], source{kind,path?}, note   |  export: tool, operation, format, cueCount, characters, content, timeline{…}, savedTo, note
motion_curve:     tool, projectPath, layerId, layerName, preset, window{startFrame,endFrame,frames}, parameters{}, curve{minimum,maximum,overshoot,anticipation}, properties[], endpoints{<属性>:{first,last}}, keyframeCount, timeline{durationFrames,framesPerSecond}, saved, note
chapter_markers:  tool, operation, projectPath, timeline{durationFrames,framesPerSecond}, fps, minChapterFrames, totalFrames, chapterCount, chapters[{startFrame,endFrame,durationFrames,timestamp,title}], youtubeText, ffmpegMetadata, outputPath, fileSizeBytes, requirements[], note
chroma_key:       tool, layerId, layerName, key{preset,hex,color[3]}, options{similarity,smoothness,despillStrength}, surface{width,height}, changed, stats{keyedTransparentPixels,edgeFeatherPixels,opaquePixels,totalPixels,keyedShare}, saved, note
scene_transition: tool, action, projectPath, window{firstFrame,peakFrame,lastFrame,frames}, layers[{layerId,layerName,role,kind,inFrame,outFrame,keyCount,properties[]}], timeline{durationFrames,framesPerSecond,loop,trackCount}|{exists:false}, saved, note
color_match:      tool, targetLayerId, targetLayerName, referenceLayerId, referenceLayerName, strength, surface{width,height}, changed, targetStats, referenceStats, matchedStats, saved, note   （每个 *Stats: pixelCount, mean{red,green,blue,luma,chromaBlue,chromaRed}, standardDeviation{同一组}）
social_preset list:  tool, operation, presetCount, presetIds[], presets[{id,name,platform,width,height,aspectRatio,framesPerSecond,maxDurationSeconds,maxDurationMinutes,videoBitrateKbps,audioBitrateKbps,h264Level,isVertical,notes}], note
social_preset audit: tool, operation, projectPath, preset{同上}, project{width,height,aspectRatio,framesPerSecond,durationSeconds}, isCompliant, errorCount, warningCount, issues[{area,severity,blocking,message,recommendation}], recommendations[], summary, note
social_preset ffmpeg: tool, operation, presetId, preset{同上}, encoder, preferHardwareEncoder, audioMuxed, argumentCount, args[], note
keyframe_tools:   tool, operation, projectPath, layerId, layerName, parameters{...按 operation}, changed, keyframes{before,after,removed,moved}, properties{<属性>:{keyframes,firstFrame,lastFrame,frames<=64}}, timeline{durationFrames,framesPerSecond,tracks}, saved, note
layer_align:      tool, operation, <align:alignment,relativeToCanvas,marginPx | distribute:horizontal,axis | grid:columns,rows,paddingPx,gutterPx,scaleToFitCells>, layerCount, branchCount, movedLayerCount, layerIds[], note
audio_waveform envelope: tool, operation, wavPath, sampleRate, channels, frames, durationSeconds, bucketCount, bucketsPerSecond, peakDbfs, rmsDbfs, dynamicRangeDb, hasClipping, buckets[{min,max,rms}], note
audio_waveform silence:  tool, operation, wavPath, sampleRate, channels, frames, durationSeconds, thresholdDbfs, fps, minSilenceSeconds, silenceCount, silenceSeconds, silenceFrames, activeRatio, peakDbfs, rmsDbfs, hasClipping, intervals[{startSeconds,endSeconds,startFrame,endFrame,durationSeconds,durationFrames}], note
audio_waveform loudness: tool, operation, wavPath, sampleRate, channels, frames, durationSeconds, peak, peakDbfs, rms, rmsDbfs, dynamicRangeDb, hasClipping, clippedSampleCount, note
layer_proxy audit:    tool, operation, summary, note, widthThresholdPx, scaleFactor, candidateCount, eligibleCount, sourceBytes, proxyBytes, potentialSavingsBytes, clean, candidates[{layerId,layerName,readiness,eligible,sourceWidth,sourceHeight,proxyWidth,proxyHeight,sourceBytes,proxyBytes,savedBytes,rasterScaleFactor,reason}]
layer_proxy generate: tool, operation, applied, layerId, layerName, readiness, sourceWidth, sourceHeight, proxyWidth, proxyHeight, sourceBytes, proxyBytes, savedBytes, savedShare, placementWidth, placementHeight, canvasScaleFactor, note, summary, after{测量块}
layer_proxy large:    tool, operation, applied, widthThresholdPx, scaleFactor, layerCount, sourceBytes, proxyBytes, savedBytes, savedShare, layers[], note, summary, after{测量块}
mask_morphology:  tool, layerId, layerName, operation, radiusPx, cuts{low,high}|null(仅 choke), surface{width,height}, changed, stats{transparentPixels,partialPixels,opaquePixels,changedPixels,totalPixels,transparentShare,partialShare}, saved, note
subtitle_style list: tool, operation, presetCount, presets[{id,displayName,category,description,skin{fontName,sizeFraction,tracking,fill{red,green,blue},stroke|null,shadow|null,glow|null}}], projectPath?, canvas?, textLayerCount?, textLayers[{layerId,name,isVisible,content,fontName,fontSize,hasEffects}]?, note
subtitle_style apply: tool, operation, projectPath, presetId, displayName, category, fontName, fontSize, updatedLayerCount, layerIds[], canvas{width,height}, saved, note
manifest_sheet:  tool, projectPath, projectName, documentId, formatVersion, canvas{width,height,pixels,megapixels,aspectRatio,colorSpace,resolutionDpi}, timeline{present,framesPerSecond,durationFrames,durationSeconds,loop,trackCount,keyframeCount}, layers{total,visible,hidden,byKind[{kind,label,count,visible,hidden}]}, fonts[{name,layerCount}], assets{total,imageCount,maskCount,byteCount,orphanCount,missingCount,ledgerSha256,entries[{layerId,layerName,kind,kindLabel,fileName,width,height,byteCount,sha256,sha256Prefix,referenced}],missing[{layerId,layerName,kind,kindLabel,fileName}]}, media{count,unresolvedCount,sources[{assetId,name,extension,fileName,streams,hasVideo,hasAudio,width,height,durationSeconds,clipCount,resolved}]}, coverage{hasTimeline,coveredFrames,durationFrames,uncoveredFrames,ratio,percent}, readiness{score,maximum,level,label,description,notes[]}, markdown?, markdownFormat?, note
color_accessibility audit: tool, operation, projectPath, canvas{width,height}, fallbackBackground, textLayerCount, passCount, failCount, aaPassCount, aaaPassCount, allPass, findings[{layerId,name,content,isVisible,fontSize,fontSizePoints,isLargeText,isBold,foreground,background,contrastRatio,roundedRatio,passesAA,passesAAA,passesLargeTextAA,level,largeTextLevel,requirement,requirementLevel,passesRequirement,colorCount,hasMeasuredBackdrop}], minimumRatio?, worstLayerId?, note   |  simulate: tool, operation, projectPath, created, sourceLayerId, [layerId, layerName, mode, severity, width, height, pixelCount], saved, [reason], note
image_enhance:    tool, layerId, layerName, mode, dials{amount,radiusPx,threshold}|{strength,radiusPx}|null, surface{width,height}, changed, stats{changedPixels,totalPixels,changedShare}, saved, note
timeline_notes:   tool, operation, timeline{durationFrames,framesPerSecond}, fps, filter{category,startFrame,endFrame}|null, noteCount, openCount, resolvedCount, notes[{id,frame,timecode,category,status,resolved,owner,title,body}], added|null, resolved|null, categories{Review,Vfx,Audio,Todo}, storage{layer,key,version}, csv|null, markdown|null, outputPath, fileSizeBytes, note
smart_crop bounds: tool, operation, layerId, layerName, image{width,height}, subject{hasSubject,minX,minY,maxX,maxY,width,height,centerX,centerY,coverageRatio}, empty, documentBounds{left,top,right,bottom,centerX,centerY}?, note   |  framing: tool, operation, layerId, layerName, compositionMode, canvas{width,height}, subject{同上}, scale, targetHeightFraction, appliedHeightFraction, clamped, anchor{x,y}, subjectCenter{x,y}, transform{originX,originY,width,height}, changed, note
audio_eq preset:  tool, operation, outputPath, sampleRate, channels, bitsPerSample, frames, durationSeconds, peak, peakDbfs, fileSizeBytes, preset, inputPath, stages[{kind,frequencyHz,q,gainDb}], limiter{...}|null, note
audio_eq limiter: tool, operation, outputPath, sampleRate, channels, bitsPerSample, frames, durationSeconds, peak, peakDbfs, fileSizeBytes, inputPath, limiter{samples,limitedSamples,limited,peakBefore,peakBeforeDbfs,drivenPeak,drivenPeakDbfs,peakAfter,peakAfterDbfs,peakReductionDb,ceilingDbfs,ceilingLinear,driveGain,driveDbfs}, note
audio_eq filter:  tool, operation, outputPath, inputPath, kind, frequencyHz, q, gainDb, responseDbAtCenter, sampleRate, channels, bitsPerSample, frames, durationSeconds, peak, peakDbfs, fileSizeBytes, note
audio_eq response: tool, operation, preset, sampleRate, stages[], response[{frequencyHz,gainDb,gainLinear}], note
project_backup create:   tool, operation, backup{backupPath,label,createdUtc,totalBytes,layerCount,isValid}, backupRootDir, maxRetainedBackups, note
project_backup list:     tool, operation, backupRootDir, count, validCount, backups[{同上 entry}], note
project_backup restore:  tool, operation, targetPath, backupPath, restored{同上 entry}, note
audio_speed:      tool, operation, outputPath, inputPath, sampleRate, channels, bitsPerSample, sourceFrames, sourceDurationSeconds, frames, durationSeconds, peak, peakDbfs, fileSizeBytes, note   [speed 另加 speedRatio+interpolation；loop 另加 repeatCount+crossfadeSeconds+seamFrames；trim_silence 另加 silenceThresholdDbfs+silenceThresholdLinear+trimmedFrames+trimmedSeconds]
film_frame:       tool, action, style, window{startFrame,endFrame,frames,lastFrame}, canvas{width,height,aspect}, layerCount, keyframeCount, layers[{role,id,name,box{x,y,width,height}}], activeLayerId, note + [letterbox{barHeight,targetAspect,activeHeight,animated} | filmStrip{borderWidth,window,sprocketCount,sprocketPitch} | polaroid{borderWidth,bottomBorder,window,captioned} | viewfinder{margin,stroke,armLength,recDot{shown,x,y,radius}}]
video_hq:         outputPath, projectPath, frames, fps, width, height, durationSeconds, elapsedSeconds, fileSizeBytes, fileSizeMegabytes, audioMuxed, cutFrames, encoderUsed, effectiveFps, shutterAngleDeg, motionBlurSamples
cinema_flow:      editor_state 形状（layers/token/revision/…）
```

---

## §81 附录 B：源码对照与复核 / Source anchors and re-verification

### 81.1 复核方法 / How to re-verify this document

```powershell
# 1) 列出 package 工具名（EditorTools.*.cs 共 69 个文件，每个一条 → 应为 69 条）
Select-String -Path Windows\tools\Compositor.Mcp\EditorTools.*.cs -Pattern 'const string \w*ToolName[s]? = "([a-z_0-9]+)"' |
  ForEach-Object { $_.Matches[0].Groups[1].Value }

# 1b) 列出 live 工具名（EditorTools.cs，应为 39 条：38 条 yield return Tool("editor_…") + 变量 yield return svgImport）
Select-String -Path Windows\tools\Compositor.Mcp\EditorTools.cs -Pattern 'Tool\("(editor_[a-z_0-9]+)"' |
  ForEach-Object { $_.Matches[0].Groups[1].Value }
# 合计 69 + 39 = 108 条源码工具；tools/list 当前只有 46 条（§2），差额就是尚未接入的 68 个 package 工具。
# 注意 editor_keyframe_tools 的常量叫 KeyframeToolsName（没有 ToolName 后缀），所以正则要写成 ToolName[s]?。
# 第 25–27 波九个新工具的常量名：SubtitleStyleToolName、ProjectManifestSheetToolName、ColorAccessibilityToolName、
# ImageEnhanceToolName、TimelineNotesToolName、SmartCropToolName、AudioEqToolName、ProjectBackupToolName、
# AudioSpeedToolName（都带 ToolName 后缀）；第 28–29 波的 MotionEchoToolName 同样带后缀。

# 1c) 确认 editor_project_backup、editor_audio_speed 与 editor_motion_echo 真的在树里（各应命中常量与文件）
Select-String -Path Windows\tools\Compositor.Mcp\EditorTools.*.cs -Pattern 'editor_project_backup|editor_audio_speed|editor_motion_echo'

# 2) 逐个文件的 properties 键（参数名来源）
Select-String -Path Windows\tools\Compositor.Mcp\EditorTools.ContactSheet.cs -Pattern '\["(\w+)"\] = ' -AllMatches
Select-String -Path Windows\tools\Compositor.Mcp\EditorTools.Expressions.cs -Pattern '\["(\w+)"\] = ' -AllMatches
Select-String -Path Windows\tools\Compositor.Mcp\EditorTools.AudioEq.cs -Pattern '\["[\w]+"\] = ' -AllMatches
Select-String -Path Windows\tools\Compositor.Mcp\EditorTools.AudioSpeed.cs -Pattern '\["[\w]+"\] = ' -AllMatches

# 3) 默认值核对（schema 里带 default 的字段）
Select-String -Path Windows\tools\Compositor.Mcp\EditorTools.AudioMix.cs -Pattern '\["default"\]'
Select-String -Path Windows\tools\Compositor.Mcp\EditorTools.ImageEnhance.cs -Pattern '\["default"\]'
Select-String -Path Windows\tools\Compositor.Mcp\EditorTools.AudioSpeed.cs -Pattern '\["default"\]'

# 4) 库层常量核对（本文 §9/§10/§11/§14/§15/§17–§36 与 §62–§74 的默认值）
Select-String -Path Windows\src\Compositor.Core\Editing\CameraShakeLibrary.cs -Pattern 'public const'
Select-String -Path Windows\src\Compositor.Core\Audio\SfxSynthLibrary.cs -Pattern 'public const'
Select-String -Path Windows\src\Compositor.Core\Editing\AnimationExpressionLibrary.cs -Pattern 'public const'
Select-String -Path Windows\src\Compositor.Core\Editing\SubtitleStylePresetLibrary.cs -Pattern 'public const'
Select-String -Path Windows\src\Compositor.Core\Export\ProjectMetadataAndCreditsAuditLibrary.cs -Pattern 'public const'
Select-String -Path Windows\src\Compositor.Core\Editing\ColorBlindnessSimulationLibrary.cs -Pattern 'public const'
Select-String -Path Windows\src\Compositor.Core\Audio\AudioEqAndLimiterLibrary.cs -Pattern 'public const'
Select-String -Path Windows\src\Compositor.Core\Export\ProjectBackupAndVersionLibrary.cs -Pattern 'public const'
Select-String -Path Windows\src\Compositor.Core\Audio\AudioPitchAndSpeedLibrary.cs -Pattern 'public const'
Select-String -Path Windows\src\Compositor.Core\Editing\MotionEchoTrailLibrary.cs -Pattern 'public const'
Select-String -Path Windows\tools\Compositor.Mcp\EditorTools.MotionEcho.cs -Pattern '\["default"\]|\["required"\]|additionalProperties'
```

### 81.2 关键行锚 / Line anchors

| 断言 | 位置 |
| --- | --- |
| 只注册了两族工具 | `Program.cs` `ToolsList()` 的 `foreach` 两行 |
| 只有 VideoExport 走离线分发 | `Program.cs` `CallToolAsync()` 首行 |
| live 三参数注入与 `required` 追加 | `EditorTools.cs` `Tool()`（`appPid`、`documentToken`、`revision`） |
| FilmLut 在独立类里 | `EditorTools.FilmLut.cs` 的 `public static partial class EditorTools` |
| `editor_cinema_flow` 的 18 action 与默认值 | `Core/Editing/EditorAutomation.CinemaFlow.cs` |
| 卡点帧公式 | `Core/Editing/TimelineStoryboardAssembler.cs` `BeatFrames` |
| 变速曲线语义 | `Core/Editing/TimeRemapLibrary.cs` `EvaluateRemapTime` |
| 抖动预设与上限 | `Core/Editing/CameraShakeLibrary.cs` 常量区 |
| 转场默认时长 | `EditorTools.GlitchTransition.cs` 的 `GlitchTransitionDurations` |
| 漫画叠加上下限 | `Core/Editing/MangaOverlayLibrary.cs` 常量区 |
| 光晕默认强度 | `Core/Editing/OpticalFlareLibrary.cs` 常量区 |
| 动效模板跨度 | `Core/Editing/MotionGraphicsTemplateLibrary.cs` `MinSpanFrames`/`MaxSpanFrames` |
| LUT 预设与强度 | `Core/Editing/FilmLutLibrary.cs` `All`、`DisplayName`、`DefaultStrength` |
| 音效种类与采样率 | `Core/Audio/SfxSynthLibrary.cs` `SfxKind`、常量区 |
| 形状动效范围与默认 | `Core/Editing/MotionShapeLibrary.cs` 常量区 |
| 体检问题码 | `Core/Editing/ProjectHealthAdvisor.cs` `ProjectHealthCodes` |
| 导出校验与上限 | `Core/Export/VideoExportService.cs` `Validate` + 常量区 |
| 接触表几何与取样 | `Core/Export/ContactSheetExporter.cs` `MaxCellsPerAxis`、`MinCellSide`、`EffectiveSampleCount` |
| 片尾/水印/片尾卡窗口 | `Core/Editing/CreditsAndEndCardLibrary.cs` `MinimumClipFrames`、`CornerNames`、`MaxCreditsEntries` |
| 可视化频段与帧数 | `Core/Editing/AudioVisualizerLibrary.cs` 常量区（`DefaultSpanFrames=90` 在工具文件里） |
| 氛围板取景 | `Core/Editing/AtmosphereBackdropLibrary.cs` `MinHorizonFrac`/`MaxHorizonFrac`/`MinStarCount` |
| 遮罩揭示板子数 | `Core/Editing/MaskRevealLibrary.cs` `MinDurationFrames`/`MaxDurationFrames`/`BlindsSlats` |
| 混音闪避与归一化 | `Core/Audio/AudioMixLibrary.cs` 常量区（`DefaultDuckGainDb=-8`、`NormalizedPeak=.98`） |
| 风格套装目录 | `Core/Editing/CinemaStyleBundleLibrary.cs` `All`（5 个 id + 显示名） |
| 3D 展示默认量 | `Core/Editing/PerspectiveShowcaseLibrary.cs` `DefaultTiltXDeg`/`OrbitYawDeg`/`TrackYawLimit` |
| 表达式默认量 | `Core/Editing/AnimationExpressionLibrary.cs` 常量区 |
| 贝塞尔预设与控制点 | `Core/Editing/CubicBezierEasingLibrary.cs` `BezierPreset`、`Name()`、`MaxCurveFrames` |
| 徽章尺寸与窗口 | `Core/Editing/VectorBadgeLibrary.cs` 常量区（`MinimumClipFrames`、`*SizeFraction`） |
| 重定时区间 | `Core/Editing/TimelineRetimeLibrary.cs` 常量区（帧率 1–120、速度 0.125–8） |
| 胶片损伤四种预设与默认量 | `Core/Editing/AnalogFilmDamageLibrary.cs` 常量区（`Min/MaxScratchCount`、`DefaultScratchOpacity=.55`、`DefaultScanlineOpacity=.32`、`MaxGateOffsetPx=50`、`MaxFlickerKeys=48`） |
| 画幅重构图预设与虚化底图 | `Core/Editing/AspectRatioReframeLibrary.cs` `AllPresets`、`Dimensions()`、`AspectLabel()`、`BackdropLayerName`、`MaximumPlacementSide=300000` |
| 天气粒子五个预设 | `Core/Editing/WeatherAndEmbersLibrary.cs` `WeatherParticlePreset`、常量区（`MinimumClipFrames=2`、`DefaultSeed=42`） |
| 图层编排五项上限 | `Core/Editing/LayerChoreographyLibrary.cs` 常量区（`MaxLayers=64`、`MaxFramesPerLayer=6000`） |
| 外沿装饰三种效果与默认量 | `Core/Editing/NeonStrokeLibrary.cs` `EffectNames`、常量区（`DefaultStrokeWidthPx=8`、`DefaultGlowRadiusPx=18`、`DefaultShadowOpacity=.85`） |
| 剪辑表格式与默认标题 | `Core/Export/TimelineEdlLibrary.cs` `DefaultTitle`、`BlackReel`、`ExtractShots`、`ExportCmx3600Edl`、`ExportCutSheetCsv` |
| 镜头光学预设与默认量 | `Core/Editing/LensOpticsPresetLibrary.cs` 常量区（`MaxFisheyeK1=.75`、`MaxChromaticShiftPx=48`、`MaxTiltShiftBlurRadius=96`） |
| 主色提取与色卡 | `Core/Editing/PaletteHarmonyLibrary.cs` 常量区（`MinimumColorCount=1`、`MaximumColorCount=8`、`LayerNamePrefix`、`BarWidthShare=.86`） |
| 分屏版式上限 | `Core/Editing/SplitScreenLayoutLibrary.cs` 常量区（`MinSpanFrames=2`、`MaxGutterPx=512`、`QuadrantLayerCount=4`、`Min/MaxPipWidthFraction=.05/.95`、`Min/MaxBarThicknessPx=1/400`） |
| 路径飞行上限 | `Core/Editing/MotionPathArcLibrary.cs` 常量区（`MinFlightFrames=2`、`MaxFlightFrames=2000`、`DefaultFlightFrames=60`、`MaxCoordinatePx=1000000`、`MinLoops=.01`、`MaxLoops=16`） |
| 动态标题字数与抖动 | `Core/Editing/KineticTitleWave2Library.cs` 常量区（`MaxTextLength=200`、`MaxWords=24`、`MaxJitterPixels=64`、`MinimumClipFrames=2`） |
| 字幕安全区与新闻条 | `Core/Editing/SmartCaptionLayoutLibrary.cs` 常量区（`MaxTextLength=400`、`MaxSafeMarginFraction=.4`、`DefaultTickerBarHeight=56`、`Min/MaxTickerBarHeight=16/400`、`MaxWords=16`） |
| 材质板参数与不透明度 | `Core/Editing/ProceduralTextureLibrary.cs` 常量区（`DefaultSeed=42`、`Min/MaxCellSizePx=2/256`、`Min/MaxMajorGridPx=4/2048`、`DefaultMetalOpacity=1`、`DefaultPaperOpacity=.85`、`DefaultHalftoneOpacity=.45`） |
| 模板目录与标题上限 | `Core/Editing/ProjectTemplateFactory.cs` 的 `YouTubeId`/`TikTokId`/`BilibiliAmvId`/`SquarePromoId`、`MaxProjectTitleLength=200` |
| 直方图宽度与桶数 | `Core/Editing/ColorHistogramAnalyzer.cs` 常量区（`MinimumAnalysisWidth=16`、`MaximumAnalysisWidth=2048`、`DefaultAnalysisWidth=320`）、`ColorHistogramReport.BinCount=256`、`DefaultOverviewBinCount=16` |
| 曝光判词 | `Core/Editing/ColorHistogramAnalyzer.cs` 的 `ExposureVerdicts`（`empty`/`underexposed`/`overexposed`/`clipped`/`balanced`） |
| 差分摘要与基线 | `Core/Editing/TimelineSnapshotDiffLibrary.cs` 的 `FormatSummaryMarkdown`/`FormatSummaryText`；基线字典在 `EditorTools.SnapshotDiff.cs`（内存态，进程退出即丢） |
| 批量渲染上限 | `Core/Export/ContactSheetExporter.cs` 的 `MaxCellsPerAxis=32`、`MinCellSide=8`；`EditorTools.BatchRender.cs` 的 `MaxJobsPerCall=64`；`Limits.MaxSide=8192` |
| 闪避与淡化默认量 | `Core/Audio/AudioDuckingAndFadeLibrary.cs` 常量区（`DefaultThresholdLinear=.05`、`DefaultDuckGainLinear=.25`、`DefaultAttackSeconds=.04`、`DefaultReleaseSeconds=.25`、`DefaultFadeInSeconds=.5`、`DefaultFadeOutSeconds=1`、`MaxTimeConstantSeconds=5`、`MaxFadeSeconds=60`、`MaxCrossfadeSeconds=600`、`DefaultTargetPeakDbfs=-1`） |
| 水印品牌默认量 | `Core/Editing/WatermarkAndBrandingLibrary.cs` 常量区（`MinimumClipFrames=2`、`MaxTextLength=200`、`DefaultBugOpacity=.72`、`DefaultDraftOpacity=.22`、`DefaultFadeFrames=12`、`MaxFadeFrames=60`、`MinOpacity=.02`、`DefaultAngleDegrees=-30`、`DefaultRows=DefaultColumns=3`、`MaxRows=MaxColumns=8`） |
| 素材表清理测量 | `Core/Editing/AssetDeduplicationAndCleanupLibrary.cs` 的 `AuditAssets`、`PruneOrphanAssets`、`DeduplicateRasterCopies`（报告字段见 `AssetAuditReport`/`AssetCleanupResult`） |
| 封面版式与比例 | `Core/Editing/ThumbnailPosterLibrary.cs` 常量区（`MinimumClipFrames=2`、`MaxTextLength=200`）；`EditorTools.ThumbnailPoster.cs` 的 `DefaultThumbnailPosterFrames=72`、`VersusWashPercent=58` |
| 字幕解析与排版 | `Core/Export/SrtSubtitleImportExportLibrary.cs` 常量区（`DefaultFontName="Segoe UI"`、`DefaultBottomMarginFraction=.09`、`MaxBottomMarginFraction=.4`、`Min/MaxFontSizePx=6/300`、`DefaultFontSizePx=42`、`TextWidthFraction=.92`、`MaxCues=2000`、`MaxTextLength=2000`） |
| 物理曲线默认量与上限 | `Core/Editing/MotionCurvePresetLibrary.cs` 常量区（`DefaultStiffness=180`、`DefaultDamping=14`、`DefaultOvershoot=.22`、`DefaultPullbackRatio=.18`、`Min/MaxStiffness=1/10000`、`Min/MaxDamping=.5/500`、`Min/MaxScale=.001/1000`、`MaxOvershoot=.6`、`MaxPullbackRatio=1`、`MaxOffsetPx=100000`、`MaxRotationDeg=10000`、`MaxCurveFrames=2000`） |
| 章节检测与平台门槛 | `Core/Export/ChapterMarkerAndTocLibrary.cs` 的 `DetectChaptersFromSnapshot`、`FormatYouTubeChapters`、`FormatFfmpegMetadata`、`ParseYouTubeChapters`、常量区（`DefaultMinChapterFrames=30`、`YouTubeMinimumChapters=3`、`YouTubeMinimumChapterSeconds=10`、`MaxTitleLength=200`、`FfmpegTimebase="1/1000"`） |
| 抠像蒙版与去溢色 | `Core/Editing/ChromaKeyAndDespillLibrary.cs` 的 `ApplyChromaKeyRgba`、`ApplyChromaKeyToLayer`、常量区（`DefaultSimilarity=.45`、`DefaultSmoothness=.25`、`DefaultDespillStrength=1`、`GreenKeyColor`/`BlueKeyColor`、`LumaFloor=16`、`MinimumKeyChroma=.02`） |
| 双镜转场的时长与放大区间 | `Core/Editing/TransitionPackLibrary.cs` 常量区（`MinDurationFrames=3`、`MaxDurationFrames=240`、四个 `Default*Frames`、`MinPeakScale=1.05`、`MaxPeakScale=4.0`、`Directions`、`DefaultDipColor`） |
| 色彩匹配强度与分布 | `Core/Editing/ColorMatchTransferLibrary.cs` 的 `MinStrength`/`MaxStrength`/`DefaultStrength=.85`、`ApplyColorMatchToLayer`、`ColorDistributionStats` |
| 社媒规格与 FFmpeg 参数顺序 | `Core/Export/SocialMediaExportPresetLibrary.cs` 的 `GetAllPresets`、`GetPreset`、`AuditProjectForPreset`、`BuildFfmpegArgsForPreset`、`VideoFilter`、`AddEncoderArguments`、`SocialComplianceArea` |
| 关键帧批处理的四个算法 | `Core/Editing/KeyframeCleanupAndQuantizeLibrary.cs` 的 `SimplifyRedundantKeyframes`、`QuantizeKeyframesToGrid`、`ReverseKeyframeSegment`、`StretchKeyframeTiming`、常量区（`DefaultSimplifyTolerance=.5`、`MinGridStepFrames=1`、`Min/MaxTimeScale=.125/8`） |
| 对齐名称与网格几何 | `Core/Editing/LayerAlignmentAndDistributeLibrary.cs` 的 `AlignmentNames`、`Name()`、`TryParseAlignment`、`AlignLayers`、`DistributeLayers`、`ArrangeLayersInGrid`、常量区（`MaxLayers=256`、`MaxColumns=256`、`DefaultPaddingPx=32`、`DefaultGutterPx=16`、`MinCellPx=1`） |
| 波形分析的分列与静音判定 | `Core/Audio/AudioWaveformEnvelopeLibrary.cs` 的 `AnalyzeWaveform`、常量区（`Min/MaxBucketCount=1/20000`、`DefaultBucketCount=400`、`Min/MaxFps=1/240`、`DefaultFps=60`、`Min/MaxThresholdDbfs=-120/0`、`DefaultThresholdDbfs=-40`、`DefaultMinSilenceSeconds=.35`、`MaxMinSilenceSeconds=600`） |
| 代理的比例、地板与差值 | `Core/Editing/LayerProxyAndDownscaleLibrary.cs` 的 `AuditLayers`、`GenerateProxyForLayer`、`GenerateProxiesForLargeLayers`、`RequireScaleFactor`/`RequireMinDimension`、常量区（`DefaultScaleFactor=0.5`、`DefaultMinDimensionPx=64`、`DefaultWidthThresholdPx=1920`） |
| 形态学半径、切点与同义词 | `Core/Editing/MaskFeatherAndMorphologyLibrary.cs` 的 `ApplyAlphaRefineToLayer`、`Name()`、`TryParseName()`、`AlphaMorphologyOperation`、常量区（`Min/MaxRadius=0/100`、`DefaultRadius=2`、`Min/MaxCut=0/1`、`DefaultLowCut=.2`、`DefaultHighCut=.8`） |
| 字幕皮肤五套数值与短名 | `Core/Editing/SubtitleStylePresetLibrary.cs` 的 `Presets`、`Canonical()`、`MinFontSize=12`/`MaxFontSize=260`、`MaxStrokeSize=500`/`MaxShadowDistance=5000`/`MaxShadowBlur=500`/`MaxGlowSize=500` |
| 交付清单的测量与就绪分 | `Core/Export/ProjectMetadataAndCreditsAuditLibrary.cs` 的 `BuildProductionSheet`、`FormatProductionSheetMarkdown`、`Score`、`ReadinessFor`、`SheetName`（截到 200 字符）、常量区 |
| 色觉模拟矩阵与 WCAG 阈值 | `Core/Editing/ColorBlindnessSimulationLibrary.cs` 的 `ColorVisionMode.All`、`AuditTextLayersContrast`、`CreateSimulationPreviewLayer`、`WcagContrastResult`、常量区 |
| 图像增强三种模式与区间 | `Core/Editing/ImageSharpenAndDenoiseLibrary.cs` 的 `ApplyEnhancementToLayer`、`TryParseMode`、`Modes`、常量区（`DefaultAmount=1`、`DefaultStrength=.35`、`DefaultThreshold=4`） |
| 批注存储、分类与时间码 | `Core/Editing/TimelineMarkerAndNoteLibrary.cs` 的 `AddNote`、`ResolveNote`、`ListNotes`、`ExportNotesCsv`、`ExportNotesMarkdown`、`FormatTimecode`、常量区（`MarkerLayerName`、`StorageKey`、`MaxNotes=256`） |
| 主体检测与构图锚点 | `Core/Editing/SmartCropAndRuleOfThirdsLibrary.cs` 的 `DetectSubjectBounds`、`ApplyCompositionFraming`、`CompositionModes`、`GoldenSection`/`GoldenInset`、`DefaultTargetHeightFraction=.72` |
| EQ 级联、限幅器与 Nyquist 上限 | `Core/Audio/AudioEqAndLimiterLibrary.cs` 的 `Stages`、`ApplyEqPresetWav`、`ApplySoftLimiter`、`PredictedGainDb`、`NyquistLimit`、常量区（`ButterworthQ=.7071`、`DefaultCeilingDbfs=-.5`、`KneeRangeDb=6`） |
| 里程碑命名、保留数与校验 | `Core/Export/ProjectBackupAndVersionLibrary.cs` 的 `CreateBackupAsync`、`ListBackupsAsync`、`RestoreBackupAsync`、`ProjectBackupEntry`、`TimestampFormat`、`MetadataFileName=".backup.json"`、常量区（`DefaultMaxRetainedBackups=10`、`MaximumRetainedBackups=1000`、`MaxLabelLength=120`） |
| 变速、倒放、循环与去静音 | `Core/Audio/AudioPitchAndSpeedLibrary.cs` 的 `ResampleSpeedWav`、`ReverseWav`、`LoopSeamlessWav`、`TrimSilenceEdgesWav`、`AudioResampleInterpolation`、常量区（`MinSpeedRatio=.25`、`MaxSpeedRatio=4`、`MaxRepeatCount=1000`、`DefaultCrossfadeSeconds=.02`、`DefaultSilenceThresholdLinear=.005`） |
| 画框几何与齿孔排布 | `Core/Editing/VignetteAndFilmFrameLibrary.cs` 的 `ApplyCinemaLetterbox`、`ApplyFilmStrip35mmFrame`、`ApplyPolaroidPhotoFrame`、`ApplyCameraViewfinderHud`、`FilmStripGeometry`、`PolaroidGeometry`、`ViewfinderGeometry`、常量区（`DefaultTargetAspect=2.39`、`DefaultOpenFrames=18`、`DefaultSprocketCount=8`、`DefaultBorderFraction=.06`、`MaxLabelLength=24`） |
| 残影规划、延迟与通道分离 | `Core/Editing/MotionEchoTrailLibrary.cs` 的 `ApplyTimeEchoTrails`、`ApplyChromaticGhostTrails`、`ApplyZoomBurstAfterimages`、`ApplyPlans`、`DelayGhost`、`TintGhost`、`EchoOpacity`、`ZoomBurstOpacity`、`ZoomBurstScale`、`ScaledPlacement`、常量区（`MaxEchoCount=24`、`MaxFrameDelay=60`、`ChromaticGhostCount=2`、`ZoomBurstDecay=.82`、`DefaultEchoCount=4`、`DefaultDecayFactor=.65`、`DefaultScaleStep=.08`、`DefaultStartOpacity=.5`、`DefaultDurationFrames=120`、`DefaultFramesPerSecond=24`） |

### 81.3 与描述不符之处（以实现为准）/ Where prose and code disagree

1. `editor_cinema_flow` 的 `intensity` schema 写 `0.2..2.0`，但 `slanted_crimson_bars` 的代码默认值是
   `0.13`（条宽比例），不校验范围。
2. `halfFrames` / `sweepPx` / `depthRatio` / `eyeX` / `eyeY` / `tiltDeg` 在部分 action 里被复用为
   计数、时长或坐标（§75.3）。
3. `editor_batch` 的描述没把 `editor_cinema_flow` 列为可批处理命令，但 `ApplyCommand` 实际接受它
   （整批仍是一个 Undo）；给 #8/#18 起别名会让整批失败。
4. `editor_export_video_hq` 的 `motionBlurSamples` 在 schema 里是 `integer`，读取器也接受 `3.0` 这种
   整数值浮点（其他工具的整数读取器同样放宽）。
5. `editor_synth_sfx` 的 schema 只把 `operation` 标成必填，但 `clip` 实际还需要 `outputPath` + `kind`，
   `timeline` 还需要 `outputPath` + 非空 `events`——这些在运行期才校验（`events` 的 schema 写
   `minItems: 0`，运行期却拒绝空表）。
6. `editor_apply_film_lut` 要求显式 `projectPath`，而同族的其他 package 工具会回落到 `open_project`
   打开的包；混用时最容易踩这条。
7. `editor_motion_shape` 的回复里**没有** `saved`/`projectPath`：它的分发签名接收 `EditorDocument`，
   宿主负责校验与写盘；把它当 `editor_apply_film_lut` 那样"调用完就落盘"会误判。
8. `editor_export_contact_sheet` 的 `sampleCount` schema 允许 `1..1024`（32×32），但运行期
   `ContactSheetExporter.Validate` 还要求 `≤ columns × rows`；只按 schema 写会被拒。
9. `editor_apply_style_bundle` 的 `endFrame` schema 只写 `minimum: 0`，实际要求 `≥ startFrame + 2`
   且在时间线内；省略时取时间线时长（无时间线则 120 帧）。
10. `editor_perspective_showcase` 的 `perspective` schema **没有** `default`：运行期 `floatingCardTilt`
    用 900、`orbitCarousel` 用 950、`comicPageFlip` 忽略它（用渲染器自带的 900）。
11. `editor_apply_expression` 的 schema 只把 `projectPath`/`layerId`/`expression` 标成必填，但
    `wiggle` 运行期还需要 `endFrame` + `property` + 正数 `amplitude`；`loopOut` 需要 `property`。
12. `editor_audio_visualizer` 的 `endFrame` 省略时不是"到时间线末尾"，而是 `startFrame + 90`（再夹到
    既有时间线末尾）；`bandCount` 越界是夹紧而不是拒绝。
13. `editor_credits_endcard` 的 `operation` 区分大小写（`StringComparer.Ordinal`），与其他工具普遍忽略
    大小写的读取习惯不一致；`corner` 反而忽略分隔符。
14. `editor_apply_bezier_curve` 是唯一带顶层 `oneOf` 的 package 工具：`preset` 与 `x1/y1/x2/y2` 必须
    二选一（既不能都给也不能都不给）。只按 `required` 列表拼参数的客户端会在这里被拒。
15. `editor_vector_badge` **没有** `save` 参数，也不接收 `projectPath`：它作用于 `open_project` 打开的那份
    文档，回执里没有 `saved`/`projectPath`，写盘由宿主完成（与 `editor_motion_shape`、`editor_credits_endcard`
    同一模式）。
16. `editor_retime_timeline` 的 `targetFps` / `speedMultiplier` 在 schema 里都没有 `default`，但两者是
    "每个 operation 只用一个"的条件参数：`frameRate` 读 `targetFps`，`speed` 读 `speedMultiplier`
    （缺省按 1.0）。
17. `editor_analog_damage` **没有 `projectPath` 参数**，也不接收 `kind`：它读 `open_project` 打开的那份包
    并**自己写盘**（`save` 生效），回执里的 `projectPath` 是服务端路径。这与第 6 条"package 工具普遍要求
    显式 `projectPath`"正好相反，混用时会误以为缺参数。
18. `editor_analog_damage` 的 `targetLayerId` 只在 `film_gate_weave` 里被读取；schema 没有把它标成必填，
    但那个 action 缺它必被拒。`scratchCount` / `dustCount` / `lineSpacingPx` / `bandCount` / `intensity` /
    `maxOffsetPx` 同样"只有对应 action 才生效"——传了不报错，但也不会有任何效果。
19. `editor_reframe_aspect_ratio` 的 `preset` 与 `width`/`height` 是**运行期**互斥：schema 里没有 `oneOf`，
    两者都给、或两者都不给，都会在运行期抛 `-32602`。`preset` 还接受 `9:16` 这类宽高比标签与枚举名
    （忽略大小写与标点），`fitMode` 接受 `fill`/`cover`/`crop` 与 `contain`/`blur` 等同义词。
20. `editor_weather_particles` 的 `seed` 在 schema 里**没有** `default`（只有描述文字写了 42），默认值 42 在
    读取时生效；`intensity` 在库层是"非有限回落、越界夹紧"，但工具层先按 0–1 校验，所以外部看到的仍是拒绝。
21. `editor_choreograph_layers` 的 `columns`（`grid`）与 `framesPerLayer`（`sequence`）在 schema 里都**没有**
    标必填，运行期缺了抛 `-32602`；`layerIds` 的 `minItems`/`maxItems`/`uniqueItems` 只是 schema 约束，工具层
    还会再校验"可绘制、未锁定、非文件夹/调整层/媒体片段"。`mirror` 同时接受 `layerId` 与 `layerIds`。
22. `editor_extract_palette` 的 `required` 是**空数组**：真正的前提"文档有活动图层或你给了 `layerId`"只有运行期
    才知道。它**没有 `save`、也没有 `projectPath`**，只改内存文档（与第 15 条同一模式）；
    `applySwatchBar:true` 时 `colorCount` 必须是 5，否则被拒。
23. `editor_smart_caption` 的**参数**叫 `operation`，但**回执**里同一个东西的键名是 `effect`
    （它从 library 结果里读 `Effect`）。客户端按参数名去回执里找会找不到。
24. `editor_kinetic_title_v2` 的 schema 只把 `effect`、`text` 标成必填，但 `typewriter` 与 `glitch`
    在运行期**必须要** `endFrame`（`RequiredEndFrame` 按名字拒绝），`scramble`/`wordPop` 则相反——
    给了也**忽略**。
25. `editor_split_screen` 的 `layerIds` 在 schema 里固定写 `minItems: 1`、`maxItems: 4`，
    真实数量却按 `action` 变化（`quadrant` 4、`twoWay` 2、`pictureInPicture` 1），只在运行期校验；
    `corner` 的 enum 是 4 个字面值，实现还接受 `BottomRight`/`tl`/`left-top` 这类别名。
26. `editor_motion_path` 的 `endFrame` 默认值是 `startFrame + 59`，而 schema 上界是 `MaxFrames − 1`：
    `startFrame` 取到接近 215999 时默认值会**越过上界**并被拒绝；另外 schema 只写 `minimum: 1`，
    真正的窗口约束是 **2–2000 帧**。
27. `editor_procedural_texture` 对**标量**参数的越界处理与其余 package 工具相反——NaN/无穷**回落到默认值**、
    有限越界值**夹到边界**，而不是拒绝（它自己的 `minimum`/`maximum` 看起来像是在校验）；
    `editor_batch_render` 的 `endFrame` 把 schema 最小值 `0` 复用成"渲染整条时间线"，显式传 `0` 不会得到空片段。
28. `editor_watermark_branding` 的 `opacity`、`fadeFrames`、`angleDeg` 都**不受 schema 上下限约束**：
    `opacity` 夹到 `MinOpacity=.02`–1，`fadeFrames` 夹到 1–`MaxFadeFrames=60` 再夹到窗口的一半以内，
    `angleDeg` 折进 −180–180。schema 读起来像校验，实际是"夹取""折算"，只有 `rows`/`cols` 与窗口真的拒绝。
29. `editor_audio_ducking` 的 `operation` **不在** `required` 里（`required` 只有 `outputPath`），缺省按 `duck`
    执行；`fadeInSec`/`fadeOutSec` 的 schema `default` 是 `0`，但省略时 `fade` 走库层默认 **0.5 s / 1 s**，
    只有显式传 `0` 才是硬切。另外它把"文件读不了"（`InvalidDataException`）转成 `-32602` 参数错误，
    所以客户端无法从错误码区分"路径写错"和"WAV 损坏"。
30. `editor_asset_cleanup` 把 `destructiveHint` 置成 **`true`**（全表唯一），可 `operation=audit` 是**纯只读**的；客户端若按注解一刀切，会把安全的测量动作也拦掉。
    反过来，`prune_orphans`/`deduplicate` 确实会**删除图层**，回执里的 `removedLayerIds` 与 `applied` 才是判断是否真的写了的可靠依据。
31. `editor_thumbnail_poster` 只把 `template` 标成必填，各模板的文案字段要到运行期才逐个校验
    （例如 `impactBoldCover` 缺 `headline` 才报错）；它的四处颜色**接受 3 或 4 个**通道（第 4 个读成 alpha），
    虽然描述里写着"没有 alpha"——形状层的透明度最终由图层不透明度决定。
32. `editor_srt_subtitle` 的 `content` 与 `path` 同时给时**`content` 胜出且不报错**；`content`/`path`
    只对 `import_*` 有意义、`outputPath` 只对 `export_*` 有意义，传错组合不会拒绝，只是被忽略。
    另外读不出时钟的字幕块是**跳过**而不是整份文件失败，所以 `cueCount` 可能小于文件里的块数。
33. `editor_motion_curve` 的 `fromScale` 在 schema 上允许 **`0`**，但库层会把 0 当成时间线允许的
    最小比例 **`.001`**（描述里写明了这点）；`endFrame` 只标了 `minimum: 1`，真正的约束是
    严格晚于 `startFrame` 且窗口不超过 **2000** 帧，这些都只在运行期校验。
34. `editor_chapter_markers` 的 `chapters[].title` 只标了 `type: string`，**没有** `maxLength`：超过
    **200** 字符的标题会被**截断**（`MaxTitleLength`，且不会切掉半个代理对），不是拒绝。另外
    `keyColor` 之外的三个数值 `fps`/`minChapterFrames`/`totalFrames` 的边界（`fps` 1–120、
    `minChapterFrames ≥ 0`、`totalFrames ≥ 1）都只在库层校验，schema 里没写 `minimum`/`maximum`。
35. `editor_chroma_key` 的 `keyColor` 在 schema 里只有 `type: string`，读取端**还接受** `[r, g, b]` 三元数组
    （任一通道 > 1 时按 0–255 解释）；`destructiveHint` 是 **`true`**（像素会被替换），但回执里带着
    `save` 的回显 `saved`，与其余"只改内存文档、没有 `saved`"的工具不同——宿主必须自己按 `saved` 决定写不写盘。
36. `editor_audio_ducking` 的 `duckThresholdDb`/`duckGainDb` 的 schema 下限（−80 / −60）**不是**拒绝边界：
    它们先被换算成线性增益再校验 0–1，所以只有 **> 0 dB** 会被拒，更低的 dB 值照收（阈值低到几乎不触发）。
    `operation` 还**不区分大小写**（`Trim()` + `ToLowerInvariant()`），与其余工具的大小写敏感不同。
37. `editor_srt_subtitle` 的 `bottomMarginFrac`（schema 0–0.4）与 `fontSizePx`（schema 6–300）**不是**
    拒绝边界：工具层只要求它们是有限数，库层再用 `Math.Clamp` 夹进区间；真正的拒绝只发生在
    `NaN`/`Infinity`、缺 `content`/`path`、`outputPath` 扩展名不符等情形。
38. `editor_social_export_preset` 的 schema 只声明 `presetId` 与 `input`，读取端**还接受** `preset` 与
    `inputPatternOrPipe` 两个别名；`outputPath` 必须**绝对路径且以 `.mp4` 结尾**、`audioPath` 必须绝对
    ——这三条 schema 都没写，只在工具层/库层校验。
39. `editor_social_export_preset` 的整体注解是 `readOnlyHint=true`，但 `audit` **会读盘**、`ffmpeg_args`
    返回的是一条会**覆盖**已存在输出文件的命令。注解描述的是"本工具自己不写任何东西"，不是"调用它没有副作用"。
40. `editor_keyframe_tools` 的 `startFrame`/`endFrame`/`gridStepFrames`/`timeScale` 都**不在** `required`
    里：谁是必需由 `operation` 决定，缺了在运行期拒。`endFrame` 的 `minimum: 1` 与 `startFrame` 的
    `minimum: 0` 也**不**表达"必须严格大于"。另外它的常量名是 `KeyframeToolsName`（没有 `ToolName` 后缀），
    与其余工具的命名不一致——重扫脚本要写 `ToolName[s]?` 才数得全。
41. `editor_keyframe_tools` 回执 `properties` 里的帧号是**时间线帧**（媒体轨已减掉
    `ContentOffsetFrames − InFrame` 的偏移），而逐帧的 `frames[]` **只在该属性键数 ≤ 64** 时出现；
    这两点 schema 与描述都没写，只按描述读回执会以为帧号是源时间。
42. `editor_layer_align` 的 `columns` 用**严格整数**读取器（`3.0` 会被拒），`alignment` 只在 `align` 时校验，
    `marginPx`/`paddingPx`/`gutterPx` 只要求有限数（几何合法性在库层判定）；回执里**没有** `saved`/
    `projectPath`，"动了没有"要看 `movedLayerCount`。
43. `editor_layer_proxy` 的 `minDimensionPx` **只被 `generate` 读取**：`audit` 与 `generate_large` 内部固定用
    `DefaultMinDimensionPx=64`，传一个更大的地板不会改变它们的结果。`scaleFactor` 在 schema 里**没有**
    `minimum`/`maximum`，真正的边界是库层的 `0 < f < 1`；`audit` 纯只读，但整个工具带
    `destructiveHint=true`（第 30 条同一情形）。
44. `editor_audio_waveform` 的 `operation` **大小写不敏感**（`Trim()` + `ToLowerInvariant()`），与其余工具的
    严格枚举不同；WAV 解析失败（`InvalidDataException`）被改写成 `-32602`，所以"路径写错"与"文件坏了"落在
    同一个错误码。`thresholdDbfs`/`minSilenceSeconds`/`bucketCount`/`fps` 的上下限由**库层**而不是工具层把关。
45. `editor_mask_morphology` 的 `operation` 枚举只列 5 个规范名，读取端**还接受** `erosion`/`shrink`/
    `contract`/`dilation`/`grow`/`expand`/`spread`/`blur`/`soften`/`soft`/`harden`/`sharpen`/`inverse`，
    并忽略大小写、空格与标点。`radiusPx` 工具层**不校验**，越界由库抛 `ArgumentOutOfRangeException`
    （仍是 `-32602`）；回执的 `cuts` 只在 `choke` 时是非 `null`，其它操作显式回 `null`。
46. `editor_scene_transition` 的 `durationFrames` 默认值**按 action** 而不是 schema 的 `default`（schema 上
    根本没有 `default`）；`direction` 大小写不敏感，`dipColor` 只收 3–4 个 0–1 通道（缺第 4 个时 alpha 为 1）。
    `save:false` 时 `saved` 是 `false`，但 `window`/`layers`/`timeline` 仍然描述那份**没有落盘**的草稿。
47. `editor_color_match` 的 `targetLayerId` **不在** `required` 里（省略 = 文档的活动图层），只有
    `referenceLayerId` 必填；`strength` 的 schema `default` 是 0.85，读取器也接受整数 `1`/`0`。第三个参数
    `rewrittenAssets` 是给宿主的出口，回执里**看不到**；`changed:false` 时不会新增历史步骤。
48. `editor_subtitle_style` 的 `idempotentHint` 是 **`false`**，但实现是幂等的：同一皮肤再套一次
    `updatedLayerCount=0`、`saved=false`、不调用 `SaveAsync`。注解表达的是"不要假设调用没有副作用"，
    不是"重复调用会改变结果"。另外它把 `Leading` 写成 **0**（Auto），清空 `ColorRuns`/`FontRuns`，
    而 `Tracking` 会被夹进 **−100–1000**（schema 里没有这个区间）。
49. `editor_color_accessibility` 的 `readOnlyHint` 是 **`false`**（因为 `simulate_layer` 会写盘），
    但 `operation:"audit_contrast"` 是纯只读的。它的 `layerId` **不在** `required` 里（schema 只列了
    `operation` 与 `projectPath`），`simulate_layer` 缺它才在运行期抛 `-32602`；`severity` 的默认值 1
    来自库层 `DefaultSeverity`，schema 没有写 `default`。
50. `editor_color_accessibility` 的 `audit_contrast` 在"文本层一个都没有"时回 `textLayerCount:0`、
    `allPass:true`（空真），并且**不带** `minimumRatio`/`worstLayerId` 两个键——按"键必定存在"写的客户端
    会拿到 `undefined`。
51. `editor_image_enhance` 的 `denoise` **完全不读** `amount`/`radiusPx`/`threshold`：传了不报错，也不起作用；
    `clarity` 只读 `amount`（当作 0–3 的强度）与 `radiusPx`，`threshold` 被忽略。回执的 `dials` 因此刻意只回
    该模式读过的字段（`denoise` 回 `null`），避免让人误以为被忽略的旋钮起了作用。
52. `editor_subtitle_style` 与 `editor_color_accessibility` 的 `operation` 都在 `required` 里，但读取端会在
    缺省时分别回落成 `list` 与 `audit_contrast`——schema 与运行期的"必填"语义因此不一致。
53. `editor_audio_eq` 把 `InvalidDataException`（WAV 读不了）改写成 `ArgumentException`，所以"路径写错"与
    "文件损坏"都落在 `-32602`；`filter` 的 `kind` 读到的同义词比 schema 多（`hp`/`lp`/`peak`/`lowshelf`/
    `highshelf` 大小写与 `-`/`_`/空格都不敏感）。`outputPath` 的 `.wav` 扩展名**不校验**（只要求非空），
    真正的失败发生在写文件时。
54. `editor_audio_eq` 的 `preset` 级频率会被**移到** 98% Nyquist 而不是丢弃，所以回执的 `stages[].frequencyHz`
    可能小于你输入的那个数字（在低采样率文件上尤其明显）；`limiter` 操作的 `note` 与 `preset` 的 `note`
    是两句不同的固定文案，都提到"16-bit PCM written in one move"。
55. `editor_timeline_notes` 的 `add` 在批注表写满（256 条）或文档有打开的文本草稿时抛
    `InvalidOperationException`，服务端把它归到 **`-32603`**（未预期故障）而不是 `-32602`——这是全表里少数
    "参数没写错却拿到内部错误码"的情况。`resolve` 传一个不存在的 id **不报错**，回 `resolved:false` 且什么都不写。
56. `editor_timeline_notes` 的 `frame` 上限写在 schema 描述里（216000），但工具层**不做范围校验**，
    越界帧由库层写进 manifest；导出时 `startFrame > endFrame` 才被拒。`fps` 的上限 1000 只在工具层校验，
    schema 没有 `maximum`。
57. `editor_project_manifest_sheet` 的 `projectName` schema 只写 `type: string`，没有 `maxLength`：
    超过 **200** 字符会被**截断并加 `…`**（`SheetName`），不是拒绝。`readiness.level` 的 `needsReview`
    与 `label` 的 `Needs review` 是两个不同的拼写（key 是 camelCase，label 是人话）。
58. `editor_smart_crop` **没有 `save` 参数**，也不接收 `projectPath`：`detect_bounds` 连内存文档都不改，
    `apply_framing` 只改内存文档，写盘由宿主完成（与 §65 的 `editor_image_enhance` 同一模式）。它的
    `detect_bounds` 在量不出主体时**不抛错**，回 `empty:true`；`apply_framing` 才拒绝。
59. `editor_project_backup` 的注解把 `destructiveHint` 写成 **`false`**，但 `restore` 会**替换整个目标包**：
    换成功后才删旧目标，旧内容不可恢复。判断"有没有破坏性"要看 `operation`，不能只看注解（与第 30、39 条同类）。
60. `editor_project_backup` 的 `list` **不需要** `projectPath`：它按 `backupRootDir` 列出**所有工程**的里程碑，
    保留数裁剪却只按"同一个工程"计。`create` 的 `label` 超过 **120** 字符会被**拒绝**（不是截断），
    而 `backupRootDir` 落在工程目录里也会被拒——这两条 schema 里都没写。
61. `editor_audio_speed` 的 `required` 是 `["outputPath","inputPath"]`，**不含 `operation`**（缺省按 `speed`），
    与 §68 的 `editor_audio_eq`（`required` 只有 `operation`）正好相反；`operation` 大小写不敏感，
    `repeatCount` 用"整数值的浮点也收"的读取器（`2.0` 收、`2.5` 拒）。
62. `editor_audio_speed` 的 `silenceThresholdDb` 默认值在 schema 里是 `Math.Round(ToDbfs(.005), 2)` =
    **−46.02**，不是描述里的整数；`trim_silence` 把"削掉多少"拆成 `trimmedFrames` 与 `trimmedSeconds`
    两个字段，而 `sourceFrames`/`frames` 并排出现正是为了让它可核对。
63. `editor_audio_speed` 与 `editor_audio_eq` 都把 `InvalidDataException` 改写成 `-32602`，所以无法从错误码
    区分"路径写错"与"WAV 损坏"；两者都**不校验** `outputPath` 的扩展名，失败会推迟到真正写文件时。
64. `editor_film_frame` 的 `action` 是**大小写敏感**的严格比对（`StringComparer.Ordinal`），而 `editor_audio_eq` /
    `editor_audio_speed` 的 `operation` 都是大小写不敏感——同一批新工具里两种读法并存。
65. `editor_film_frame` 的 `frameColor` schema 写 `minItems: 3`、`maxItems: 3`，读取端却**也接受 4 个通道**
    （第 4 个读成 alpha）；回执里 `letterbox`/`filmStrip`/`polaroid`/`viewfinder` 四个几何块**按 action 只出现一个**
    ——按"四个键恒在"读回执会拿到 `undefined`。
66. `editor_film_frame` 用 `layerCount: 0` 表达"画布已经够宽、什么都没写、也没推历史步骤"，而不是报错；
    同一个 `note` 字段在其它情况里描述的是"已作为一个 Undo 发布"。判断"到底写没写"要看 `layerCount`，不是看有没有报错。
67. `editor_motion_echo` 的 `action` 是**大小写敏感的严格比对**（`StringComparer.Ordinal`），而 `echoCount`/
    `copyCount`/`frameDelay` 用的是"整数值的浮点也收"的读取器（`4.0` 收、`4.5` 拒）；`save` 之外的所有
    数字字段都走 `double` 读取器，所以 `decayFactor: 1` 与 `1.0` 等价。
68. `editor_motion_echo` 的描述说 `timeEcho` 的"片段窗口与每一条关键帧都随延迟平移"，实现只在轨道的
    `ContentOffsetFrames` **为空**时平移关键帧；原生媒体片段保持内容偏移、关键帧不动（窗口本身就已经重放了同一段
    素材）。另外 `chromaticGhost` 要求源图层在 `snapshot.Images` 里**有自己的图像表面**，schema 只写了"必须有像素"。

---

## §82 附录 C：本手册不做假设 / What this manual does not assume

1. **不假设工具已注册**：§2 明列了 68 个"已实现待接入"的工具及其失败表现（69 个 package 工具里只有
   `editor_export_video_hq` 真的能调）。
2. **不假设 MCP 能做音频分析**：WAV→BPM 不在 MCP 能力面内（§76.0）；`beatsPerMinute` 必须由外部给出。
   `editor_synth_sfx`/`editor_mix_audio_tracks` 只**合成/混合**音频，不检测节拍；`editor_audio_waveform`
   能测峰值、RMS、峰均比与静音区间，**但不测节拍**。
3. **不假设 MCP 能新建工程**：`open_project` 需要一个已有 `manifest.json` 的目录。
4. **不假设硬件编码一定可用**：`hardwareEncoder:"auto"` 可能回落 `libx264`，以回执 `encoderUsed` 为准；
   `editor_social_export_preset` 的 `preferHardwareEncoder` 也**不探测**机器，回执 `encoder` 就是命令里那一个。
5. **不假设 ffmpeg 一定在**：缺失时导出直接报错，需要 `ffmpegPath` 或安装。接触表与逐帧序列不吃 ffmpeg，
   `editor_social_export_preset` 只**生成**参数、不执行。
6. **不假设并行安全**：服务一次只处理一行请求，且有摘要守卫；多写者会拿到 `-32000` 冲突，需重读后重发。
7. **不假设描述即实现**：§81.3 列出了六十八处已知偏差；新工具接入后请重跑 §81.1 的复核命令。
8. **不假设参数可省**：标 `*` 的字段缺了就是 `-32602`；"条件必填"（如 `lower_third` 的 `title`、
   `synth_sfx` 的 `kind`、`credits` 的 `entries`、`mix` 的 `tracks`、`keyframe_tools` 的
   `gridStepFrames`/`startFrame`+`endFrame`/`timeScale`、`layer_align` 的 `columns`、`layer_proxy` 的
   `layerId`、`subtitle_style` 的 `preset`、`color_accessibility` 的 `layerId`、`audio_eq` 的
   `inputPath`+`outputPath`、`backup` 的 `projectPath`/`backupPath`+`targetPath`）缺了同样会在运行期被拒。
9. **不假设工具清单静止**：第一次扫描之后又落下 44 个工具文件（第 8–11 波 9 个、随后 3 个、第 12–14 波
   5 个，写稿期间落地的 `editor_lens_optics`、`editor_export_edl` 与 `editor_neon_stroke`，第 16–18 波 9 个，
   随后 6 个，第 19–21 波的 `editor_chapter_markers` 与 `editor_chroma_key`，第 22–24 波的 8 个，
   第 25–27 波的 10 个，以及第 28–29 波的 `editor_motion_echo`），本版已把它们全部并入 §17–§74；工具面仍可能
   继续增长，每次使用前重扫（§81.1 第 1 条）。
10. **不假设 package 工具会回落到已打开的包**：`editor_export_contact_sheet`、`editor_audio_visualizer`、
    `editor_atmosphere_backdrop`、`editor_mask_reveal`、`editor_apply_style_bundle`、`editor_perspective_showcase`、
    `editor_apply_expression`、`editor_apply_bezier_curve`、`editor_reframe_aspect_ratio`、
    `editor_weather_particles`、`editor_choreograph_layers`、`editor_lens_optics`、`editor_export_edl`、`editor_neon_stroke`、
    `editor_scene_transition`、`editor_keyframe_tools`、`editor_subtitle_style`、`editor_project_manifest_sheet`、
    `editor_color_accessibility`、`editor_project_backup`、`editor_motion_echo` 都要求显式路径；
    `editor_apply_film_lut` 也要求（见 §81.3 第 6 条）。只有 `editor_vector_badge`、
    `editor_extract_palette`、`editor_color_match`、`editor_layer_align`、`editor_layer_proxy`、
    `editor_mask_morphology`、`editor_image_enhance`、`editor_timeline_notes`、`editor_smart_crop`、
    `editor_film_frame` 用
    `open_project` 打开的那份文档，`editor_analog_damage` 也用它但自己写盘，`editor_audio_eq` 与
    `editor_audio_speed` 连包都不读。
    反过来也别把 `projectPath` 塞给这几个——它们没有这个字段（`additionalProperties: false`）。
11. **不假设"只读注解"等于"没有副作用"**：`editor_social_export_preset`（`readOnlyHint=true`）的 `audit`
    仍然读盘、`ffmpeg_args` 返回的命令会覆盖已存在的输出文件；`editor_layer_proxy` 与
    `editor_asset_cleanup` 带 `destructiveHint=true`，可它们的 `audit` 是纯只读的（§81.3 第 30、39、43 条）；
    `editor_color_accessibility` 的注解是 `false`，而它的 `audit_contrast` 其实什么都不写（第 49 条）；
    `editor_project_backup` 的 `destructiveHint` 也是 `false`，可它的 `restore` 会整个替换目标包（第 59 条）。
12. **不假设包工具会替你保存**：`editor_color_match`、`editor_layer_align`、`editor_layer_proxy`、
    `editor_mask_morphology`、`editor_image_enhance`、`editor_timeline_notes`、`editor_smart_crop`、
    `editor_film_frame` 只改内存文档，宿主必须走 `ProjectValidator.Validate` + 摘要守卫保存；回执的
    `saved`（若存在）只是 `save` 参数的回显，`applied`（`editor_layer_proxy`）才是"改没改"。

---

### 参考 / See also

- [MCP integration](mcp.md) — 基础工具面、协议细节、live/package 两族的原始说明。
- [AE and AMV replica cookbook](ae-replica-cookbook.md) — CinemaFlow 的审美宪章与六镜头 C#/MCP 蓝图。
- [Creative effects](creative-effects.md) — `editor_adjustment` 的全部创意特效参数。
- [Element motion effects](layer-motion-effects.md) — `editor_motion_effects` 的 shake/trail/morph 细节。
- [Project format](../docs/project-format.md) — `.comp` 清单与版本约束（本手册的 `save` 语义都基于它）。
